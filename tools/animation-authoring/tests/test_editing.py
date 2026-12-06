"""Manifest edits shared by the extension and any other front end."""
from __future__ import annotations

import unittest

from support import fresh

from animation_authoring.core import editing, manifest


def model() -> manifest.Manifest:
    return manifest.from_data(fresh())


class EditingTests(unittest.TestCase):
    def test_unique_take_ids_are_numbered(self) -> None:
        project = model()
        self.assertEqual(editing.unique_take_id(project, "new_take"), "new_take")
        self.assertEqual(editing.unique_take_id(project, "walk_forward"), "walk_forward_2")

    def test_variants_are_unique_per_category(self) -> None:
        project = model()
        with self.assertRaises(ValueError):
            editing.add_variant(project, "idle", "default", ["calm"], "stands")
        variant = editing.add_variant(project, "idle", "tired", ["tired"], "slouches")
        with self.assertRaises(ValueError):
            editing.update_variant(project, variant, "default", ["tired"], "slouches")
        editing.update_variant(project, variant, "weary", ["weary"], "sags")
        self.assertIs(project.variant("idle", "weary"), variant)
        with self.assertRaises(ValueError):
            editing.add_variant(project, "action", "wave", ["wave"], "waves")

    def test_both_and_per_body_entries_replace_each_other(self) -> None:
        variant = model().variant("idle", "default")
        editing.assign(variant, "loop", "both", "x")
        self.assertEqual(variant.roles["loop"], {"both": "x"})
        editing.assign(variant, "loop", "female", "y")
        self.assertEqual(variant.roles["loop"], {"female": "y"})
        editing.unassign(variant, "loop", "female")
        self.assertNotIn("loop", variant.roles)

    def test_removed_take_leaves_no_reference(self) -> None:
        project = model()
        take = project.take("walk_forward")
        editing.remove_take(project, take)
        self.assertIsNone(project.take("walk_forward"))
        self.assertNotIn("forward", project.variant("locomotion", "default").roles)

    def test_added_take_needs_a_new_valid_id(self) -> None:
        project = model()
        template = project.take("walk_forward")
        with self.assertRaises(ValueError):
            editing.add_take(project, template)
        with self.assertRaises(ValueError):
            editing.add_take(project, manifest.Take(**{**template.__dict__, "id": "Bad Id"}))

    def test_range_change_clears_measurements_and_approval(self) -> None:
        take = model().take("walk_forward")
        self.assertEqual(take.approval, "approved")
        editing.set_range(take, *take.range)
        self.assertEqual(take.approval, "approved")
        editing.set_range(take, 50, 10_000)
        self.assertEqual(take.range, [50, take.frames["count"]])
        self.assertEqual((take.approval, take.measurements), ("candidate", {}))

    def test_bodies_for_take(self) -> None:
        project = model()
        self.assertEqual(editing.bodies_for(project.take("walk_forward")), ("both",))
        self.assertEqual(editing.bodies_for(project.take("idle_default_male")), ("male",))


class ClearTakeTests(unittest.TestCase):
    def test_clear_spares_assigned_takes_unless_asked(self):
        project = manifest.from_data(fresh())
        spare = manifest.Take(id="spare", category="idle", role="loop", body="female",
                              provenance={"kind": "authored", "range": [0, 10]}, frames={"count": 10, "rate": 30})
        editing.add_take(project, spare)
        self.assertEqual([take.id for take in editing.clearable_takes(project, "idle")], ["spare"])
        everything = editing.clearable_takes(project, "idle", include_assigned=True)
        self.assertEqual(sorted(take.id for take in everything),
                         sorted(take.id for take in project.takes if take.category == "idle"))


class RoleTakeTests(unittest.TestCase):
    def test_role_lists_its_takes_with_the_entries_that_use_them(self):
        # The role boxes show each take of the role and which body-map entries of the variant use it.
        project = manifest.from_data(fresh())
        spare = manifest.Take(id="spare", category="idle", role="loop", body="female",
                              provenance={"kind": "authored", "range": [0, 10]}, frames={"count": 10, "rate": 30})
        editing.add_take(project, spare)
        idle = project.variant("idle", "default")
        self.assertEqual([(take.id, used) for take, used in editing.role_takes(project, idle, "loop")],
                         [("idle_default_female", ["female"]), ("idle_default_male", ["male"]), ("spare", [])])
        walk = project.variant("locomotion", "default")
        self.assertEqual([(take.id, used) for take, used in editing.role_takes(project, walk, "forward")],
                         [("walk_forward", ["both"])])

    def test_role_box_sections_keep_other_variants_takes_apart(self):
        # A new variant must not see the default variant's takes as its own: they are listed with their variant,
        # apart from the takes no variant uses.
        project = manifest.from_data(fresh())
        editing.add_take(project, manifest.Take(id="spare", category="idle", role="loop", body="both",
                                                provenance={"kind": "authored", "range": [0, 10]},
                                                frames={"count": 10, "rate": 30}))
        project.variants.append(manifest.Variant(category="idle", id="arms_up", tags=["lively"],
                                                 description="raises both arms", roles={}))
        fresh_variant = project.variant("idle", "arms_up")
        self.assertEqual(editing.role_slots(fresh_variant, "loop"), [("female", None), ("male", None)])
        self.assertEqual([take.id for take in editing.unused_role_takes(project, fresh_variant, "loop")], ["spare"])
        self.assertEqual([(take.id, users) for take, users in
                          editing.other_variants_role_takes(project, fresh_variant, "loop")],
                         [("idle_default_female", ["default"]), ("idle_default_male", ["default"])])
        idle = project.variant("idle", "default")
        self.assertEqual(editing.role_slots(idle, "loop"),
                         [("female", "idle_default_female"), ("male", "idle_default_male")])
        self.assertEqual(editing.other_variants_role_takes(project, idle, "loop"), [])
        walk = project.variant("locomotion", "default")
        self.assertEqual(editing.role_slots(walk, "forward"), [("both", "walk_forward")])


class TakeIdTests(unittest.TestCase):
    def test_default_ids_come_from_variant_role_and_body(self):
        project = model()
        # Idle has a single role, so the role adds nothing; locomotion names it.
        self.assertEqual(editing.default_take_id(project, "idle", "waiting", "loop", "both"), "waiting")
        self.assertEqual(editing.default_take_id(project, "idle", "waiting", "loop", "male"), "waiting_male")
        self.assertEqual(editing.default_take_id(project, "locomotion", "waiting", "forward", "male"),
                         "waiting_forward_male")
        editing.rename_take(project, project.takes[0], "waiting")
        self.assertEqual(editing.default_take_id(project, "idle", "waiting", "loop", "both"), "waiting_2")

    def test_default_ids_never_end_with_a_reserved_suffix(self):
        project = model()
        for category, role in (("idle", "loop"), *(("locomotion", r) for r in ("forward", "left_turn"))):
            for body in ("both", "female", "male"):
                take_id = editing.default_take_id(project, category, "default", role, body)
                self.assertFalse(manifest.reserved_take_id(take_id), take_id)

    def test_reserved_suffixes_are_refused(self):
        project = model()
        with self.assertRaises(ValueError):
            editing.rename_take(project, project.takes[0], "walk_loop")
        data = fresh()
        data["takes"][0]["id"] = "spin_cycle_2"
        issues = manifest.validate(manifest.parse(data)[0])
        self.assertTrue(any("reserves for looping" in issue.message for issue in issues), issues)

    def test_rename_keeps_role_entries_and_derived_takes(self):
        project = model()
        source = project.take("idle_default_male")
        derived = manifest.Take(id="loop_of_male", category="idle", role="loop", body="male",
                                provenance={"kind": "derived", "take": "idle_default_male", "range": [0, 10],
                                            "operation": "idle_loop"}, frames={"count": 10, "rate": 30})
        editing.add_take(project, derived)
        editing.rename_take(project, source, "default_loop_male")
        self.assertEqual(project.variant("idle", "default").roles["loop"]["male"], "default_loop_male")
        self.assertEqual(derived.provenance["take"], "default_loop_male")
        self.assertIsNone(project.take("idle_default_male"))
        self.assertEqual(manifest.validate(project), [])

    def test_rename_refuses_bad_or_taken_ids(self):
        project = model()
        take = project.take("idle_default_male")
        with self.assertRaises(ValueError):
            editing.rename_take(project, take, "Bad Id")
        with self.assertRaises(ValueError):
            editing.rename_take(project, take, "idle_default_female")

if __name__ == "__main__":
    unittest.main()
