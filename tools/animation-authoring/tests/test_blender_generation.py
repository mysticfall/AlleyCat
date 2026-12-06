"""Headless Blender check of picking a generation sample: load a run's BVH samples, pick one as a take, save.

Skipped when Blender is not installed. The run is written directly, with two tiny BVH samples standing in for
Kimodo's output (TR34), so the test needs neither Kimodo nor a GPU.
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

BVH = textwrap.dedent('''\
    HIERARCHY
    ROOT Hips
    {
        OFFSET 0.0 100.0 0.0
        CHANNELS 6 Xposition Yposition Zposition Zrotation Xrotation Yrotation
        JOINT Spine1
        {
            OFFSET 0.0 10.0 0.0
            CHANNELS 3 Zrotation Xrotation Yrotation
            End Site
            {
                OFFSET 0.0 10.0 0.0
            }
        }
    }
    MOTION
    Frames: 12
    Frame Time: 0.0333333
''') + "".join(f"0.0 100.0 {frame:.1f} 0.0 {frame:.1f} 0.0 0.0 {frame * 2:.1f} 0.0\n" for frame in range(12))

SCRIPT = textwrap.dedent('''
    import json, sys
    from pathlib import Path
    sys.path.insert(0, sys.argv[sys.argv.index("--") + 1])
    import bpy
    import animation_authoring
    from animation_authoring.blender import runs, state, workspace
    from animation_authoring.core import generation, projects

    game, bvh = sys.argv[sys.argv.index("--") + 2:]
    ops = bpy.ops.animation_authoring
    result = {}
    animation_authoring.register()
    assert ops.open_project(owner="core") == {"FINISHED"}
    assert ops.add_variant(category="idle", variant_id="default", tags="calm",
                           description="stands calmly") == {"FINISHED"}

    run = generation.new_run("core", "idle", "loop", "female", "A person stands still.", [0.4], seed=7, samples=2,
                             model=generation.MODEL)
    layout = generation.layout(Path(game), run)
    generation.save_run(layout.directory, run)
    for sample in range(2):
        path = layout.output / layout.output.name / f"{layout.output.name}_{sample:02d}.bvh"
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(Path(bvh).read_text())

    actions = runs.load_samples(layout.directory)
    result["samples"] = [action.name for action in actions]
    result["reload"] = [action.name for action in runs.load_samples(layout.directory)]
    runs.preview_sample(layout.directory, 1)

    st = state.require()
    model = state.editable(st)
    take = runs.pick(model, st.owner, layout.directory, 1, "female")
    state.store(st, model)
    result["take"] = {"id": take.id, "body": take.body, "frames": take.frames, "provenance": take.provenance}
    result["actions"] = sorted(workspace.take_actions())
    assert ops.save_project() == {"FINISHED"}
    owner = projects.core_owner(Path(game))
    with bpy.data.libraries.load(str(owner.blend)) as (data, _):
        result["saved_actions"] = sorted(data.actions)
    animation_authoring.unregister()
    print("GENERATION_RESULT=" + json.dumps(result))
''')


@unittest.skipIf(BLENDER is None, "Blender is not installed")
class BlenderGenerationTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls) -> None:
        with tempfile.TemporaryDirectory(dir=GAME / "temp" if (GAME / "temp").is_dir() else None) as scratch:
            game = Path(scratch) / "game"
            (game / "assets" / "animations").mkdir(parents=True)
            (game / "assets" / "animations" / "authoring").symlink_to(AUTHORING)
            bvh = Path(scratch) / "sample.bvh"
            bvh.write_text(BVH)
            env = dict(os.environ, ANIMATION_AUTHORING_GAME_ROOT=str(game))
            completed = subprocess.run(
                [BLENDER, "--background", "--factory-startup", "--python-exit-code", "1", "--python-expr", SCRIPT,
                 "--", str(TOOL_ROOT), str(game), str(bvh)],
                capture_output=True, text=True, env=env, timeout=600, check=False)
        marker = next((line for line in completed.stdout.splitlines() if line.startswith("GENERATION_RESULT=")), None)
        if completed.returncode != 0 or marker is None:
            raise AssertionError(f"Blender failed ({completed.returncode}):\n{completed.stdout[-4000:]}\n"
                                 f"{completed.stderr[-4000:]}")
        cls.result = json.loads(marker.split("=", 1)[1])

    def test_samples_load_once_as_workspace_actions(self) -> None:
        self.assertEqual(len(self.result["samples"]), 2)
        self.assertTrue(all(name.startswith("sample.") for name in self.result["samples"]))
        self.assertEqual(self.result["reload"], self.result["samples"])

    def test_picked_sample_becomes_a_generated_candidate(self) -> None:
        take = self.result["take"]
        self.assertEqual(take["id"], "loop_female")
        self.assertEqual(take["body"], "female")
        self.assertEqual(take["frames"], {"count": 12, "rate": 30})
        provenance = take["provenance"]
        self.assertEqual(provenance["kind"], "generated")
        self.assertEqual(provenance["seed"], 7)
        self.assertEqual(provenance["sample"], 1)
        self.assertEqual(provenance["durations"], [0.4])

    def test_only_the_picked_take_is_saved(self) -> None:
        self.assertEqual(self.result["actions"], ["take.loop_female"])
        self.assertEqual(self.result["saved_actions"], ["take.loop_female"])


if __name__ == "__main__":
    unittest.main()
