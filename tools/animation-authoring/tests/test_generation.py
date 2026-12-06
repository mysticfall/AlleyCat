"""Generation runs end to end with stub Kimodo, Blender and ffmpeg executables (no GPU, no Blender)."""
from __future__ import annotations

import json
import os
import stat
import sys
import tempfile
import unittest
from pathlib import Path

import support  # noqa: F401  (puts the tool root on sys.path)

from animation_authoring.core import generation

STUB_KIMODO = """#!{python}
import json, os, sys
from pathlib import Path
arguments = sys.argv[1:]
value = lambda name: arguments[arguments.index(name) + 1]
if os.environ.get("STUB_FAIL"):
    print("stub failure"); sys.exit(3)
output = Path(value("--output"))
count = int(value("--num_samples"))
folder = output  # real kimodo_gen writes <stem>/<name>_NN.bvh
folder.mkdir(parents=True, exist_ok=True)
for index in range(count):
    (folder / f"{{output.name}}_{{index:02d}}.bvh").write_text("HIERARCHY\\n")
Path("kimodo-arguments.json").write_text(json.dumps({{"arguments": arguments,
    "offline": os.environ.get("HF_HUB_OFFLINE"), "tmpdir": os.environ.get("TMPDIR")}}))
"""

STUB_WRITER = """#!{python}
import sys
from pathlib import Path
Path(sys.argv[-1]).write_bytes(b"video")
"""


def _executable(directory: Path, name: str, text: str) -> str:
    path = directory / name
    path.write_text(text.format(python=sys.executable), encoding="utf-8")
    path.chmod(path.stat().st_mode | stat.S_IXUSR)
    return str(path)


class GenerationTests(unittest.TestCase):
    def setUp(self) -> None:
        self._temporary = tempfile.TemporaryDirectory()
        self.root = Path(self._temporary.name)
        self.kimodo = _executable(self.root, "kimodo_gen", STUB_KIMODO)
        self.writer = _executable(self.root, "writer", STUB_WRITER)

    def tearDown(self) -> None:
        self._temporary.cleanup()

    def _job(self, samples: int = 4, constraints=None) -> generation.RunJob:
        run = generation.new_run("core", "locomotion", "forward", "female", "A person walks forward.", [8],
                                 seed=11, samples=samples, constraints=constraints)
        layout = generation.layout(self.root / "game", run)
        return generation.RunJob(run, layout, self.kimodo, self.writer,
                                 lambda sample, bvh, video: [self.writer, str(bvh), str(video)], jobs=2)

    def test_run_produces_previews_grid_and_record(self) -> None:
        constraints = [{"type": "root2d", "frame_indices": [0]}]
        job = self._job(constraints=constraints)
        job.start()
        self.assertEqual(job.wait(interval=0.05, timeout=60), "done", job.message)
        layout = job.layout
        self.assertTrue(layout.grid.is_file())
        self.assertTrue(all(layout.preview(sample).is_file() for sample in range(4)))
        self.assertEqual(generation.load_run(layout.directory), job.run)
        recorded = json.loads((layout.directory / "kimodo-arguments.json").read_text())
        self.assertEqual(recorded["offline"], "1")
        self.assertEqual(recorded["tmpdir"], str(layout.directory / "scratch"))
        self.assertIn("--constraints", recorded["arguments"])
        self.assertEqual(json.loads(layout.constraints.read_text()), constraints)
        self.assertEqual(generation.list_runs(self.root / "game", "core"), [layout.directory])

    def test_failed_generation_reports_its_log(self) -> None:
        os.environ["STUB_FAIL"] = "1"
        try:
            job = self._job()
            job.start()
            self.assertEqual(job.wait(interval=0.05, timeout=60), "failed")
        finally:
            del os.environ["STUB_FAIL"]
        self.assertIn("kimodo.log", job.message)

    def test_provenance_records_the_sample(self) -> None:
        run = self._job(constraints=[{"type": "root2d"}]).run
        record = run.provenance(3)
        self.assertEqual((record["kind"], record["seed"], record["sample"]), ("generated", 11, 3))
        self.assertEqual(record["constraints"], [{"type": "root2d"}])
        with self.assertRaises(ValueError):
            run.provenance(4)

    def test_commands_and_layout(self) -> None:
        run = generation.new_run("core", "idle", "loop", "male", " A person stands. ", [5, 3], seed=1, samples=1)
        command = generation.kimodo_command("kimodo_gen", run, Path("out/sample"), None)
        self.assertEqual(command[1], "A person stands.")
        self.assertEqual(command[command.index("--duration") + 1], "5 3")
        self.assertNotIn("--constraints", command)
        self.assertEqual([generation.grid_layout(n) for n in (1, 2, 4, 9, 12)],
                         [(1, 1), (2, 1), (2, 2), (3, 3), (3, 4)])
        with self.assertRaises(ValueError):
            generation.new_run("core", "idle", "loop", "male", " ", [5])
        with self.assertRaises(RuntimeError):
            generation.find_samples(self.root / "missing" / "sample", 3)

    def test_grid_fills_column_first(self) -> None:
        # Nine samples in a 3x3 grid: 00, 01, 02 run down the first column, so 03 tops the second.
        self.assertEqual([generation.grid_position(index, 9) for index in range(9)],
                         [(0, 0), (0, 1), (0, 2), (1, 0), (1, 1), (1, 2), (2, 0), (2, 1), (2, 2)])
        # Five samples in 3 columns of 2 rows leave the last column's bottom cell empty.
        self.assertEqual([generation.grid_position(index, 5) for index in range(5)],
                         [(0, 0), (0, 1), (1, 0), (1, 1), (2, 0)])
        width, height = generation.TILE
        command = generation.grid_command("ffmpeg", [Path(f"{index:02d}.mp4") for index in range(9)], Path("g.mp4"))
        graph = command[command.index("-filter_complex") + 1]
        layout = graph.split("layout=")[1].split(":")[0].split("|")
        self.assertEqual(layout[:4], ["0_0", f"0_{height}", f"0_{2 * height}", f"{width}_0"])
        self.assertEqual(layout[8], f"{2 * width}_{2 * height}")

    def test_picked_runs_are_recognised_by_their_provenance(self) -> None:
        run = generation.new_run("core", "idle", "loop", "male", "A person stands.", [5], seed=4, samples=3)
        other = generation.new_run("core", "idle", "loop", "male", "A person stands.", [5], seed=5, samples=3)
        picked = [run.provenance(2), {"kind": "imported", "file": "x.blend", "action": "a"}]
        self.assertTrue(generation.picked(run, picked))
        self.assertFalse(generation.picked(other, picked))
        self.assertFalse(generation.picked(run, []))


if __name__ == "__main__":
    unittest.main()
