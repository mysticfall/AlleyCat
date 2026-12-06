"""Headless Blender check of the locomotion workflow: measure a walk cycle and a turn episode, approve, save.

Skipped when Blender is not installed. The takes are keyed in the test on the project rig: a walk that carries the
root forward while the thighs swing, and a stationary left turn with alternating foot lifts.
"""
from __future__ import annotations

import json
import os
import shutil
import subprocess
import tempfile
import textwrap
import unittest
from pathlib import Path

from support import TOOL_ROOT

REPOSITORY = TOOL_ROOT.parents[1]
GAME = REPOSITORY / "game"
AUTHORING = GAME / "assets" / "animations" / "authoring"
BLENDER = shutil.which(os.environ.get("BLENDER", "blender"))

SCRIPT = textwrap.dedent('''
    import json, math, sys
    from pathlib import Path
    sys.path.insert(0, sys.argv[sys.argv.index("--") + 1])
    import bpy
    from mathutils import Matrix
    import animation_authoring
    from animation_authoring.blender import state, workspace
    from animation_authoring.core import editing, projects
    from animation_authoring.core import manifest as manifest_module

    game = sys.argv[sys.argv.index("--") + 2]
    ops = bpy.ops.animation_authoring
    result = {}
    animation_authoring.register()
    assert ops.open_project(owner="core") == {"FINISHED"}
    assert ops.add_variant(category="locomotion", variant_id="default", tags="relaxed",
                           description="walks easily") == {"FINISHED"}
    rig = workspace.project_rig()
    rig.animation_data_create()

    def key(action, frames, pose):
        rig.animation_data.action = action
        for name in ("Root", "LeftLeg", "RightLeg"):
            rig.pose.bones[name].rotation_mode = "QUATERNION"
        for frame in frames:
            for name, matrix in pose(frame).items():
                bone = rig.pose.bones[name]
                bone.matrix_basis = matrix
                bone.keyframe_insert("location", frame=frame, group=name)
                bone.keyframe_insert("rotation_quaternion", frame=frame, group=name)
        rig.animation_data.action = None

    root_rest = rig.data.bones["Root"].matrix_local

    def root(yaw, forward):
        world = Matrix.Translation((0.0, -forward, 0.0)) @ Matrix.Rotation(yaw, 4, "Z")
        return root_rest.inverted() @ world @ root_rest

    def walk(frame):
        swing = 0.4 * math.sin(2.0 * math.pi * frame / 36.0)
        return {"Root": root(0.0, 1.2 * frame / 30.0),
                "LeftLeg": Matrix.Rotation(swing, 4, "X"), "RightLeg": Matrix.Rotation(-swing, 4, "X")}

    def lift(frame, peak):
        return Matrix.Rotation(0.5 * max(0.0, 1.0 - abs(frame - peak) / 8.0), 4, "X")

    def turn(frame):
        progress = min(1.0, max(0.0, (frame - 50) / 60.0))
        yaw = 0.5 * math.pi * (0.5 - 0.5 * math.cos(math.pi * progress))
        return {"Root": root(yaw, 0.0), "LeftLeg": lift(frame, 65), "RightLeg": lift(frame, 95)}

    st = state.require()
    for take_id, role, frames, pose in (("walk", "forward", 241, walk), ("spin", "left_turn", 181, turn)):
        action = bpy.data.actions.new(take_id)
        key(action, range(1, frames + 1), pose)
        model = state.editable(st)
        take = manifest_module.Take(id=take_id, category="locomotion", role=role, body="both",
                                    provenance={"kind": "authored", "range": [0, frames]},
                                    frames={"count": workspace.frame_count(action), "rate": workspace.FPS})
        editing.add_take(model, take)
        workspace.adopt_action(action, take_id, st.owner)
        state.store(st, model)
        assert ops.select_take(take=take_id) == {"FINISHED"}
        assert ops.measure_take(use_timeline=False) == {"FINISHED"}
        measured = state.editable(st).take(take_id)
        result[take_id] = {"range": measured.range, "measurements": measured.measurements}
        assert ops.set_approval(approval="approved") == {"FINISHED"}
        result[take_id]["approval"] = state.editable(st).take(take_id).approval

    # Measuring the timeline range keeps an edited range.
    assert ops.select_take(take="walk") == {"FINISHED"}
    scene = workspace.workspace_scene()
    scene.frame_preview_start, scene.frame_preview_end = 61, 96
    assert ops.measure_take(use_timeline=True) == {"FINISHED"}
    result["timeline_range"] = state.editable(st).take("walk").range
    assert ops.save_project() == {"FINISHED"}
    with bpy.data.libraries.load(str(projects.core_owner(Path(game)).blend)) as (data, _):
        result["saved_actions"] = sorted(data.actions)
    animation_authoring.unregister()
    print("LOCOMOTION_RESULT=" + json.dumps(result))
''')


@unittest.skipIf(BLENDER is None, "Blender is not installed")
class BlenderLocomotionTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls) -> None:
        with tempfile.TemporaryDirectory(dir=GAME / "temp" if (GAME / "temp").is_dir() else None) as scratch:
            game = Path(scratch) / "game"
            (game / "assets" / "animations").mkdir(parents=True)
            (game / "assets" / "animations" / "authoring").symlink_to(AUTHORING)
            env = dict(os.environ, ANIMATION_AUTHORING_GAME_ROOT=str(game))
            completed = subprocess.run(
                [BLENDER, "--background", "--factory-startup", "--python-exit-code", "1", "--python-expr", SCRIPT,
                 "--", str(TOOL_ROOT), str(game)],
                capture_output=True, text=True, env=env, timeout=600, check=False)
        marker = next((line for line in completed.stdout.splitlines()
                       if line.startswith("LOCOMOTION_RESULT=")), None)
        if completed.returncode != 0 or marker is None:
            raise AssertionError(f"Blender failed ({completed.returncode}):\n{completed.stdout[-4000:]}\n"
                                 f"{completed.stderr[-4000:]}")
        cls.result = json.loads(marker.split("=", 1)[1])

    def test_walk_cycle_matches_the_swing(self) -> None:
        walk = self.result["walk"]
        cycle = walk["measurements"]["gait_cycle"]
        self.assertEqual(walk["range"][1] - walk["range"][0], 36)
        self.assertEqual(cycle["period"], 36)
        self.assertAlmostEqual(cycle["speed"], 1.2, places=2)
        self.assertAlmostEqual(cycle["direction"][2], 1.0, places=3)
        self.assertEqual(walk["approval"], "approved")

    def test_turn_episode_turns_left_with_both_feet(self) -> None:
        spin = self.result["spin"]
        record = spin["measurements"]["turn_reference"]
        self.assertGreater(record["signed_span_radians"], 1.2)
        self.assertEqual([foot["foot"] for foot in record["feet"]], ["LeftFoot", "RightFoot"])
        self.assertTrue(spin["range"][0] <= 65 and spin["range"][1] > 95)
        self.assertEqual(spin["approval"], "approved")

    def test_timeline_range_is_measured_as_edited(self) -> None:
        self.assertEqual(self.result["timeline_range"], [60, 96])

    def test_takes_are_saved(self) -> None:
        self.assertEqual(self.result["saved_actions"], ["take.spin", "take.walk"])


if __name__ == "__main__":
    unittest.main()
