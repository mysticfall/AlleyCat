"""Headless Blender checks of the extension's workspace: project creation, take import, saving and reopening.

Skipped when Blender is not installed. Runs against a temporary game directory whose calibrated setups are the
repository's own, linked read-only; the test checks they are left untouched.
"""
from __future__ import annotations

import hashlib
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
# Any take Action in the core project will do as an import source; the longest keeps the range check valid.
CORE_PROJECT = GAME / "assets" / "animations" / "animations.blend"
_CORE_TAKE = max(json.loads((GAME / "assets" / "animations" / "animations.json").read_text())["takes"],
                 key=lambda take: take["frames"]["count"])
IDLE_SOURCE = CORE_PROJECT
IDLE_ACTION = "take." + _CORE_TAKE["id"]
IDLE_FRAMES = _CORE_TAKE["frames"]["count"]
BLENDER = shutil.which(os.environ.get("BLENDER", "blender"))

SCRIPT = textwrap.dedent('''
    import json, sys
    from pathlib import Path
    sys.path.insert(0, sys.argv[sys.argv.index("--") + 1])
    import bpy
    import animation_authoring
    from animation_authoring.blender import state, workspace
    from animation_authoring.core import editing, projects

    idle_source, idle_action, scratch = sys.argv[sys.argv.index("--") + 2:]
    ops = bpy.ops.animation_authoring
    result = {}
    animation_authoring.register()

    assert ops.open_project(owner="core") == {"FINISHED"}
    rig = workspace.project_rig()
    bones = [bone.name for bone in rig.data.bones]
    result["rig"] = {"name": rig.name, "bones": len(bones),
                     "helpers": [name for name in bones if workspace.is_helper_bone(name)],
                     "constraints": sum(len(bone.constraints) for bone in rig.pose.bones)}
    result["previews"] = sorted(c.name for c in bpy.data.collections if c.get(workspace.BODY_TAG))
    result["preview_rigs"] = [workspace.preview_rig(body) is not None for body in ("female", "male")]
    def _visible_bodies():
        view_layer = workspace.workspace_scene().view_layers[0]
        return sorted({obj.name.split(".")[0] for obj in workspace.workspace_scene().objects
                       if obj.type == "MESH" and obj.visible_get(view_layer=view_layer)} & {"Female", "Male"})
    result["body_switch"] = []
    for body in ("male", "female"):
        ops.show_body(body=body)
        result["body_switch"].append(_visible_bodies())

    assert ops.add_variant(category="idle", variant_id="default", tags="calm relaxed",
                           description="stands calmly") == {"FINISHED"}
    assert ops.import_take(filepath=idle_source, action=idle_action, role="loop", body="male") == {"FINISHED"}
    st = state.require()
    take = state.selected_take(st)
    result["take"] = {"id": take.id, "frames": take.frames, "provenance": take.provenance["kind"]}
    st.take = ""
    state.sync_takes(st)
    result["list"] = {"names": [item.name for item in st.takes], "index_before": st.take_index}
    st.take_index = 0
    result["list"]["selected_by_index"] = st.take
    assert ops.play_take(take=take.id, body="male") == {"FINISHED"}
    result["list"]["after_play"] = {"index": st.take_index, "body": st.body,
                                    "action": workspace.preview_rig("male").animation_data.action.name}
    assert ops.rename_take(new_id="renamed_loop") == {"FINISHED"}
    result["rename"] = {"take": st.take, "actions": sorted(workspace.take_actions()),
                        "listed": [item.name for item in st.takes]}
    assert ops.rename_take(new_id="default_loop_male") == {"FINISHED"}

    scene = workspace.workspace_scene()
    scene.use_preview_range = True
    start = workspace.frame_start(workspace.take_actions()[take.action])
    scene.frame_preview_start, scene.frame_preview_end = start + 10, start + 129
    assert ops.set_range() == {"FINISHED"}
    result["range"] = state.selected_take(st).range
    def outcome(operator, **arguments):
        try:
            return list(operator(**arguments))
        except RuntimeError:
            return ["CANCELLED"]

    result["approval_without_measurement"] = outcome(ops.set_approval, approval="approved")
    result["approval_after_refusal"] = state.selected_take(st).approval
    assert ops.assign_take(role="loop") == {"FINISHED"}

    # An Action that keys a calibration helper is refused (TR12).
    helper = bpy.data.actions.new("helper_keys")
    carrier = bpy.data.objects.new("helper_carrier", rig.data)
    carrier.animation_data_create().action = helper
    curve = helper.fcurve_ensure_for_datablock(carrier, 'pose.bones["thigh_l_RET"].location', index=0)
    curve.keyframe_points.insert(1, 0.0)
    curve.keyframe_points.insert(10, 0.1)
    bpy.data.objects.remove(carrier)
    helper_keyed = sorted(workspace.animated_bones(helper))
    helper_blend = str(Path(scratch) / "helper.blend")
    bpy.data.libraries.write(helper_blend, {helper}, fake_user=True)
    bpy.data.actions.remove(helper)
    result["helper_keyed"] = helper_keyed
    result["helper_import"] = outcome(ops.import_take, filepath=helper_blend, action="helper_keys", role="loop",
                                      body="female")
    result["actions_after_helper"] = sorted(workspace.take_actions())

    assert ops.save_project() == {"FINISHED"}
    owner = state.owner_from_key(Path(scratch) / "game", "core")
    result["saved_state"] = owner.state

    with bpy.data.libraries.load(str(owner.blend)) as (data, _):
        result["saved"] = {kind: sorted(getattr(data, kind)) for kind in
                           ("objects", "armatures", "meshes", "materials", "images", "actions", "scenes",
                            "collections")}

    workspace.close_project()
    assert ops.open_project(owner="core") == {"FINISHED"}
    reopened = state.parsed(state.require())[0]
    result["reopened"] = {"variants": [v.id for v in reopened.variants], "takes": [t.id for t in reopened.takes],
                          "actions": sorted(workspace.take_actions()),
                          "rigs": sum(1 for o in bpy.data.objects if o.get(workspace.PROJECT_TAG))}
    animation_authoring.unregister()
    print("WORKSPACE_RESULT=" + json.dumps(result))
''')


def _digest(path: Path) -> str:
    return hashlib.sha256(path.read_bytes()).hexdigest()


@unittest.skipIf(BLENDER is None, "Blender is not installed")
class BlenderWorkspaceTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls) -> None:
        setups = sorted(AUTHORING.glob("reference/*/kimodo_retarget_setup.blend"))
        before = {path: _digest(path) for path in setups}
        with tempfile.TemporaryDirectory(dir=GAME / "temp" if (GAME / "temp").is_dir() else None) as scratch:
            game = Path(scratch) / "game"
            (game / "assets" / "animations").mkdir(parents=True)
            (game / "assets" / "animations" / "authoring").symlink_to(AUTHORING)
            env = dict(os.environ, ANIMATION_AUTHORING_GAME_ROOT=str(game))
            completed = subprocess.run(
                [BLENDER, "--background", "--factory-startup", "--python-exit-code", "1", "--python-expr", SCRIPT,
                 "--", str(TOOL_ROOT), str(IDLE_SOURCE), IDLE_ACTION, scratch],
                capture_output=True, text=True, env=env, timeout=600, check=False)
        cls.after = {path: _digest(path) for path in setups}
        cls.before = before
        marker = next((line for line in completed.stdout.splitlines() if line.startswith("WORKSPACE_RESULT=")), None)
        if completed.returncode != 0 or marker is None:
            raise AssertionError(f"Blender failed ({completed.returncode}):\n{completed.stdout[-4000:]}\n"
                                 f"{completed.stderr[-4000:]}")
        cls.result = json.loads(marker.split("=", 1)[1])

    def test_renaming_a_take_renames_its_action(self):
        self.assertEqual(self.result["rename"], {"take": "renamed_loop", "actions": ["take.renamed_loop"],
                                                 "listed": ["renamed_loop"]})

    def test_the_take_list_mirrors_the_project_and_drives_selection(self):
        listing = self.result["list"]
        self.assertEqual(listing["names"], ["default_loop_male"])
        self.assertEqual(listing["index_before"], -1)
        self.assertEqual(listing["selected_by_index"], "default_loop_male")
        self.assertEqual(listing["after_play"], {"index": 0, "body": "male", "action": "take.default_loop_male"})

    def test_the_body_toggle_switches_the_visible_character(self):
        self.assertEqual(self.result["body_switch"], [["Male"], ["Female"]])

    def test_project_rig_is_the_bare_soma_source(self) -> None:
        rig = self.result["rig"]
        self.assertEqual(rig["name"], "Kimodo_Source")
        self.assertEqual(rig["bones"], 78)
        self.assertEqual(rig["helpers"], [])
        self.assertEqual(rig["constraints"], 0)

    def test_setups_are_linked_for_preview_and_left_untouched(self) -> None:
        self.assertEqual(self.result["previews"], ["Female Preview", "Male Preview"])
        self.assertEqual(self.result["preview_rigs"], [True, True])
        self.assertEqual(self.before, self.after)

    def test_imported_take_is_a_named_candidate(self) -> None:
        take = self.result["take"]
        self.assertEqual(take["id"], "default_loop_male")
        self.assertEqual(take["provenance"], "imported")
        self.assertEqual(take["frames"], {"count": IDLE_FRAMES, "rate": 30})
        self.assertEqual(self.result["range"], [10, 130])
        self.assertEqual(self.result["approval_without_measurement"], ["CANCELLED"])
        self.assertEqual(self.result["approval_after_refusal"], "candidate")

    def test_helper_keys_are_refused(self) -> None:
        self.assertIn("thigh_l_RET", self.result["helper_keyed"])
        self.assertEqual(self.result["helper_import"], ["CANCELLED"])
        self.assertEqual(self.result["actions_after_helper"], ["take.default_loop_male"])

    def test_saved_blend_holds_only_the_rig_and_takes(self) -> None:
        saved = self.result["saved"]
        self.assertEqual(self.result["saved_state"], "complete")
        self.assertEqual(saved["objects"], ["Kimodo_Source"])
        self.assertEqual(len(saved["armatures"]), 1)
        self.assertEqual(saved["actions"], ["take.default_loop_male"])
        for kind in ("meshes", "materials", "images"):
            self.assertEqual(saved[kind], [], kind)

    def test_reopened_project_matches_the_saved_one(self) -> None:
        reopened = self.result["reopened"]
        self.assertEqual(reopened["variants"], ["default"])
        self.assertEqual(reopened["takes"], ["default_loop_male"])
        self.assertEqual(reopened["actions"], ["take.default_loop_male"])


if __name__ == "__main__":
    unittest.main()
