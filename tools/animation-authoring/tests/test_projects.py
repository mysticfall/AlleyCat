from __future__ import annotations

import tempfile
import unittest
from pathlib import Path

from support import fresh

from animation_authoring.core import manifest, projects
from animation_authoring.core.manifest import ManifestError


class DiscoveryTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.root = Path(self.temp.name)

    def tearDown(self):
        self.temp.cleanup()

    def test_core_only(self):
        owners = projects.discover(self.root)
        self.assertEqual([(o.kind, o.name) for o in owners], [("core", "core")])
        self.assertEqual(owners[0].manifest, self.root / "assets/animations/animations.json")
        self.assertEqual(owners[0].state, "missing")

    def test_packs_are_found_by_location(self):
        for pack in ("my_pack", "another_pack", ".hidden"):
            (self.root / "content" / pack).mkdir(parents=True)
        (self.root / "content" / "README.md").write_text("not a pack")
        owners = projects.discover(self.root)
        self.assertEqual([o.name for o in owners], ["core", "another_pack", "my_pack"])
        self.assertEqual(owners[2].blend, self.root / "content/my_pack/animations/animations.blend")
        self.assertEqual(owners[2].label, 'content pack "my_pack"')

    def test_owner_of(self):
        (self.root / "content/my_pack").mkdir(parents=True)
        owner = projects.owner_of(self.root / "content/my_pack/animations/animations.json", self.root)
        self.assertEqual(owner.name, "my_pack")
        self.assertIsNone(projects.owner_of(self.root / "elsewhere/animations.json", self.root))

    def test_incomplete_pair(self):
        owner = projects.core_owner(self.root)
        owner.directory.mkdir(parents=True)
        owner.blend.write_bytes(b"BLENDER")
        self.assertEqual(owner.state, "incomplete")
        with self.assertRaises(ManifestError):
            projects.load(owner)


class PairedSaveTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.owner = projects.pack_owner(self.temp.name, "my_pack")
        self.project = manifest.from_data(fresh())

    def tearDown(self):
        self.temp.cleanup()

    def actions(self, project=None):
        return {take.action: take.frames["count"] for take in (project or self.project).takes}

    def test_save_writes_both_and_leaves_no_staging(self):
        projects.save(self.owner, self.project, lambda path: path.write_bytes(b"new"),
                      lambda path: self.actions())
        self.assertEqual(self.owner.blend.read_bytes(), b"new")
        self.assertEqual(manifest.load(self.owner.manifest).takes[0].id, "idle_default_female")
        self.assertEqual(sorted(p.name for p in self.owner.directory.iterdir()),
                         ["animations.blend", "animations.json"])
        self.assertEqual(projects.validate_all([self.owner]), {'content pack "my_pack"': []})

    def test_failed_blend_write_keeps_previous_pair(self):
        projects.save(self.owner, self.project, lambda path: path.write_bytes(b"old"))
        previous = self.owner.manifest.read_text()

        def broken(path):
            path.write_bytes(b"partial")
            raise OSError("disk full")

        changed = manifest.from_data(fresh())
        changed.variants[0].description = "changed"
        with self.assertRaises(OSError):
            projects.save(self.owner, changed, broken)
        self.assertEqual(self.owner.blend.read_bytes(), b"old")
        self.assertEqual(self.owner.manifest.read_text(), previous)
        self.assertEqual(len(list(self.owner.directory.iterdir())), 2)

    def test_staged_blend_missing_actions_is_refused(self):
        projects.save(self.owner, self.project, lambda path: path.write_bytes(b"old"))
        actions = self.actions()
        del actions["take.walk_forward"]
        with self.assertRaises(ManifestError) as caught:
            projects.save(self.owner, self.project, lambda path: path.write_bytes(b"new"), lambda path: actions)
        self.assertIn("take.walk_forward is missing", str(caught.exception))
        self.assertEqual(self.owner.blend.read_bytes(), b"old")

    def test_invalid_manifest_writes_nothing(self):
        self.project.variants[0].tags = []
        with self.assertRaises(ManifestError):
            projects.save(self.owner, self.project, lambda path: path.write_bytes(b"new"))
        self.assertFalse(self.owner.directory.exists() and any(self.owner.directory.iterdir()))


class ActionConsistencyTests(unittest.TestCase):
    def test_reports_interrupted_save_symptoms(self):
        project = manifest.from_data(fresh())
        actions = {take.action: 240 for take in project.takes}
        del actions["take.walk_backward"]
        actions["take.orphan"] = 100
        actions["take.walk_forward"] = 200
        actions["Scratch"] = 10
        found = [str(issue) for issue in projects.check_actions(project, actions)]
        self.assertEqual(len(found), 4, found)
        self.assertTrue(any("take.orphan belongs to no take" in p for p in found))
        self.assertTrue(any("take.walk_backward is missing" in p for p in found))
        self.assertTrue(any("has 200 frames" in p for p in found))
        self.assertTrue(any("Scratch is not a take Action" in p for p in found))


if __name__ == "__main__":
    unittest.main()
