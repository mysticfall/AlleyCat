"""Full-body pose constraints: rotation conversion, constraint assembly, frame validation, merging and storage."""
from __future__ import annotations

import json
import math
import tempfile
import unittest
from pathlib import Path

import support  # noqa: F401 - puts the tool on the import path

from animation_authoring.core import pose_constraints as poses

IDENTITY = [[1.0, 0.0, 0.0], [0.0, 1.0, 0.0], [0.0, 0.0, 1.0]]
QUARTER_Z = [[0.0, -1.0, 0.0], [1.0, 0.0, 0.0], [0.0, 0.0, 1.0]]
"""90 degrees about Blender's Z (up) axis."""


def _pose(frame: int, value: float = 0.0) -> poses.Pose:
    return poses.Pose(frame, [[value, 0.0, 0.0] for _ in range(poses.JOINTS)], [0.0, 0.9, 0.0])


def _assert_vector(case: unittest.TestCase, actual, expected) -> None:
    for a, e in zip(actual, expected, strict=True):
        case.assertAlmostEqual(a, e, places=6)


class RotationTests(unittest.TestCase):
    def test_axis_angle_of_known_rotations(self) -> None:
        _assert_vector(self, poses.axis_angle(IDENTITY), [0.0, 0.0, 0.0])
        _assert_vector(self, poses.axis_angle(QUARTER_Z), [0.0, 0.0, math.pi / 2])
        half_x = [[1.0, 0.0, 0.0], [0.0, -1.0, 0.0], [0.0, 0.0, -1.0]]
        self.assertAlmostEqual(abs(poses.axis_angle(half_x)[0]), math.pi, places=6)

    def test_rotation_vector_round_trip(self) -> None:
        vector = [0.3, -1.1, 0.7]
        _assert_vector(self, poses.axis_angle(poses.rotation(vector)), vector)


class CanonicalPoseTests(unittest.TestCase):
    def test_rest_pose_has_no_rotation_and_converts_the_root_to_y_up(self) -> None:
        rest = [QUARTER_Z, IDENTITY]
        rotations, root = poses.canonical_pose([-1, 0], rest, rest, [0.1, 0.2, 0.9])
        self.assertEqual(rotations, [[0.0, 0.0, 0.0], [0.0, 0.0, 0.0]])
        # Blender (x, y, z) with -Y forward and Z up is Kimodo (x, z, -y).
        _assert_vector(self, root, [0.1, 0.9, -0.2])

    def test_turning_about_blender_up_is_turning_about_kimodo_up(self) -> None:
        rest = [IDENTITY, QUARTER_Z]
        posed = [IDENTITY, poses.multiply(QUARTER_Z, QUARTER_Z)]
        rotations, _ = poses.canonical_pose([-1, 0], posed, rest, [0.0, 0.0, 1.0])
        _assert_vector(self, rotations[0], [0.0, 0.0, 0.0])
        _assert_vector(self, rotations[1], [0.0, math.pi / 2, 0.0])

    def test_a_child_turned_with_its_parent_has_no_local_rotation(self) -> None:
        rest = [IDENTITY, IDENTITY]
        rotations, _ = poses.canonical_pose([-1, 0], [QUARTER_Z, QUARTER_Z], rest, [0.0, 0.0, 1.0])
        _assert_vector(self, rotations[0], [0.0, math.pi / 2, 0.0])
        _assert_vector(self, rotations[1], [0.0, 0.0, 0.0])

    def test_joints_must_follow_their_parents(self) -> None:
        with self.assertRaises(poses.PoseError):
            poses.canonical_pose([1, -1], [IDENTITY] * 2, [IDENTITY] * 2, [0.0, 0.0, 0.0])


class ConstraintTests(unittest.TestCase):
    def test_poses_become_one_fullbody_constraint_in_frame_order(self) -> None:
        stored = poses.PoseSet()
        stored.add(_pose(30, 0.2))
        stored.add(_pose(0, 0.1))
        constraint = poses.fullbody_constraint(stored, 2.0)
        self.assertEqual(constraint["type"], "fullbody")
        self.assertEqual(constraint["frame_indices"], [0, 30])
        self.assertEqual(len(constraint["local_joints_rot"]), 2)
        self.assertEqual(len(constraint["local_joints_rot"][0]), poses.JOINTS)
        self.assertEqual(constraint["local_joints_rot"][1][0], [0.2, 0.0, 0.0])
        self.assertEqual(constraint["root_positions"], [[0.0, 0.9, 0.0], [0.0, 0.9, 0.0]])

    def test_adding_at_an_existing_frame_replaces_that_pose(self) -> None:
        stored = poses.PoseSet()
        self.assertFalse(stored.add(_pose(5, 0.1)))
        self.assertTrue(stored.add(_pose(5, 0.4)))
        self.assertEqual(stored.frames(), [5])
        self.assertEqual(stored.poses[0].rotations[0][0], 0.4)

    def test_frames_outside_the_clip_are_refused(self) -> None:
        stored = poses.PoseSet()
        stored.add(_pose(0))
        stored.add(_pose(60))
        # 2 s at 30 fps is frames 0-59.
        with self.assertRaisesRegex(poses.PoseError, r"frames 60 are outside the 2 s clip \(frames 0–59\)"):
            poses.fullbody_constraint(stored, 2.0)
        self.assertEqual(poses.fullbody_constraint(stored, 2.04)["frame_indices"], [0, 60])

    def test_same_pose_at_start_and_end_repeats_frame_zero_at_the_last_frame(self) -> None:
        stored = poses.PoseSet(same_start_end=True)
        stored.add(_pose(0, 0.3))
        stored.add(_pose(100, 0.5))
        constraint = poses.fullbody_constraint(stored, 8.0)
        self.assertEqual(constraint["frame_indices"], [0, 100, 239])
        self.assertEqual(constraint["local_joints_rot"][2], constraint["local_joints_rot"][0])
        self.assertEqual(constraint["root_positions"][2], constraint["root_positions"][0])

    def test_same_pose_at_start_and_end_needs_a_start_pose_and_a_free_last_frame(self) -> None:
        with self.assertRaisesRegex(poses.PoseError, "pose at frame 0"):
            poses.fullbody_constraint(poses.PoseSet([_pose(10)], same_start_end=True), 8.0)
        with self.assertRaisesRegex(poses.PoseError, "pose at frame 0"):
            poses.fullbody_constraint(poses.PoseSet(same_start_end=True), 8.0)
        with self.assertRaisesRegex(poses.PoseError, "Frame 59 already has its own pose"):
            poses.fullbody_constraint(poses.PoseSet([_pose(0), _pose(59)], same_start_end=True), 2.0)

    def test_no_poses_add_no_constraint(self) -> None:
        self.assertIsNone(poses.fullbody_constraint(poses.PoseSet(), 8.0))

    def test_merge_keeps_recipe_constraints_first_and_drops_empty_lists(self) -> None:
        recipe = [{"type": "root2d"}]
        pose = [{"type": "fullbody"}]
        self.assertEqual(poses.merge(recipe, pose), recipe + pose)
        self.assertEqual(poses.merge(None, pose), pose)
        self.assertIsNone(poses.merge(None, None))
        self.assertIsNone(poses.merge([], None))

    def test_incomplete_poses_are_refused(self) -> None:
        with self.assertRaises(poses.PoseError):
            poses.PoseSet().add(poses.Pose(0, [[0.0, 0.0, 0.0]], [0.0, 0.0, 0.0]))
        with self.assertRaises(poses.PoseError):
            poses.PoseSet().add(_pose(-1))


class StorageTests(unittest.TestCase):
    def test_round_trip_and_missing_file(self) -> None:
        with tempfile.TemporaryDirectory() as scratch:
            path = poses.poses_path(Path(scratch))
            self.assertEqual(poses.load(path).poses, [])
            stored = poses.PoseSet(same_start_end=True)
            stored.add(_pose(12, 0.25))
            poses.save(path, stored)
            loaded = poses.load(path)
            self.assertTrue(loaded.same_start_end)
            self.assertEqual(loaded.frames(), [12])
            self.assertEqual(loaded.poses[0].rotations, stored.poses[0].rotations)
            self.assertEqual(json.loads(path.read_text())["schema"], poses.SCHEMA)
            self.assertEqual([p.name for p in path.parent.iterdir()], [poses.POSES_FILE])

    def test_rig_and_poses_live_together_in_the_workspace(self) -> None:
        root = Path("game/temp/animation-authoring/core")
        self.assertEqual(poses.rig_path(root), root / "pose" / "control_rig.blend")
        self.assertEqual(poses.poses_path(root), root / "pose" / "poses.json")

    def test_other_files_are_refused(self) -> None:
        with tempfile.TemporaryDirectory() as scratch:
            path = Path(scratch) / "poses.json"
            path.write_text('{"schema": "other"}')
            with self.assertRaises(poses.PoseError):
                poses.load(path)


if __name__ == "__main__":
    unittest.main()
