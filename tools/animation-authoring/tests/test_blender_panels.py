"""Headless Blender check of the sidebar drawing: role boxes hold their takes, and sample buttons match the grid.

Skipped when Blender is not installed. A background Blender has no sidebar to draw, so the panels draw into a
recording layout that checks every operator property against the operator's RNA, the way a real layout would.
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

from support import TOOL_ROOT, fresh

REPOSITORY = TOOL_ROOT.parents[1]
GAME = REPOSITORY / "game"
AUTHORING = GAME / "assets" / "animations" / "authoring"
BLENDER = shutil.which(os.environ.get("BLENDER", "blender"))

SCRIPT = textwrap.dedent('''
    import json, sys
    from pathlib import Path
    sys.path.insert(0, sys.argv[sys.argv.index("--") + 1])
    import bpy
    import animation_authoring
    from animation_authoring.blender import panels, runs, state
    from animation_authoring.core import generation, manifest

    game, project = sys.argv[sys.argv.index("--") + 2:]
    ops = bpy.ops.animation_authoring
    animation_authoring.register()
    assert ops.open_project(owner="core") == {"FINISHED"}
    st = state.require()


    class Item:
        """One drawn element; operator buttons accept only their operator's properties."""

        def __init__(self, log, kind, text="", operator=None):
            self._log, self._operator = log, operator
            self._props = (set(getattr(bpy.ops.animation_authoring, operator.split(".")[1])
                               .get_rna_type().properties.keys()) if operator else None)
            self._entry = {"kind": kind, "text": text, "operator": operator, "children": [], "props": {}}
            log.append(self._entry)

        def __setattr__(self, name, value):
            if name.startswith("_"):
                object.__setattr__(self, name, value)
            elif self._props is not None:
                if name not in self._props:
                    raise AttributeError(f"{self._operator} has no property {name!r}")
                self._entry["props"][name] = value
            # alert, enabled and the like on containers

        def _child(self, kind, text="", operator=None):
            return Item(self._entry["children"], kind, text, operator)

        def box(self): return self._child("box")
        def row(self, **_): return self._child("row")
        def column(self, **_): return self._child("column")
        def grid_flow(self, **_): return self._child("grid")
        def label(self, text="", **_): self._child("label", text)
        def prop(self, *args, text="", **_): self._child("prop", text)
        def separator(self, **_): pass
        def template_list(self, *args, **_): self._child("list", args[0])

        def operator(self, idname, text="", depress=False, **_):
            item = self._child("operator", text, idname)
            item._entry["depress"] = depress
            return item


    def draw(panel, **attributes):
        log = []
        fake = type("Fake", (), dict(attributes, layout=Item(log, "root")))()
        panel.draw(fake, bpy.context)
        return log[0]


    def find(entry, predicate):
        found = [entry] if predicate(entry) else []
        for child in entry["children"]:
            found += find(child, predicate)
        return found


    data = json.loads(project)
    spare = dict(data["takes"][0], id="idle_spare", body="both", approval="candidate")
    data["takes"].append(spare)
    data["variants"].append({"category": "idle", "id": "arms_up", "tags": ["lively"],
                              "description": "raises both arms", "roles": {}})
    model = manifest.from_data(data)
    state.store(st, model)


    def role_box(variant_index, take=""):
        st.variant_index, st.take = variant_index, take
        panel = draw(panels._CategoryPanel, category="idle")
        boxes = [child for child in panel["children"] if child["kind"] == "box"]
        return panel, boxes


    def plays(box):
        return [[e["text"], e["props"]["take"], e["depress"]]
                for e in find(box, lambda e: e["operator"] == "animation_authoring.play_take")]


    def labels(box):
        return [e["text"] for e in find(box, lambda e: e["kind"] == "label")]


    idle, boxes = role_box(0, "idle_default_male")
    result = {
        "idle_boxes": len(boxes),
        "idle_plays": plays(boxes[0]),
        "idle_labels": labels(boxes[0]),
        "idle_unassign": [e["props"]["body"] for e in find(boxes[0], lambda e: e["operator"] ==
                                                           "animation_authoring.unassign_take")],
        "idle_box_operators": sorted({e["operator"] for e in find(boxes[0], lambda e: e["operator"])}),
        "idle_panel_operators": [button["operator"] for row in idle["children"] if row["kind"] == "row"
                                 for button in row["children"] if button["operator"]],
    }
    _, boxes = role_box(2)
    result["new_plays"] = plays(boxes[0])
    result["new_labels"] = labels(boxes[0])
    result["new_props"] = [e["text"] for e in find(boxes[0], lambda e: e["kind"] == "prop")]
    st.show_other_takes = True
    _, boxes = role_box(2)
    result["new_expanded_plays"] = plays(boxes[0])
    st.show_other_takes = False
    st.variant_index = 1  # locomotion
    st.take = "walk_forward"
    walk = draw(panels._CategoryPanel, category="locomotion")
    walk_boxes = [child for child in walk["children"] if child["kind"] == "box"]
    result["walk_steps"] = [sorted({e["operator"] for e in find(box, lambda e: e["operator"] in (
        "animation_authoring.measure_take", "animation_authoring.gait_loop", "animation_authoring.remove_take"))})
                            for box in walk_boxes]

    run = generation.new_run("core", "idle", "loop", "female", "A person stands.", [1.0], seed=3, samples=5)
    layout = generation.layout(Path(game), run)
    generation.save_run(layout.directory, run)
    layout.grid.write_bytes(b"video")
    runs.sync(st, bpy.context)
    st.run_index = 0
    runs_panel = draw(panels.ANIMAUTH_PT_runs)
    grid = find(runs_panel, lambda e: e["kind"] == "column")[-1]
    result["sample_rows"] = [[e["text"] for e in row["children"]] for row in grid["children"]]
    result["run_buttons"] = [e["operator"] for e in find(runs_panel, lambda e: e["operator"])][:2]
    row = Item([], "root")
    panels.ANIMAUTH_UL_runs.draw_item(None, bpy.context, row, st, st.runs[0], 0, None, "")
    result["run_item"] = [e["text"] for e in row._entry["children"][0]["children"]]

    from animation_authoring.blender import control_rig
    from animation_authoring.core import pose_constraints
    stored = pose_constraints.PoseSet()
    for frame in (20, 0):
        stored.add(pose_constraints.Pose(frame, [[0.0, 0.0, 0.0]] * pose_constraints.JOINTS, [0.0, 1.0, 0.0]))
    control_rig.store_pose_set(Path(game), "core", stored)
    pose_panel = draw(panels.ANIMAUTH_PT_pose)
    result["pose_buttons"] = [[e["operator"].split(".")[1], e["text"], e["props"]]
                              for e in find(pose_panel, lambda e: e["operator"])]
    animation_authoring.unregister()
    print("PANELS_RESULT=" + json.dumps(result))
''')


@unittest.skipIf(BLENDER is None, "Blender is not installed")
class BlenderPanelTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls) -> None:
        with tempfile.TemporaryDirectory(dir=GAME / "temp" if (GAME / "temp").is_dir() else None) as scratch:
            game = Path(scratch) / "game"
            (game / "assets" / "animations").mkdir(parents=True)
            (game / "assets" / "animations" / "authoring").symlink_to(AUTHORING)
            env = dict(os.environ, ANIMATION_AUTHORING_GAME_ROOT=str(game))
            completed = subprocess.run(
                [BLENDER, "--background", "--factory-startup", "--python-exit-code", "1", "--python-expr", SCRIPT,
                 "--", str(TOOL_ROOT), str(game), json.dumps(fresh())],
                capture_output=True, text=True, env=env, timeout=600, check=False)
        marker = next((line for line in completed.stdout.splitlines() if line.startswith("PANELS_RESULT=")), None)
        if completed.returncode != 0 or marker is None:
            raise AssertionError(f"Blender failed ({completed.returncode}):\n{completed.stdout[-4000:]}\n"
                                 f"{completed.stderr[-4000:]}")
        cls.result = json.loads(marker.split("=", 1)[1])

    def test_role_box_lists_the_variants_takes_per_body_then_unused_takes(self) -> None:
        self.assertEqual(self.result["idle_boxes"], 1)
        self.assertEqual(self.result["idle_plays"], [["Female: idle_default_female", "idle_default_female", False],
                                                     ["Male: idle_default_male", "idle_default_male", True],
                                                     ["Both: idle_spare", "idle_spare", False]])
        self.assertEqual(self.result["idle_unassign"], ["female", "male"])
        labels = self.result["idle_labels"]
        self.assertIn("Used by default:", labels)
        self.assertIn("Unused takes (no variant uses them):", labels)

    def test_new_variant_shows_empty_bodies_and_hides_other_variants_takes(self) -> None:
        labels = self.result["new_labels"]
        self.assertIn("Used by arms_up:", labels)
        self.assertIn("Female: none", labels)
        self.assertIn("Male: none", labels)
        self.assertIn("Select an unused take below and use it, or generate or import one", labels)
        self.assertEqual(self.result["new_plays"], [["Both: idle_spare", "idle_spare", False]])
        self.assertEqual(self.result["new_props"], ["Used by other variants: default (2)"])

    def test_other_variants_takes_are_listed_with_their_variant_when_expanded(self) -> None:
        self.assertEqual(self.result["new_expanded_plays"], [
            ["Both: idle_spare", "idle_spare", False],
            ["Female: idle_default_female (in default)", "idle_default_female", False],
            ["Male: idle_default_male (in default)", "idle_default_male", False]])

    def test_selected_take_opens_its_details_and_steps_in_its_role_box(self) -> None:
        operators = self.result["idle_box_operators"]
        for name in ("rename_take", "set_range", "set_approval", "remove_take", "prepare_loop", "generate"):
            self.assertIn(f"animation_authoring.{name}", operators)
        self.assertEqual(self.result["idle_panel_operators"], ["animation_authoring.import_take",
                                                               "animation_authoring.clear_takes"])

    def test_only_the_selected_takes_role_shows_its_steps(self) -> None:
        steps = self.result["walk_steps"]
        self.assertEqual(steps[0], ["animation_authoring.gait_loop", "animation_authoring.measure_take",
                                    "animation_authoring.remove_take"])
        self.assertTrue(all(not box for box in steps[1:]))

    def test_sample_buttons_fill_column_first_like_the_grid(self) -> None:
        self.assertEqual(self.result["sample_rows"], [["00", "02", "04"], ["01", "03", ""]])

    def test_runs_panel_lists_runs_with_remove_and_clear(self) -> None:
        self.assertEqual(self.result["run_buttons"], ["animation_authoring.remove_run",
                                                      "animation_authoring.clear_runs"])
        self.assertEqual(self.result["run_item"], ["loop · female", "A person stands."])

    def test_pose_panel_lists_captured_poses_with_jump_and_remove(self) -> None:
        buttons = self.result["pose_buttons"]
        self.assertEqual(buttons[0][0], "show_control_rig")
        self.assertEqual([b[1:] for b in buttons if b[0] in ("jump_to_pose", "remove_pose")],
                         [["Frame 0", {"frame": 0}], ["", {"frame": 0}], ["Frame 20", {"frame": 20}],
                          ["", {"frame": 20}]])
        self.assertIn(["set_same_start_end", "Same Pose at Start and End", {"use": True}], buttons)


if __name__ == "__main__":
    unittest.main()
