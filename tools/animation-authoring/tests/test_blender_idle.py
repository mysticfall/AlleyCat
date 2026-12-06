"""Headless Blender check of the idle workflow: prepare a seamless loop from an idle take, approve it, save.

Skipped when Blender is not installed. The source take is keyed in the test on the project rig, so the check
depends only on the calibrated setups.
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
    import animation_authoring
    from animation_authoring.blender import state, workspace
    from animation_authoring.core import editing, projects
    from animation_authoring.core import manifest as manifest_module

    game = sys.argv[sys.argv.index("--") + 2]
    ops = bpy.ops.animation_authoring
    result = {}
    animation_authoring.register()
    assert ops.open_project(owner="core") == {"FINISHED"}
    assert ops.add_variant(category="idle", variant_id="default", tags="calm",
                           description="stands calmly") == {"FINISHED"}

    # A breathing-like sway whose period does not divide the loop, so the seam needs a crossfade.
    rig = workspace.project_rig()
    action = bpy.data.actions.new("breathing")
    rig.animation_data_create()
    rig.animation_data.action = action
    for name in ("Spine1", "Chest"):
        rig.pose.bones[name].rotation_mode = "QUATERNION"
    for frame in range(1, 301, 2):
        phase = 2.0 * math.pi * frame / 47.0
        for name, amount in (("Spine1", 0.02), ("Chest", 0.015)):
            bone = rig.pose.bones[name]
            angle = amount * math.sin(phase)
            bone.rotation_quaternion = (math.cos(angle / 2), math.sin(angle / 2), 0.0, 0.0)
            bone.keyframe_insert("rotation_quaternion", frame=frame, group=name)
    rig.animation_data.action = None

    st = state.require()
    model = state.editable(st)
    source = manifest_module.Take(id="breathing", category="idle", role="loop", body="both",
                                  provenance={"kind": "authored", "range": [0, 300]},
                                  frames={"count": workspace.frame_count(action), "rate": workspace.FPS})
    editing.add_take(model, source)
    editing.set_range(source, 0, 241)
    workspace.adopt_action(action, source.id, st.owner)
    st.take = source.id
    state.store(st, model)

    # The operator uses the timeline preview range, which follows the take range after selection.
    assert ops.select_take(take=source.id) == {"FINISHED"}
    assert ops.prepare_loop(width=30, search=0) == {"FINISHED"}
    model = state.editable(st)
    derived = model.take(st.take)
    result["derived"] = {"id": derived.id, "frames": derived.frames, "range": derived.range,
                         "provenance": derived.provenance, "measurements": derived.measurements}
    loop = workspace.take_actions()[derived.action]
    first = loop.layers[0].strips[0].channelbag(loop.slots[0]).fcurves
    result["closed"] = all(abs(curve.evaluate(loop.frame_range[0]) - curve.evaluate(loop.frame_range[1])) < 1e-5
                           for curve in first)
    assert ops.set_approval(approval="approved") == {"FINISHED"}
    result["approval"] = state.editable(st).take(derived.id).approval
    variant = state.editable(st).variant("idle", "default")
    model = state.editable(st)
    editing.assign(model.variant("idle", "default"), "loop", "both", derived.id)
    state.store(st, model)
    result["supported"] = sorted(manifest_module.supported_bodies(state.editable(st),
                                                                  state.editable(st).variant("idle", "default")))
    assert ops.save_project() == {"FINISHED"}
    owner = projects.core_owner(Path(game))
    with bpy.data.libraries.load(str(owner.blend)) as (data, _):
        result["saved_actions"] = sorted(data.actions)
    animation_authoring.unregister()
    print("IDLE_RESULT=" + json.dumps(result))
''')


@unittest.skipIf(BLENDER is None, "Blender is not installed")
class BlenderIdleTests(unittest.TestCase):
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
        marker = next((line for line in completed.stdout.splitlines() if line.startswith("IDLE_RESULT=")), None)
        if completed.returncode != 0 or marker is None:
            raise AssertionError(f"Blender failed ({completed.returncode}):\n{completed.stdout[-4000:]}\n"
                                 f"{completed.stderr[-4000:]}")
        cls.result = json.loads(marker.split("=", 1)[1])

    def test_loop_is_a_derived_take_with_its_measurement(self) -> None:
        derived = self.result["derived"]
        self.assertEqual(derived["id"], "breathing_seamless")
        self.assertEqual(derived["provenance"]["kind"], "derived")
        self.assertEqual(derived["provenance"]["take"], "breathing")
        self.assertEqual(derived["provenance"]["operation"], "idle_loop")
        period = derived["frames"]["count"] - 1
        self.assertEqual(derived["range"], [0, period])
        self.assertEqual(derived["measurements"], {"idle_loop": {}})

    def test_loop_action_closes(self) -> None:
        self.assertTrue(self.result["closed"])

    def test_loop_can_be_approved_and_used(self) -> None:
        self.assertEqual(self.result["approval"], "approved")
        self.assertEqual(self.result["supported"], ["female", "male"])

    def test_source_and_loop_are_saved(self) -> None:
        self.assertEqual(self.result["saved_actions"], ["take.breathing", "take.breathing_seamless"])


if __name__ == "__main__":
    unittest.main()
