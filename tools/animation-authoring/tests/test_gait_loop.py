"""Seamless multi-stride walk loops on synthetic sampled motion, without Blender."""
from __future__ import annotations

import math
import unittest

import support  # noqa: F401

from animation_authoring.core import gait_loop, idle_loop
from animation_authoring.core.idle_loop import LoopError

STRIDE = 36
SPEED = 1.2 / 30.0  # metres per frame
NAMES = ("Hips", "LeftFoot", "RightFoot")


def _yaw(angle: float) -> tuple[float, float, float, float]:
    return (math.cos(angle / 2), 0.0, 0.0, math.sin(angle / 2))


def _about_x(angle: float) -> tuple[float, float, float, float]:
    return (math.cos(angle / 2), math.sin(angle / 2), 0.0, 0.0)


def _walk(frames: int, heading: float = 0.0, speed: float = SPEED, ramp: float = 0.0):
    """A walk along ``heading`` (radians from -Y, Blender's forward) whose strides vary slightly in size.

    Returns the world joints, the local channels without the carrier, and the carrier's world poses.
    """
    forward = (math.sin(heading), -math.cos(heading))
    side = (math.cos(heading), math.sin(heading))
    joints, carrier, legs, arms = [], [], [], []
    for f in range(frames):
        phase = 2 * math.pi * f / STRIDE
        variation = 1.0 + 0.04 * math.sin(2 * math.pi * f / 97.0)
        sway = 0.02 * math.sin(phase) * variation
        hips = (forward[0] * speed * f + side[0] * sway, forward[1] * speed * f + side[1] * sway,
                1.0 + 0.01 * math.cos(phase))
        carrier.append((hips, idle_loop._normalised(idle_loop._multiply(_yaw(heading),
                                                                        _about_x(0.03 * math.sin(phase))))))
        swing = 0.4 * math.sin(phase) * variation
        legs.append(_about_x(swing))
        arms.append(_about_x(-0.3 * math.sin(phase) * variation + ramp * f))
        step = 0.3 * math.sin(phase) * variation
        joints.append([hips,
                       (hips[0] + forward[0] * step + side[0] * 0.1, hips[1] + forward[1] * step + side[1] * 0.1,
                        0.05 * max(0.0, math.sin(phase))),
                       (hips[0] - forward[0] * step - side[0] * 0.1, hips[1] - forward[1] * step - side[1] * 0.1,
                        0.05 * max(0.0, -math.sin(phase)))])
    channels = {("LeftUpLeg", idle_loop.ROTATION): legs, ("LeftArm", idle_loop.ROTATION): arms}
    return joints, channels, carrier


class TravelTests(unittest.TestCase):
    def test_inverse_undoes_the_travel(self):
        travel = gait_loop.Travel(0.3, 1.0, -2.0)
        point = (0.4, 0.5, 0.9)
        back = travel.inverse().location(travel.location(point))
        for a, b in zip(back, point):
            self.assertAlmostEqual(a, b, places=9)

    def test_travel_follows_a_turned_heading(self):
        _, _, carrier = _walk(300, heading=math.radians(30))
        travel = gait_loop.estimate_travel(carrier, 60, 60 + 2 * STRIDE, 15, 15)
        self.assertAlmostEqual(travel.yaw, 0.0, places=3)
        self.assertAlmostEqual(travel.distance, 2 * STRIDE * SPEED, places=2)
        self.assertAlmostEqual(math.atan2(travel.x, -travel.y), math.radians(30), places=2)


class GaitLoopTests(unittest.TestCase):
    def setUp(self):
        self.joints, self.channels, self.carrier = _walk(300, heading=math.radians(30))

    def _plan(self, start=72, end=72 + 3 * STRIDE + 1, width=15, role="forward"):
        return gait_loop.plan_gait_loop(role, self.channels, "Hips", self.carrier, start, end, width)

    def test_loop_closes_in_pose_and_continues_with_the_travel(self):
        plan = self._plan()
        for values in plan.channels.values():
            self.assertEqual(values[-1], values[0])
            self.assertEqual(len(values), plan.period + 1)
        expected = plan.travel.pose(plan.carrier[0])
        for a, b in zip(plan.carrier[-1][0], expected[0]):
            self.assertAlmostEqual(a, b, places=9)
        self.assertLess(idle_loop.rotation_angle(plan.carrier[-1][1], expected[1]), 1e-9)

    def test_travel_is_preserved_over_several_strides(self):
        plan = self._plan()
        self.assertAlmostEqual(plan.travel.distance, plan.period * SPEED, delta=0.01)
        self.assertLess(abs(plan.travel.yaw), 0.01)

    def test_wrap_is_as_smooth_as_the_take(self):
        plan = self._plan()
        # The step into the next repeat (last looped frame to the travelled first) matches the take's own steps.
        take_steps = [idle_loop._distance(self.carrier[f][0], self.carrier[f + 1][0]) for f in range(299)]
        steps = [idle_loop._distance(a[0], b[0]) for a, b in zip(plan.carrier, plan.carrier[1:])]
        wrap = idle_loop._distance(plan.carrier[-2][0], plan.carrier[-1][0])
        self.assertLess(max(steps), max(take_steps) * 1.5)
        self.assertLess(wrap, max(take_steps) * 1.5)
        legs = plan.channels[("LeftUpLeg", idle_loop.ROTATION)]
        take_turns = max(idle_loop.rotation_angle(a, b) for a, b in zip(self.channels[("LeftUpLeg", "rotation")],
                                                                        self.channels[("LeftUpLeg", "rotation")][1:]))
        self.assertLess(idle_loop.rotation_angle(legs[-2], legs[-1]), take_turns * 1.5)

    def test_interior_keeps_the_take(self):
        plan = self._plan()
        middle = plan.period // 2
        self.assertEqual(plan.carrier[middle], self.carrier[plan.start + middle])
        self.assertEqual(plan.channels[("LeftArm", "rotation")][middle],
                         self.channels[("LeftArm", "rotation")][plan.start + middle])

    def test_post_roll_is_mapped_back_to_the_loop_start(self):
        plan = self._plan()
        # The first frame stays near the source's own start, not one loop further on.
        self.assertLess(idle_loop._distance(plan.carrier[0][0], self.carrier[plan.start][0]), 0.05)

    def test_without_context_the_offset_spreads_over_the_loop(self):
        joints, channels, carrier = _walk(3 * STRIDE + 2)
        plan = gait_loop.plan_gait_loop("forward", channels, "Hips", carrier, 0, 3 * STRIDE + 1, 15)
        self.assertEqual((plan.before, plan.after), (0, 0))
        expected = plan.travel.pose(plan.carrier[0])
        for a, b in zip(plan.carrier[-1][0], expected[0]):
            self.assertAlmostEqual(a, b, places=9)

    def test_bad_seam_is_refused(self):
        _, channels, carrier = _walk(300, ramp=0.01)
        with self.assertRaisesRegex(LoopError, 'rotation correction on "LeftArm"'):
            gait_loop.plan_gait_loop("forward", channels, "Hips", carrier, 72, 72 + 3 * STRIDE, 15)

    def test_turns_are_refused(self):
        with self.assertRaisesRegex(LoopError, "not a gait role"):
            self._plan(role="left_turn")

    def test_standing_still_is_refused(self):
        _, channels, carrier = _walk(300, speed=0.0)
        with self.assertRaisesRegex(LoopError, "must move"):
            gait_loop.plan_gait_loop("forward", channels, "Hips", carrier, 72, 72 + 3 * STRIDE, 15)

    def test_carrier_channels_must_come_from_world_poses(self):
        channels = dict(self.channels)
        channels[("Hips", idle_loop.LOCATION)] = [p for p, _ in self.carrier]
        with self.assertRaisesRegex(LoopError, "world poses"):
            gait_loop.plan_gait_loop("forward", channels, "Hips", self.carrier, 72, 72 + 3 * STRIDE, 15)


class ProposalTests(unittest.TestCase):
    def test_proposal_spans_several_strides(self):
        joints, _, carrier = _walk(300, heading=math.radians(30))
        local = gait_loop.local_joints(joints, carrier)
        start, end, strides = gait_loop.propose_range(local, STRIDE, width=15, search=3)
        # 300 frames less 45-frame margins leave room for five 36-frame strides.
        self.assertEqual(strides, 5)
        self.assertLessEqual(abs(end - start - strides * STRIDE), 3)
        self.assertGreaterEqual(start, 45)
        self.assertLessEqual(end, 254)

    def test_short_takes_are_refused(self):
        joints, _, carrier = _walk(40)
        local = gait_loop.local_joints(joints, carrier)
        with self.assertRaises(LoopError):
            gait_loop.propose_range(local, STRIDE, width=30)


if __name__ == "__main__":
    unittest.main()
