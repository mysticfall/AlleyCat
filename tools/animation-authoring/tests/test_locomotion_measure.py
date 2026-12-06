import math
import unittest

import support  # noqa: F401

from animation_authoring.core import categories, locomotion_constraints, locomotion_measure as measure
from animation_authoring.core.manifest import Take

NAMES = ["Hips", "LeftLeg", "RightLeg", "LeftFoot", "RightFoot", "LeftToeBase", "RightToeBase"]


def _pose(position, yaw, left_lift, right_lift):
    """Joints of a stick figure at ``position`` facing ``yaw`` with each foot raised by its lift."""
    c, s = math.cos(yaw), math.sin(yaw)
    left = (c, 0.0, -s)          # the character's left in canonical space
    forward = (s, 0.0, c)
    x, z = position

    def at(side, up, ahead=0.0):
        return (x + left[0] * side + forward[0] * ahead, up, z + left[2] * side + forward[2] * ahead)

    return [
        at(0.0, 1.0),
        at(0.1, 0.9),
        at(-0.1, 0.9),
        at(0.1, 0.08 + left_lift),
        at(-0.1, 0.08 + right_lift),
        at(0.1, 0.02 + left_lift * 0.8, 0.12),
        at(-0.1, 0.02 + right_lift * 0.8, 0.12),
    ]


def _walk(frames=240, period=36, velocity=(0.0, 1.2), yaw=0.0):
    rows = []
    for f in range(frames):
        phase = 2 * math.pi * f / period
        position = (velocity[0] * f / 30, velocity[1] * f / 30)
        rows.append(_pose(position, yaw, max(0.0, 0.1 * math.sin(phase)), max(0.0, -0.1 * math.sin(phase))))
    return measure.Motion(NAMES, rows)


def _turn(frames=180, start=60, end=120, total=math.pi / 2):
    rows = []
    for f in range(frames):
        t = min(1.0, max(0.0, (f - start) / (end - start)))
        yaw = total * t * t * (3 - 2 * t)
        step = (f - start) / (end - start)
        left = 0.08 * math.sin(math.pi * step * 2) if 0 <= step <= 0.5 else 0.0
        right = 0.08 * math.sin(math.pi * (step - 0.5) * 2) if 0.5 <= step <= 1 else 0.0
        rows.append(_pose((0.0, 0.0), yaw, max(0.0, left), max(0.0, right)))
    return measure.Motion(NAMES, rows)


def _take(role, start, end):
    return Take(id="t", category="locomotion", role=role, body="both", provenance={}, frames={"count": 240,
                "rate": 30}, range=[start, end])


class GaitCycleTests(unittest.TestCase):
    def test_cycle_matches_the_gait_period(self):
        motion = _walk(period=36)
        start, end = measure.find_gait_cycle(motion)
        self.assertEqual(end - start, 36)
        self.assertGreaterEqual(start, 45)
        self.assertLessEqual(end, 240 - 46)

    def test_forward_cycle_record(self):
        motion = _walk(period=36)
        record = measure.measure_gait_cycle(motion, 60, 96)
        self.assertEqual(record["period"], 36)
        self.assertAlmostEqual(record["speed"], 1.2, places=4)
        self.assertEqual(record["direction"], [0.0, 0.0, 1.0])
        self.assertAlmostEqual(record["facing_radians"], 0.0)
        self.assertEqual(categories.check_gait_cycle(record, _take("forward", 60, 96)), [])

    def test_sidestep_direction_is_relative_to_facing(self):
        # Facing +X, the character's left is -Z, so moving -Z is a left sidestep.
        motion = _walk(velocity=(0.0, -0.3), yaw=math.pi / 2)
        record = measure.measure_gait_cycle(motion, 60, 96)
        self.assertEqual(record["direction"], [1.0, 0.0, 0.0])

    def test_short_take_is_refused(self):
        with self.assertRaises(measure.MeasureError):
            measure.find_gait_cycle(_walk(frames=15))

    def test_short_takes_still_find_the_full_cycle(self):
        # Four seconds leave too little room inside the margins for a 33-frame stride.
        start, end = measure.find_gait_cycle(_walk(frames=120, period=33))
        self.assertEqual(end - start, 33)

    def test_missing_joints_are_refused(self):
        with self.assertRaises(measure.MeasureError):
            measure.Motion(["Hips"], [[(0.0, 0.0, 0.0)]])


class TurnTests(unittest.TestCase):
    def test_episode_covers_the_rotation(self):
        start, end = measure.find_turn_episode(_turn(), 1)
        self.assertLessEqual(start, 66)
        self.assertGreaterEqual(end, 114)

    def test_wrong_direction_has_no_episode(self):
        with self.assertRaises(measure.MeasureError):
            measure.find_turn_episode(_turn(), -1)

    def test_turn_record(self):
        motion = _turn()
        record = measure.measure_turn(motion, 55, 125, 1)
        self.assertAlmostEqual(record["signed_span_radians"], math.pi / 2, places=4)
        self.assertAlmostEqual(record["duration_seconds"], 70 / 30, places=5)
        feet = [foot["foot"] for foot in record["feet"]]
        self.assertEqual(feet, ["LeftFoot", "RightFoot"])
        left = record["feet"][0]
        self.assertEqual(left["lift"]["frame"], 75)
        self.assertLess(left["lift"]["frame"], left["recovery"]["frame"])
        self.assertEqual(categories.check_turn_reference(record, _take("left_turn", 55, 125)), [])

    def test_right_turn_sign(self):
        motion = _turn(total=-math.pi / 2)
        start, end = measure.find_turn_episode(motion, -1)
        record = measure.measure_turn(motion, start, end, -1)
        self.assertLess(record["signed_span_radians"], 0)
        with self.assertRaises(measure.MeasureError):
            measure.measure_turn(motion, start, end, 1)

    def test_blender_conversion(self):
        # Blender forward is -Y; canonical forward is +Z.
        self.assertEqual(measure.from_blender((1.0, -2.0, 3.0)), (1.0, 3.0, 2.0))


class ConstraintTests(unittest.TestCase):
    def test_gait_path_follows_the_role(self):
        built = locomotion_constraints.build("left_noncross", 8.0)
        path = built[0]
        self.assertEqual(path["type"], "root2d")
        self.assertEqual(path["frame_indices"][-1], 239)
        self.assertGreater(path["smooth_root_2d"][-1][0], 2.0)
        pins = [entry for entry in built[1:]]
        self.assertEqual({pin["type"] for pin in pins}, {"left-foot", "right-foot"})
        for pin in pins:
            self.assertTrue(all(0 < frame < 239 for frame in pin["frame_indices"]))
            self.assertEqual(len(pin["frame_indices"]), len(pin["local_joints_rot"]))

    def test_turn_pins_heading_only_at_the_ends(self):
        heading, path = locomotion_constraints.build("right_turn", 6.0)
        self.assertEqual(heading["frame_indices"], [0, 179])
        end = heading["global_root_heading"][-1]
        self.assertAlmostEqual(math.atan2(end[1], end[0]), -math.pi / 2)
        self.assertNotIn("global_root_heading", path)

    def test_unknown_role_is_refused(self):
        with self.assertRaises(ValueError):
            locomotion_constraints.build("jump", 4.0)


if __name__ == "__main__":
    unittest.main()
