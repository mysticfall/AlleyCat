from __future__ import annotations

import json
import copy
import unittest

from support import fresh

from animation_authoring.core import manifest
from animation_authoring.core.manifest import ManifestError


def problems(data) -> list[str]:
    try:
        manifest.from_data(data)
    except ManifestError as error:
        return [str(issue) for issue in error.issues]
    return []


class RoundTripTests(unittest.TestCase):
    def test_valid_project_round_trips_byte_for_byte(self):
        text = manifest.dumps(manifest.from_data(fresh()))
        self.assertEqual(manifest.dumps(manifest.loads(text)), text)
        self.assertTrue(text.endswith("\n"))

    def test_key_order_is_canonical(self):
        data = fresh()
        shuffled = {key: data[key] for key in ("takes", "variants", "schema")}
        shuffled["takes"][0] = dict(reversed(list(shuffled["takes"][0].items())))
        text = manifest.dumps(manifest.from_data(shuffled))
        self.assertEqual(list(json.loads(text)), ["schema", "variants", "takes"])
        self.assertEqual(list(json.loads(text)["takes"][0])[:3], ["id", "category", "role"])

    def test_action_names(self):
        self.assertEqual(manifest.action_name("walk_forward"), "take.walk_forward")
        self.assertEqual(manifest.take_id_of("take.walk_forward"), "walk_forward")
        self.assertIsNone(manifest.take_id_of("Kimodo_SourceAction"))


class RejectionTests(unittest.TestCase):
    def test_repeated_field(self):
        with self.assertRaises(ManifestError) as caught:
            manifest.loads('{"schema": "animation_project_v1", "schema": "x", "variants": [], "takes": []}',
                           owner="the core game")
        self.assertIn("repeated field", str(caught.exception))
        self.assertIn("the core game", str(caught.exception))

    def test_unknown_and_missing_fields(self):
        data = fresh()
        data["variants"][0]["colour"] = "red"
        del data["takes"][0]["frames"]
        found = problems(data)
        self.assertTrue(any("variants[0].colour: unknown field" in p for p in found), found)
        self.assertTrue(any("takes[0].frames: missing field" in p for p in found), found)

    def test_wrong_schema(self):
        data = fresh()
        data["schema"] = "anim003_variant_v1"
        self.assertTrue(any(p.startswith("schema") for p in problems(data)))

    def test_body_type_in_variant_id(self):
        data = fresh()
        data["variants"][0]["id"] = "default_female"
        self.assertTrue(any("body type" in p for p in problems(data)))

    def test_duplicate_variant_and_take(self):
        data = fresh()
        data["variants"].append(dict(data["variants"][0]))
        data["takes"].append(dict(data["takes"][0]))
        found = problems(data)
        self.assertTrue(any("repeats idle variant" in p for p in found), found)
        self.assertTrue(any("repeats take" in p for p in found), found)

    def test_both_excludes_other_bodies(self):
        data = fresh()
        data["variants"][1]["roles"]["forward"]["female"] = "walk_forward"
        self.assertTrue(any('"both" excludes' in p for p in problems(data)))

    def test_reference_must_match_role_and_body(self):
        data = fresh()
        data["variants"][1]["roles"]["forward"] = {"both": "walk_backward"}
        data["variants"][0]["roles"]["loop"]["male"] = "idle_default_female"
        found = problems(data)
        self.assertGreaterEqual(len([p for p in found if "take for" in p]), 2, found)

    def test_unknown_category_and_role(self):
        data = fresh()
        data["variants"][1]["roles"]["cartwheel"] = {"both": "walk_forward"}
        data["takes"][0]["category"] = "dance"
        found = problems(data)
        self.assertTrue(any("is not a locomotion role" in p for p in found), found)
        self.assertTrue(any('unknown category "dance"' in p for p in found), found)

    def test_range_bounds(self):
        data = fresh()
        data["takes"][0]["range"] = [200, 300]
        data["takes"][1]["range"] = None
        found = problems(data)
        self.assertTrue(any("ends after" in p for p in found), found)
        self.assertTrue(any("approved take needs a range" in p for p in found), found)

    def test_candidate_without_range_or_measurement_is_valid(self):
        data = fresh()
        take = data["takes"][0]
        take.update(approval="candidate", range=None, measurements={})
        self.assertEqual(problems(data), [])

    def test_approved_take_needs_measurement(self):
        data = fresh()
        data["takes"][2]["measurements"] = {}
        self.assertTrue(any("needs its measurement record" in p for p in problems(data)))

    def test_gait_period_must_match_range(self):
        data = fresh()
        data["takes"][2]["measurements"]["gait_cycle"]["period"] = 59
        self.assertTrue(any("period" in p for p in problems(data)))

    def test_turn_sign_and_landmarks(self):
        data = fresh()
        turn = next(t for t in data["takes"] if t["role"] == "left_turn")
        record = turn["measurements"]["turn_reference"]
        record["signed_span_radians"] = -1.0
        record["feet"][0]["lift"] = {"frame": 500, "phase": 0.0, "progress_radians": 0.0}
        found = problems(data)
        self.assertTrue(any("wrong sign" in p for p in found), found)
        self.assertTrue(any("outside the take's range" in p for p in found), found)

    def test_provenance_kinds(self):
        data = fresh()
        data["takes"][0]["provenance"] = {"kind": "derived", "take": "walk_forward", "range": [0, 10],
                                          "operation": "idle_loop"}
        data["takes"][1]["provenance"] = {"kind": "imported", "file": "", "action": "x"}
        data["takes"][2]["provenance"] = {"kind": "authored", "range": [0, 10]}
        data["takes"][3]["provenance"] = {"kind": "guessed"}
        found = problems(data)
        self.assertEqual(len(found), 2, found)
        self.assertTrue(any("takes[1].provenance.file" in p for p in found), found)
        self.assertTrue(any("takes[3].provenance.kind" in p for p in found), found)


class UsabilityTests(unittest.TestCase):
    def test_supported_bodies(self):
        project = manifest.from_data(fresh())
        idle, locomotion = project.variants
        self.assertEqual(manifest.supported_bodies(project, idle), ("female", "male"))
        self.assertEqual(manifest.supported_bodies(project, locomotion), ("female", "male"))

    def test_unapproved_take_removes_body(self):
        data = fresh()
        data["takes"][1]["approval"] = "rejected"
        project = manifest.from_data(data)
        self.assertEqual(manifest.supported_bodies(project, project.variants[0]), ("female",))

    def test_missing_role_removes_all_bodies(self):
        data = fresh()
        del data["variants"][1]["roles"]["right_turn"]
        project = manifest.from_data(data)
        self.assertEqual(manifest.supported_bodies(project, project.variants[1]), ())


class GodotNameTests(unittest.TestCase):
    def test_godot_strips_loop_suffixes(self):
        self.assertEqual(manifest.godot_animation_name("default_male_loop"), "take_default_male")
        self.assertEqual(manifest.godot_animation_name("walk_loop_2"), "take_walk_2")
        self.assertEqual(manifest.godot_animation_name("spin_cycle"), "take_spin")
        self.assertEqual(manifest.godot_animation_name("default_forward_male"), "take_default_forward_male")

    def test_takes_that_godot_would_merge_are_rejected(self):
        data = fresh()
        clone = copy.deepcopy(data["takes"][0])
        clone["id"] = data["takes"][0]["id"] + "_loop"
        data["takes"].append(clone)
        issues = manifest.validate(manifest.parse(data)[0])
        self.assertTrue(any("same name" in issue.message for issue in issues), issues)

if __name__ == "__main__":
    unittest.main()
