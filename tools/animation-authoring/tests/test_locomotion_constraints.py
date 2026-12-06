"""Locomotion recipe constraint builders."""

import math
import unittest

import support  # noqa: F401

from animation_authoring.core import categories, locomotion, locomotion_constraints as lc


class GaitConstraintTests(unittest.TestCase):
    def test_forward_path_has_heading_and_steady_speed(self):
        constraints = lc.build("forward", 8.0)
        self.assertEqual([c["type"] for c in constraints], ["root2d"])
        path = constraints[0]
        frames = path["frame_indices"]
        self.assertEqual(frames[0], 0)
        self.assertEqual(frames[-1], 239)
        self.assertEqual(len(frames), len(path["smooth_root_2d"]))
        self.assertTrue(all(h == [1.0, 0.0] for h in path["global_root_heading"]))
        x, z = path["smooth_root_2d"][-1]
        self.assertAlmostEqual(x, 0.0)
        self.assertAlmostEqual(z, 0.596 * 239 / 30, places=3)

    def test_sidesteps_alternate_feet_above_the_path(self):
        for role, sign, lead in (("left_noncross", 1, "right-foot"), ("right_noncross", -1, "left-foot")):
            constraints = lc.build(role, 8.0)
            types = [c["type"] for c in constraints]
            self.assertEqual(types[0], "root2d")
            self.assertEqual(types[1], lead)
            self.assertEqual(set(types[1:]), {"left-foot", "right-foot"})
            lead_frames = constraints[1]["frame_indices"]
            other_frames = constraints[2]["frame_indices"]
            self.assertEqual(lead_frames[0], 15)
            self.assertEqual(other_frames[0], 30)
            self.assertTrue(set(lead_frames).isdisjoint(other_frames))
            for pin in constraints[1:]:
                for (x, z), root in zip(pin["smooth_root_2d"], pin["root_positions"]):
                    self.assertEqual(math.copysign(1, x), sign)
                    self.assertAlmostEqual(root[0], x)
                    self.assertAlmostEqual(root[2], z)
                    self.assertGreater(root[1], 0.9)
                self.assertTrue(all(len(pose) == 30 for pose in pin["local_joints_rot"]))
                self.assertTrue(max(pin["frame_indices"]) < 239)

    def test_crossovers_have_no_foot_pins(self):
        self.assertEqual([c["type"] for c in lc.build("left_cross", 8.0)], ["root2d"])


class TurnConstraintTests(unittest.TestCase):
    def test_turns_pin_heading_only_at_the_ends(self):
        for role, yaw in (("left_turn", math.pi / 2), ("right_turn", -math.pi / 2)):
            heading, path = lc.build(role, 6.0)
            self.assertEqual(heading["frame_indices"], [0, 179])
            self.assertEqual(heading["global_root_heading"][0], [1.0, 0.0])
            end = heading["global_root_heading"][1]
            self.assertAlmostEqual(end[0], round(math.cos(yaw), 6))
            self.assertAlmostEqual(end[1], round(math.sin(yaw), 6))
            self.assertNotIn("global_root_heading", path)
            self.assertTrue(all(0 < f < 179 for f in path["frame_indices"]))
            self.assertTrue(all(p == [0.0, 0.0] for p in path["smooth_root_2d"]))


class RecipeTests(unittest.TestCase):
    def test_every_locomotion_role_has_constraints_matching_duration(self):
        for role in (*locomotion.GAIT_ROLES, *locomotion.TURN_ROLES):
            recipe = locomotion.LOCOMOTION.recipes[role]
            constraints = recipe.constraints(4.0)
            last = max(f for c in constraints for f in c["frame_indices"])
            self.assertLessEqual(last, 119)
            self.assertIs(categories.require("locomotion"), locomotion.LOCOMOTION)

    def test_invalid_input_is_refused(self):
        with self.assertRaises(ValueError):
            lc.build("moonwalk", 8.0)
        with self.assertRaises(ValueError):
            lc.build("forward", 0.01)


if __name__ == "__main__":
    unittest.main()
