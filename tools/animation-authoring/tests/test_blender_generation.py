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
        path = layout.output / f"{layout.output.name}_{sample:02d}.bvh"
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

    # A second run nothing was picked from, with its samples loaded.
    spare = generation.new_run("core", "idle", "loop", "male", "A person sways.", [0.4], seed=8, samples=2,
                               model=generation.MODEL)
    spare_layout = generation.layout(Path(game), spare)
    generation.save_run(spare_layout.directory, spare)
    for sample in range(2):
        path = spare_layout.output / f"{spare_layout.output.name}_{sample:02d}.bvh"
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(Path(bvh).read_text())
    runs.load_samples(spare_layout.directory)
    runs.sync(st, bpy.context)
    listed = [item.run_id for item in st.runs]
    st.run_index = listed.index(run.id)
    result["runs"] = {"listed": sorted(listed), "selected": st.run == str(layout.directory)}
    def sample_actions():
        return sorted(action.name for action in bpy.data.actions if action.name.startswith("sample."))
    result["runs"]["samples_before"] = sample_actions()
    try:
        runs.remove(bpy.context, "core", Path(game))
        result["runs"]["outside_refused"] = False
    except RuntimeError:
        result["runs"]["outside_refused"] = True
    assert ops.clear_runs(keep_picked=True) == {"FINISHED"}
    result["runs"]["after_clear"] = {"listed": [item.run_id for item in st.runs],
                                     "spare_on_disk": spare_layout.directory.exists(),
                                     "picked_on_disk": layout.directory.exists(),
                                     "samples": sample_actions(), "selected": st.run == str(layout.directory)}
    assert ops.remove_run() == {"FINISHED"}
    result["runs"]["after_remove"] = {"listed": [item.run_id for item in st.runs],
                                      "on_disk": layout.directory.exists(), "samples": sample_actions(),
                                      "run": st.run, "index": st.run_index,
                                      "takes": [take.id for take in state.parsed(st)[0].takes],
                                      "actions": sorted(workspace.take_actions())}
    result["run_ids"] = {"picked": run.id, "spare": spare.id}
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

    def test_runs_are_listed_and_selecting_one_selects_its_directory(self) -> None:
        ids = self.result["run_ids"]
        self.assertEqual(self.result["runs"]["listed"], sorted(ids.values()))
        self.assertTrue(self.result["runs"]["selected"])
        self.assertEqual(len(self.result["runs"]["samples_before"]), 4)
        self.assertTrue(self.result["runs"]["outside_refused"])

    def test_clearing_runs_keeps_picked_runs_by_default(self) -> None:
        cleared = self.result["runs"]["after_clear"]
        self.assertEqual(cleared["listed"], [self.result["run_ids"]["picked"]])
        self.assertFalse(cleared["spare_on_disk"])
        self.assertTrue(cleared["picked_on_disk"])
        self.assertEqual(cleared["samples"], self.result["samples"])
        self.assertTrue(cleared["selected"])

    def test_removing_a_run_deletes_it_but_not_its_picked_take(self) -> None:
        removed = self.result["runs"]["after_remove"]
        self.assertEqual(removed["listed"], [])
        self.assertFalse(removed["on_disk"])
        self.assertEqual(removed["samples"], [])
        self.assertEqual((removed["run"], removed["index"]), ("", -1))
        self.assertEqual(removed["takes"], ["loop_female"])
        self.assertEqual(removed["actions"], ["take.loop_female"])

    def test_only_the_picked_take_is_saved(self) -> None:
        self.assertEqual(self.result["actions"], ["take.loop_female"])
        self.assertEqual(self.result["saved_actions"], ["take.loop_female"])


if __name__ == "__main__":
    unittest.main()
