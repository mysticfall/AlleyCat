"""Headless Blender check of posing SOMA with the control rig and generating from the captured pose (TR35-36).

The pose is set through the Rigify controls (an IK hand target, the torso and the head), keyed and captured with the
Add Pose operator. The capture is checked against the evaluated SOMA copy with the conversion proven against Kimodo's
own output. Generation runs the real Generate operator with stub ``kimodo_gen`` and ``ffmpeg`` executables; the
run's samples are written directly, as in ``test_blender_generation``. Skipped when Blender is not installed.
"""
from __future__ import annotations

import json
import os
import shutil
import stat
import subprocess
import tempfile
import textwrap
import unittest
from pathlib import Path

from support import TOOL_ROOT
from test_blender_generation import BVH

REPOSITORY = TOOL_ROOT.parents[1]
GAME = REPOSITORY / "game"
ANIMATIONS = GAME / "assets" / "animations"
BLENDER = shutil.which(os.environ.get("BLENDER", "blender"))

SCRIPT = textwrap.dedent('''
    import json, math, sys
    from pathlib import Path
    sys.path.insert(0, sys.argv[sys.argv.index("--") + 1])
    import bpy
    from mathutils import Matrix, Quaternion, Vector
    import animation_authoring
    from animation_authoring.blender import control_rig, runs, state, workspace
    from animation_authoring.core import generation, projects

    game, bvh = sys.argv[sys.argv.index("--") + 2:]
    game = Path(game)
    ops = bpy.ops.animation_authoring
    result = {}
    animation_authoring.register()
    assert ops.open_project(owner="core") == {"FINISHED"}
    assert ops.add_variant(category="idle", variant_id="default", tags="calm",
                           description="stands calmly") == {"FINISHED"}
    scene = workspace.workspace_scene()
    objects_before = sorted(obj.name for obj in bpy.data.objects)

    assert ops.show_control_rig() == {"FINISHED"}
    rig, copy = control_rig.control_rig(), control_rig.source_copy()
    project = workspace.project_rig()
    result["shown"] = {"rig": rig.name, "copy": copy.name, "frame_start": scene.frame_start,
                       "in_workspace": rig.name in scene.collection.all_objects,
                       "in_project": rig.name in workspace.project_scene().collection.all_objects}

    # Pose through the Rigify controls and key them at clip frame 15.
    controls = rig.pose.bones
    hand, torso, head = controls["hand_ik.L"], controls["torso"], controls["head"]
    head.rotation_mode = "XYZ"
    keyed = ((hand, "location"), (torso, "location"), (head, "rotation_euler"))
    for bone, path in keyed:
        bone.keyframe_insert(path, frame=0)
    target = Vector((0.35, -0.25, 1.0))
    hand.matrix = Matrix.Translation(target) @ hand.matrix.to_3x3().to_4x4()
    torso.matrix = Matrix.Translation(torso.matrix.translation + Vector((0.0, 0.0, -0.12))) @ \
        torso.matrix.to_3x3().to_4x4()
    head.rotation_euler = (0.3, 0.2, 0.0)
    for bone, path in keyed:
        bone.keyframe_insert(path, frame=15)
    scene.frame_set(15)
    assert ops.add_pose() == {"FINISHED"}

    # Oracle: the conversion proven against Kimodo, applied to the evaluated SOMA copy at frame 15.
    names = json.loads((game / "assets/animations/motionbricks/poses.json").read_text())["names"]
    A = Matrix(((1, 0, 0), (0, 0, 1), (0, -1, 0)))
    scene.frame_set(15)
    evaluated = copy.evaluated_get(scene.view_layers[0].depsgraph)
    world = copy.matrix_world.to_3x3()
    glob = {}
    for name in names:
        posed = (world @ evaluated.pose.bones[name].matrix.to_3x3()).normalized()
        rest = (world @ copy.data.bones[name].matrix_local.to_3x3()).normalized()
        glob[name] = A @ (posed @ rest.inverted()) @ A.inverted()
    expected = []
    for name in names:
        parent = evaluated.pose.bones[name].parent
        while parent is not None and parent.name not in glob:
            parent = parent.parent
        expected.append(glob[name] if parent is None else glob[parent.name].inverted() @ glob[name])
    hips = A @ (evaluated.matrix_world @ evaluated.pose.bones["Hips"].head)

    stored = json.loads(control_rig.poses_file(game, "core").read_text())
    pose = stored["poses"][0]
    def as_matrix(vector):
        vector = Vector(vector)
        return Quaternion(vector.normalized(), vector.length).to_matrix() if vector.length else Matrix.Identity(3)
    errors = [math.degrees(as_matrix(v).to_quaternion().rotation_difference(e.to_quaternion()).angle)
              for v, e in zip(pose["rotations"], expected)]
    hand_soma = evaluated.matrix_world @ evaluated.pose.bones["LeftHand"].head
    preview = workspace.preview_rig("female")
    preview_eval = preview.evaluated_get(scene.view_layers[0].depsgraph)
    preview_error = max(math.degrees(preview_eval.pose.bones[n].matrix.to_quaternion().rotation_difference(
        evaluated.pose.bones[n].matrix.to_quaternion()).angle) for n in names)
    result["capture"] = {
        "frame": pose["frame"], "count": len(pose["rotations"]), "worst_degrees": max(errors),
        "rotated_joints": sum(1 for e in expected if math.degrees(e.to_quaternion().angle) > 5.0),
        "root": pose["root"], "expected_root": list(hips),
        "hand_to_ik_target": (hand_soma - target).length,
        "preview_worst_degrees": preview_error,
        "helpers_constrained": sorted(b.name for obj in (copy, preview) for b in obj.pose.bones
                                      if workspace.is_helper_bone(b.name) and b.constraints
                                      and any(c.name.startswith(control_rig.PREVIEW_CONSTRAINT) or c.target == rig
                                              for c in b.constraints)),
    }
    scene.frame_set(0)
    result["capture"]["frame0_hand"] = list(evaluated.matrix_world @ copy.evaluated_get(
        scene.view_layers[0].depsgraph).pose.bones["LeftHand"].head)

    # Out-of-range poses are refused; a long enough run records the pose in its constraints.
    st = state.require()
    def generate(duration):
        try:
            return sorted(ops.generate(role="loop", prompt="A person reaches out.", duration=duration, samples=2,
                                       seed=11))
        except RuntimeError as error:
            return str(error)
    result["short_run"] = generate(0.5)
    result["runs_after_short"] = len(generation.list_runs(game, "core"))
    assert generate(1.0) == ["FINISHED"]
    directory = Path(st.run)
    runs.cancel(directory)
    run = generation.load_run(directory)
    written = json.loads((directory / "constraints.json").read_text())
    output = generation.RunLayout(directory).output
    output.mkdir(parents=True, exist_ok=True)
    for sample in range(2):
        (output / f"{output.name}_{sample:02d}.bvh").write_text(Path(bvh).read_text())
    runs.load_samples(directory)
    runs.preview_sample(directory, 0)
    model = state.editable(st)
    take = runs.pick(model, st.owner, directory, 0, "both")
    state.store(st, model)
    result["run"] = {"constraints": run.constraints, "written": written,
                     "provenance": take.provenance.get("constraints"), "pose_rotations": pose["rotations"],
                     "pose_root": pose["root"]}

    # Saving the project while the rig is shown and keyed.
    assert ops.save_project() == {"FINISHED"}
    blend = projects.core_owner(game).blend

    # Hiding keeps the rig and its keys in the workspace file; showing again restores them.
    assert ops.hide_control_rig() == {"FINISHED"}
    rig_file = control_rig.rig_file(game, "core")
    result["hidden"] = {"tagged": [obj.name for obj in bpy.data.objects if obj.get(control_rig.TAG)],
                        "objects_same": sorted(obj.name for obj in bpy.data.objects) == objects_before,
                        "preview_constraints": sum(len(b.constraints) for b in preview.pose.bones
                                                   if any(c.name.startswith(control_rig.PREVIEW_CONSTRAINT)
                                                          for c in b.constraints)),
                        "rig_file": rig_file.is_file()}
    assert ops.show_control_rig() == {"FINISHED"}
    reloaded = control_rig.control_rig()
    action = reloaded.animation_data.action if reloaded.animation_data else None
    scene.frame_set(15)
    result["reloaded"] = {"keyed": sorted(workspace.animated_bones(action)) if action else [],
                          "same_pose": control_rig.capture(game).rotations == pose["rotations"]}
    assert ops.hide_control_rig(discard=True) == {"FINISHED"}
    result["discarded"] = {"rig_file": rig_file.is_file(),
                           "poses_kept": control_rig.poses_file(game, "core").is_file()}

    # Inspect the saved project file itself.
    bpy.ops.wm.open_mainfile(filepath=str(blend))
    source = bpy.data.objects["Kimodo_Source"]
    result["saved"] = {
        "objects": sorted(obj.name for obj in bpy.data.objects),
        "armatures": sorted(arm.name for arm in bpy.data.armatures),
        "actions": sorted(action.name for action in bpy.data.actions),
        "texts": sorted(text.name for text in bpy.data.texts),
        "constraints": sum(len(bone.constraints) for bone in source.pose.bones) + len(source.constraints),
        "drivers": len(source.animation_data.drivers) if source.animation_data else 0,
        "data_drivers": len(source.data.animation_data.drivers) if source.data.animation_data else 0,
    }
    print("CONTROL_RIG_RESULT=" + json.dumps(result))
''')

STUB = "#!/bin/sh\nexit 0\n"


@unittest.skipIf(BLENDER is None, "Blender is not installed")
class BlenderControlRigTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls) -> None:
        with tempfile.TemporaryDirectory(dir=GAME / "temp" if (GAME / "temp").is_dir() else None) as scratch:
            game = Path(scratch) / "game"
            (game / "assets" / "animations").mkdir(parents=True)
            for name in ("authoring", "motionbricks"):
                (game / "assets" / "animations" / name).symlink_to(ANIMATIONS / name)
            bvh = Path(scratch) / "sample.bvh"
            bvh.write_text(BVH)
            stubs = Path(scratch) / "bin"
            stubs.mkdir()
            for name in ("kimodo_gen", "ffmpeg"):
                (stubs / name).write_text(STUB)
                (stubs / name).chmod(stat.S_IRWXU)
            env = dict(os.environ, ANIMATION_AUTHORING_GAME_ROOT=str(game),
                       PATH=f"{stubs}{os.pathsep}{os.environ.get('PATH', '')}")
            completed = subprocess.run(
                [BLENDER, "--background", "--factory-startup", "--python-exit-code", "1", "--python-expr", SCRIPT,
                 "--", str(TOOL_ROOT), str(game), str(bvh)],
                capture_output=True, text=True, env=env, timeout=900, check=False)
        marker = next((line for line in completed.stdout.splitlines() if line.startswith("CONTROL_RIG_RESULT=")),
                      None)
        if completed.returncode != 0 or marker is None:
            raise AssertionError(f"Blender failed ({completed.returncode}):\n{completed.stdout[-4000:]}\n"
                                 f"{completed.stderr[-4000:]}")
        cls.result = json.loads(marker.split("=", 1)[1])

    def test_control_rig_is_a_workspace_object_outside_the_project(self) -> None:
        shown = self.result["shown"]
        self.assertTrue(shown["in_workspace"])
        self.assertFalse(shown["in_project"])
        self.assertEqual(shown["frame_start"], 0)

    def test_posing_the_ik_controls_poses_soma_and_the_reference_bodies(self) -> None:
        capture = self.result["capture"]
        # The IK hand target pulls SOMA's hand; the metarig's 2 mm elbow bend leaves a few millimetres at most.
        self.assertLess(capture["hand_to_ik_target"], 0.005)
        self.assertGreater((sum((a - b) ** 2 for a, b in zip(capture["frame0_hand"], [0.35, -0.25, 1.0]))) ** 0.5,
                           0.1)
        self.assertGreaterEqual(capture["rotated_joints"], 5)
        self.assertLess(capture["preview_worst_degrees"], 0.01)
        self.assertEqual(capture["helpers_constrained"], [])

    def test_captured_constraint_matches_the_evaluated_soma_pose(self) -> None:
        capture = self.result["capture"]
        self.assertEqual(capture["frame"], 15)
        self.assertEqual(capture["count"], 77)
        self.assertLess(capture["worst_degrees"], 0.1)
        for actual, expected in zip(capture["root"], capture["expected_root"], strict=True):
            self.assertAlmostEqual(actual, expected, places=6)
        # The torso control lowered the hips by 12 cm (Kimodo Y is up).
        self.assertAlmostEqual(capture["root"][1], 1.0 - 0.12, places=3)

    def test_out_of_range_poses_refuse_the_run(self) -> None:
        self.assertIn("outside the 0.5 s clip", self.result["short_run"])
        self.assertEqual(self.result["runs_after_short"], 0)

    def test_run_and_picked_take_record_the_pose_constraint(self) -> None:
        run = self.result["run"]
        expected = [{"type": "fullbody", "frame_indices": [15], "local_joints_rot": [run["pose_rotations"]],
                     "root_positions": [run["pose_root"]]}]
        self.assertEqual(run["constraints"], expected)
        self.assertEqual(run["written"], expected)
        self.assertEqual(run["provenance"], expected)

    def test_hiding_keeps_the_rig_and_keys_in_the_workspace_file(self) -> None:
        hidden = self.result["hidden"]
        self.assertEqual(hidden["tagged"], [])
        self.assertTrue(hidden["objects_same"])
        self.assertEqual(hidden["preview_constraints"], 0)
        self.assertTrue(hidden["rig_file"])
        reloaded = self.result["reloaded"]
        self.assertTrue({"hand_ik.L", "torso", "head"} <= set(reloaded["keyed"]))
        self.assertTrue(reloaded["same_pose"])
        self.assertEqual(self.result["discarded"], {"rig_file": False, "poses_kept": True})

    def test_saved_project_holds_no_control_rig_and_a_clean_source_rig(self) -> None:
        saved = self.result["saved"]
        self.assertEqual(saved["objects"], ["Kimodo_Source"])
        self.assertEqual(saved["armatures"], ["Kimodo_Source"])
        self.assertTrue(all(name.startswith("take.") for name in saved["actions"]), saved["actions"])
        self.assertEqual(saved["texts"], [])
        self.assertEqual((saved["constraints"], saved["drivers"], saved["data_drivers"]), (0, 0, 0))


if __name__ == "__main__":
    unittest.main()
