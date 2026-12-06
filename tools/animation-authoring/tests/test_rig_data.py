import json
import tempfile
import unittest
from pathlib import Path

from support import TOOL_ROOT

from animation_authoring.core import rig_data

GAME = TOOL_ROOT.parents[1] / "game"


def _poses():
    return {
        "names": ["Hips", "Spine1"],
        "parents": [-1, 0],
        "rest": [[0, 1, 0, 0, 0, 0, 1], [0, 0.1, 0, 0, 0, 0, 1]],
        "blenderRest": [[[1, 0, 0, 0], [0, 1, 0, 0], [0, 0, 1, 0], [0, 0, 0, 1]]] * 2,
        "sources": {"setup.blend": "0" * 64},
    }


class RigDataTests(unittest.TestCase):
    def test_committed_rig_data_is_valid(self):
        for kind in rig_data.KINDS:
            path = rig_data.destination(GAME, kind)
            rig_data.validate(json.loads(path.read_text()), kind)

    def test_rejections(self):
        cases = {
            "parent": lambda d: d.update(parents=[-1, 1]),
            "quaternion": lambda d: d["rest"][1].__setitem__(slice(3, 7), [0, 0, 0, 0]),
            "hash": lambda d: d.update(sources={"setup.blend": "abc"}),
            "legacy": lambda d: d.update(clips=[]),
            "root": lambda d: d.update(names=["Spine1", "Hips"]),
        }
        for label, mutate in cases.items():
            with self.subTest(label):
                data = _poses()
                mutate(data)
                with self.assertRaises(ValueError):
                    rig_data.validate(data, rig_data.POSES)

    def test_failed_publication_keeps_previous_bytes(self):
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory) / "poses.json"
            rig_data.publish(path, _poses(), rig_data.POSES)
            before = path.read_bytes()
            broken = _poses()
            broken["parents"] = [0, 0]
            with self.assertRaises(ValueError):
                rig_data.publish(path, broken, rig_data.POSES)
            self.assertEqual(before, path.read_bytes())
            self.assertEqual([path], list(Path(directory).iterdir()))


if __name__ == "__main__":
    unittest.main()
