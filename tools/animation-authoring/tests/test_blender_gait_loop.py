"""Headless Blender check of walk loops: make a seamless multi-stride loop from a walk take, approve it, save.

Skipped when Blender is not installed. The walk is keyed in the test on the project rig like a Kimodo take: Root keyed
but still, the hips carrying the travel with a slight sway, and the legs swinging with strides that vary in size.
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
    from animation_authoring.blender import motion, state, workspace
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
    hips_rest = rig.data.bones["Hips"].matrix_local
    STRIDE = 36

    def pose(frame):
        phase = 2.0 * math.pi * frame / STRIDE
        variation = 1.0 + 0.04 * math.sin(2.0 * math.pi * frame / 97.0)
        sway = 0.02 * math.sin(phase) * variation
        swing = 0.4 * math.sin(phase) * variation
        hips = Matrix.Translation((sway, -1.2 * frame / 30.0, 0.01 * math.cos(phase))) @ hips_rest
        return hips, Matrix.Rotation(swing, 4, "X"), Matrix.Rotation(-swing, 4, "X")

    def key(action, frames):
        rig.animation_data.action = action
        for name in ("Root", "Hips", "LeftLeg", "RightLeg"):
            rig.pose.bones[name].rotation_mode = "QUATERNION"
        for frame in frames:
            hips, left, right = pose(frame)
            rig.pose.bones["Root"].matrix_basis = Matrix.Identity(4)
            bpy.context.view_layer.update()
            rig.pose.bones["Hips"].matrix = hips
            rig.pose.bones["LeftLeg"].matrix_basis = left
            rig.pose.bones["RightLeg"].matrix_basis = right
            for name in ("Root", "Hips", "LeftLeg", "RightLeg"):
                bone = rig.pose.bones[name]
                bone.keyframe_insert("location", frame=frame, group=name)
                bone.keyframe_insert("rotation_quaternion", frame=frame, group=name)
        rig.animation_data.action = None

    st = state.require()
    model = state.editable(st)
    for take_id, role in (("default_forward", "forward"), ("spin", "left_turn")):
        action = bpy.data.actions.new(take_id)
        key(action, range(1, 242))
        take = manifest_module.Take(id=take_id, category="locomotion", role=role, body="both",
                                    provenance={"kind": "authored", "range": [0, 241]},
                                    frames={"count": workspace.frame_count(action), "rate": workspace.FPS})
        editing.add_take(model, take)
        workspace.adopt_action(action, take_id, st.owner)
    state.store(st, model)

    # Turns are refused.
    assert ops.select_take(take="spin") == {"FINISHED"}
    try:
        result["turn"] = list(ops.gait_loop(width=15, use_timeline=False))
    except RuntimeError as error:
        result["turn"] = str(error)

    assert ops.select_take(take="default_forward") == {"FINISHED"}
    assert ops.gait_loop(width=15, use_timeline=False) == {"FINISHED"}
    model = state.editable(st)
    derived = model.take(st.take)
    result["derived"] = {"id": derived.id, "frames": derived.frames, "range": derived.range,
                         "provenance": derived.provenance, "measurements": derived.measurements}
    result["source_id"] = model.take(derived.provenance["take"]).id

    # Play the loop's first and last frame: the pose repeats, moved by the travel.
    loop = workspace.take_actions()[derived.action]
    first, last = int(loop.frame_range[0]), int(loop.frame_range[1])
    scene = workspace.workspace_scene()
    motion.assign(rig, loop)
    heads, rotations = {}, {}
    for frame in (first, last):
        scene.frame_set(frame)
        heads[frame] = {name: tuple(rig.matrix_world @ rig.pose.bones[name].head)
                        for name in ("Hips", "LeftFoot", "RightFoot", "Head")}
        rotations[frame] = {name: (rig.matrix_world @ rig.pose.bones[name].matrix).to_quaternion()
                            for name in ("Hips", "LeftLeg")}
    motion.assign(rig, None)
    travel = [b - a for a, b in zip(heads[first]["Hips"], heads[last]["Hips"])]
    result["travel"] = travel
    result["relative_mismatch"] = max(
        math.dist([p - h for p, h in zip(heads[first][name], heads[first]["Hips"])],
                  [p - h for p, h in zip(heads[last][name], heads[last]["Hips"])])
        for name in ("LeftFoot", "RightFoot", "Head"))
    result["rotation_mismatch"] = max(rotations[first][name].rotation_difference(rotations[last][name]).angle
                                      for name in ("Hips", "LeftLeg"))
    assert ops.set_approval(approval="approved") == {"FINISHED"}
    result["approval"] = state.editable(st).take(derived.id).approval
    assert ops.save_project() == {"FINISHED"}
    with bpy.data.libraries.load(str(projects.core_owner(Path(game)).blend)) as (data, _):
        result["saved_actions"] = sorted(data.actions)
    animation_authoring.unregister()
    print("GAIT_LOOP_RESULT=" + json.dumps(result))
''')


@unittest.skipIf(BLENDER is None, "Blender is not installed")
class BlenderGaitLoopTests(unittest.TestCase):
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
                       if line.startswith("GAIT_LOOP_RESULT=")), None)
        if completed.returncode != 0 or marker is None:
            raise AssertionError(f"Blender failed ({completed.returncode}):\n{completed.stdout[-4000:]}\n"
                                 f"{completed.stderr[-4000:]}")
        cls.result = json.loads(marker.split("=", 1)[1])

    def test_loop_is_a_derived_multi_stride_take(self) -> None:
        derived = self.result["derived"]
        self.assertEqual(derived["id"], "default_forward")
        self.assertEqual(self.result["source_id"], "default_forward_raw")
        self.assertEqual(derived["provenance"]["kind"], "derived")
        self.assertEqual(derived["provenance"]["operation"], "gait_loop")
        period = derived["frames"]["count"] - 1
        self.assertEqual(derived["range"], [0, period])
        start, end = derived["provenance"]["range"]
        self.assertEqual(end - start, period)
        # 241 frames less 45-frame margins hold four 36-frame strides; the ends may move by a few frames.
        self.assertLessEqual(abs(period - 4 * 36), 3)

    def test_loop_is_measured_over_its_whole_range(self) -> None:
        derived = self.result["derived"]
        cycle = derived["measurements"]["gait_cycle"]
        self.assertEqual(cycle["period"], derived["frames"]["count"] - 1)
        self.assertAlmostEqual(cycle["speed"], 1.2, delta=0.03)
        self.assertAlmostEqual(cycle["direction"][2], 1.0, places=3)

    def test_last_frame_repeats_the_first_moved_by_the_travel(self) -> None:
        period = self.result["derived"]["frames"]["count"] - 1
        travel = self.result["travel"]
        self.assertAlmostEqual(travel[1], -1.2 * period / 30.0, delta=0.03)
        self.assertLess(abs(travel[0]), 0.01)
        self.assertLess(abs(travel[2]), 1e-3)
        self.assertLess(self.result["relative_mismatch"], 1e-3)
        self.assertLess(self.result["rotation_mismatch"], 1e-3)

    def test_turns_are_refused(self) -> None:
        self.assertIn("not a gait role", str(self.result["turn"]))

    def test_loop_is_approved_and_saved(self) -> None:
        self.assertEqual(self.result["approval"], "approved")
        self.assertEqual(self.result["saved_actions"],
                         ["take.default_forward", "take.default_forward_raw", "take.spin"])


if __name__ == "__main__":
    unittest.main()
