"""Seamless idle loop construction on synthetic sampled motion, without Blender."""
from __future__ import annotations

import math
import unittest

import support  # noqa: F401

from animation_authoring.core import idle_loop
from animation_authoring.core.idle_loop import LoopError

NAMES = ("Root", "Hips", "LeftFoot", "RightFoot", "LeftToeBase", "RightToeBase")


def _quaternion(angle: float) -> tuple[float, float, float, float]:
    return (math.cos(angle / 2), 0.0, 0.0, math.sin(angle / 2))


def _take(frames: int, drift: float = 0.0, sway: float = 0.01):
    """A swaying take whose hips drift slowly, so the end never matches the start exactly."""
    joints = []
    hips_rotation = []
    hips_location = []
    for f in range(frames):
        phase = 2 * math.pi * f / 47.0
        hips = (sway * math.sin(phase) + drift * f, 0.0, 1.0)
        joints.append([(0.0, 0.0, 0.0), hips, (0.1, 0.0, 0.0), (-0.1, 0.0, 0.0), (0.1, 0.1, 0.0), (-0.1, 0.1, 0.0)])
        hips_rotation.append(_quaternion(0.1 * math.sin(phase) + 0.0002 * f))
        hips_location.append(hips)
    channels = {("Hips", idle_loop.ROTATION): hips_rotation, ("Hips", idle_loop.LOCATION): hips_location}
    return joints, channels


class CrossfadeSpanTests(unittest.TestCase):
    def test_context_on_both_sides_splits_the_window(self):
        self.assertEqual(idle_loop.crossfade_spans(299, 60, 200, 30), (30, 30))

    def test_missing_pre_roll_moves_the_crossfade_after_the_end(self):
        self.assertEqual(idle_loop.crossfade_spans(299, 0, 200, 30), (0, 60))

    def test_no_context_means_no_crossfade(self):
        self.assertEqual(idle_loop.crossfade_spans(200, 0, 200, 30), (0, 0))

    def test_crossfade_never_spans_the_loop(self):
        before, after = idle_loop.crossfade_spans(1000, 500, 540, 30)
        self.assertLessEqual(before + after, 38)


class LoopTests(unittest.TestCase):
    def test_loop_closes_and_keeps_the_interior(self):
        joints, channels = _take(301)
        plan = idle_loop.plan_loop(NAMES, joints, channels, 0, 240)
        self.assertEqual((plan.before, plan.after), (0, 60))
        rotation = plan.channels[("Hips", idle_loop.ROTATION)]
        location = plan.channels[("Hips", idle_loop.LOCATION)]
        self.assertEqual(len(rotation), 241)
        self.assertEqual(rotation[-1], rotation[0])
        self.assertEqual(location[-1], location[0])
        # The interior between the crossfades keeps the take's own values.
        self.assertEqual(location[120], tuple(channels[("Hips", idle_loop.LOCATION)][120]))
        # The wrap is as smooth as the take: no jump larger than the take's own steps.
        steps = [abs(location[i + 1][0] - location[i][0]) for i in range(240)]
        take_steps = [abs(joints[i + 1][1][0] - joints[i][1][0]) for i in range(300)]
        self.assertLess(max(steps), max(take_steps) * 1.5)

    def test_without_context_the_offset_spreads_over_the_loop(self):
        joints, channels = _take(241)
        plan = idle_loop.plan_loop(NAMES, joints, channels, 0, 240)
        self.assertEqual((plan.before, plan.after), (0, 0))
        location = plan.channels[("Hips", idle_loop.LOCATION)]
        self.assertEqual(location[-1], location[0])

    def test_search_can_move_the_range(self):
        joints, channels = _take(400)
        plan = idle_loop.plan_loop(NAMES, joints, channels, 60, 250, search=10)
        self.assertLessEqual(abs(plan.start - 60), 10)
        self.assertLessEqual(abs(plan.end - 250), 10)

    def test_root_travel_is_refused(self):
        joints, channels = _take(300)
        for f, row in enumerate(joints):
            row[0] = (0.001 * f, 0.0, 0.0)
        with self.assertRaisesRegex(LoopError, "root travel"):
            idle_loop.plan_loop(NAMES, joints, channels, 0, 240)

    def test_large_corrections_are_refused(self):
        joints, channels = _take(300, drift=0.01)
        with self.assertRaisesRegex(LoopError, "location correction"):
            idle_loop.plan_loop(NAMES, joints, channels, 0, 240)

    def test_short_or_outside_ranges_are_refused(self):
        joints, channels = _take(300)
        with self.assertRaisesRegex(LoopError, "at least"):
            idle_loop.plan_loop(NAMES, joints, channels, 0, 40)
        with self.assertRaisesRegex(LoopError, "outside"):
            idle_loop.plan_loop(NAMES, joints, channels, 0, 400)

    def test_foot_drift_is_refused(self):
        joints, _ = _take(300)
        moved = [[list(p) for p in row] for row in joints[:241]]
        moved[100][2] = (0.2, 0.0, 0.0)
        with self.assertRaisesRegex(LoopError, "LeftFoot"):
            idle_loop.check_feet(NAMES, joints, [[tuple(p) for p in row] for row in moved], 0)

    def test_summary_reports_the_seam(self):
        joints, channels = _take(301)
        plan = idle_loop.plan_loop(NAMES, joints, channels, 0, 240)
        summary = plan.summary(joints, joints[0:241])
        self.assertEqual(summary["crossfade_after"], 60)
        self.assertGreater(summary["take_largest_step_m"], 0.0)


if __name__ == "__main__":
    unittest.main()
