"""Kimodo generation runs: recorded inputs, the run directory, subprocess stages and the sample grid.

One run generates several samples of one role for one body type with ``kimodo_gen``, renders a preview video of
each sample on that body, and tiles the videos into one grid. Everything a run produces lives in the ignored
workspace under ``game/temp/animation-authoring/``; picking a sample copies its motion into the project as a take
whose ``generated`` provenance comes from the run record.

A :class:`RunJob` drives the stages as subprocesses without threads, so the Blender extension can poll it from a
timer and cancel it at any time. Executables are arguments, so tests can substitute stubs.
"""
from __future__ import annotations

import json
import math
import os
import re
import secrets
import shutil
import subprocess
import time
from dataclasses import asdict, dataclass, field
from pathlib import Path
from typing import Any, Callable, Iterable

MODEL = "Kimodo-SOMA-RP-v1"
DIFFUSION_STEPS = 100
SAMPLES = 9
WORKSPACE_DIRECTORY = Path("temp/animation-authoring")
RUN_SCHEMA = "animation_authoring_run_v1"
RUN_FILE = "run.json"
TILE = (320, 360)
GRID_COLUMNS = 3
OFFLINE_VARIABLES = {"HF_HUB_OFFLINE": "1", "TRANSFORMERS_OFFLINE": "1"}


@dataclass
class Run:
    """The recorded inputs of one generation run."""

    id: str
    owner: str
    category: str
    role: str
    body: str
    prompt: str
    durations: list[float]
    seed: int
    samples: int = SAMPLES
    model: str = MODEL
    diffusion_steps: int = DIFFUSION_STEPS
    constraints: list[dict[str, Any]] | None = None
    created: str = ""

    def provenance(self, sample: int) -> dict[str, Any]:
        """The ``generated`` provenance of a take picked from this run."""
        if not 0 <= sample < self.samples:
            raise ValueError(f"Run {self.id} has no sample {sample}")
        record: dict[str, Any] = {
            "kind": "generated",
            "prompt": self.prompt,
            "seed": self.seed,
            "durations": list(self.durations),
            "model": self.model,
            "diffusion_steps": self.diffusion_steps,
            "sample": sample,
        }
        if self.constraints is not None:
            record["constraints"] = self.constraints
        return record


def new_run(owner: str, category: str, role: str, body: str, prompt: str, durations: list[float],
            seed: int | None = None, samples: int = SAMPLES, model: str = MODEL,
            diffusion_steps: int = DIFFUSION_STEPS, constraints: list[dict[str, Any]] | None = None) -> Run:
    if not prompt.strip():
        raise ValueError("A run needs a prompt")
    if not durations or any(duration <= 0 for duration in durations):
        raise ValueError("A run needs positive durations")
    if samples < 1:
        raise ValueError("A run needs at least one sample")
    stamp = time.strftime("%Y%m%d-%H%M%S")
    return Run(
        id=f"{stamp}-{role}-{body}",
        owner=owner,
        category=category,
        role=role,
        body=body,
        prompt=prompt.strip(),
        durations=[float(duration) for duration in durations],
        seed=secrets.randbelow(2**31) if seed is None else int(seed),
        samples=samples,
        model=model,
        diffusion_steps=diffusion_steps,
        constraints=constraints,
        created=time.strftime("%Y-%m-%dT%H:%M:%S"),
    )


# --- Workspace layout ------------------------------------------------------------------------------------------------


def workspace_root(game_root: Path, owner: str) -> Path:
    """The ignored per-owner workspace directory; owner keys become safe directory names."""
    return Path(game_root) / WORKSPACE_DIRECTORY / re.sub(r"[^A-Za-z0-9_.-]", "_", owner)


def runs_root(game_root: Path, owner: str) -> Path:
    return workspace_root(game_root, owner) / "runs"


@dataclass(frozen=True)
class RunLayout:
    directory: Path

    @property
    def record(self) -> Path:
        return self.directory / RUN_FILE

    @property
    def constraints(self) -> Path:
        return self.directory / "constraints.json"

    @property
    def output(self) -> Path:
        """The ``kimodo_gen --output`` stem."""
        return self.directory / "kimodo" / "sample"

    @property
    def previews(self) -> Path:
        return self.directory / "previews"

    @property
    def logs(self) -> Path:
        return self.directory / "logs"

    @property
    def grid(self) -> Path:
        return self.directory / "grid.mp4"

    def preview(self, sample: int) -> Path:
        return self.previews / f"{sample:02d}.mp4"


def layout(game_root: Path, run: Run) -> RunLayout:
    return RunLayout(runs_root(game_root, run.owner) / run.id)


def save_run(directory: Path, run: Run) -> None:
    directory.mkdir(parents=True, exist_ok=True)
    data = {"schema": RUN_SCHEMA, **asdict(run)}
    (directory / RUN_FILE).write_text(json.dumps(data, indent=2) + "\n", encoding="utf-8")


def load_run(directory: Path) -> Run:
    data = json.loads((Path(directory) / RUN_FILE).read_text(encoding="utf-8"))
    if data.pop("schema", None) != RUN_SCHEMA:
        raise ValueError(f"{directory} is not a generation run")
    return Run(**data)


def list_runs(game_root: Path, owner: str) -> list[Path]:
    """Run directories of an owner, newest first."""
    root = runs_root(game_root, owner)
    if not root.is_dir():
        return []
    return sorted((path for path in root.iterdir() if (path / RUN_FILE).is_file()), reverse=True)


# --- Commands --------------------------------------------------------------------------------------------------------


def kimodo_command(executable: str, run: Run, output: Path, constraints: Path | None) -> list[str]:
    command = [
        executable, run.prompt,
        "--model", run.model,
        "--duration", " ".join(f"{duration:g}" for duration in run.durations),
        "--seed", str(run.seed),
        "--num_samples", str(run.samples),
        "--diffusion_steps", str(run.diffusion_steps),
        "--bvh", "--bvh_standard_tpose",
        "--output", str(output),
    ]
    if constraints is not None:
        command += ["--constraints", str(constraints)]
    return command


def kimodo_environment(offline: bool, scratch: Path, base: dict[str, str] | None = None) -> dict[str, str]:
    environment = dict(os.environ if base is None else base)
    environment["TMPDIR"] = str(scratch)
    if offline:
        environment.update(OFFLINE_VARIABLES)
    return environment


def find_samples(output: Path, samples: int) -> list[Path]:
    """Sample BVH files written by ``kimodo_gen`` in sample order."""
    if samples == 1:
        single = output.with_suffix(".bvh")
        if single.is_file():
            return [single]
    # Kimodo treats a multi-sample output stem as a directory and writes <stem>/<name>_NN.bvh into it.
    found = sorted(output.glob(f"{output.name}_*.bvh")) or sorted(output.parent.glob(f"{output.name}_*.bvh"))
    if len(found) != samples:
        raise RuntimeError(f"Expected {samples} sample BVH files under {output}, found {len(found)}")
    return found


def grid_layout(count: int) -> tuple[int, int]:
    """Columns and rows of a grid of ``count`` samples."""
    columns = min(GRID_COLUMNS, max(1, math.ceil(math.sqrt(count))))
    return columns, math.ceil(count / columns)


def grid_position(index: int, count: int) -> tuple[int, int]:
    """Column and row of a sample in the grid, filled row first: sample 00, 01, 02 run along the top row."""
    columns, _ = grid_layout(count)
    return index % columns, index // columns


def picked(run: Run, provenances: Iterable[dict[str, Any]]) -> bool:
    """Whether any of these take provenances was picked from this run."""
    keys = ("prompt", "seed", "durations", "model", "diffusion_steps")
    expected = run.provenance(0)
    return any(record.get("kind") == "generated" and all(record.get(key) == expected[key] for key in keys)
               for record in provenances)


def grid_command(executable: str, videos: list[Path], output: Path) -> list[str]:
    width, height = TILE
    command = [executable, "-y", "-loglevel", "error"]
    for video in videos:
        command += ["-i", str(video)]
    scaled = "".join(
        f"[{index}:v]scale={width}:{height}:force_original_aspect_ratio=decrease,"
        f"pad={width}:{height}:(ow-iw)/2:(oh-ih)/2:color=black,setsar=1[t{index}];"
        for index in range(len(videos)))
    if len(videos) == 1:
        stacked = "[t0]copy[grid]"
    else:
        cells = (grid_position(index, len(videos)) for index in range(len(videos)))
        positions = "|".join(f"{column * width}_{row * height}" for column, row in cells)
        inputs = "".join(f"[t{index}]" for index in range(len(videos)))
        stacked = f"{inputs}xstack=inputs={len(videos)}:layout={positions}:fill=black[grid]"
    command += ["-filter_complex", scaled + stacked, "-map", "[grid]",
                "-c:v", "libx264", "-crf", "23", "-pix_fmt", "yuv420p", str(output)]
    return command


def preview_command(blender: str, setup: Path, script: Path, bvh: Path, video: Path, label: str,
                    view: str = "front") -> list[str]:
    return [blender, "--background", "--factory-startup", str(setup), "--python-exit-code", "1",
            "--python", str(script), "--", "--bvh", str(bvh), "--video", str(video), "--label", label,
            "--view", view]


# --- Running ---------------------------------------------------------------------------------------------------------


@dataclass
class _Process:
    label: str
    process: subprocess.Popen
    log: Any


@dataclass
class RunJob:
    """Generate, preview and tile one run, one poll at a time.

    ``preview`` builds the render command for a sample BVH and its video path. Stages: ``generating``, then
    ``previewing`` with up to ``jobs`` renders at once, then ``tiling``; finally ``done``, ``failed`` or
    ``cancelled``. ``message`` describes the current stage or the failure.
    """

    run: Run
    layout: RunLayout
    kimodo: str
    ffmpeg: str
    preview: Callable[[int, Path, Path], list[str]]
    offline: bool = True
    jobs: int = 6
    state: str = "pending"
    message: str = ""
    samples: list[Path] = field(default_factory=list)
    _running: list[_Process] = field(default_factory=list)
    _queue: list[int] = field(default_factory=list)

    @property
    def finished(self) -> bool:
        return self.state in ("done", "failed", "cancelled")

    @property
    def progress(self) -> str:
        if self.state == "previewing":
            done = self.run.samples - len(self._queue) - len(self._running)
            return f"Rendering previews {done}/{self.run.samples}"
        return self.message

    def start(self) -> None:
        directory = self.layout.directory
        self.layout.logs.mkdir(parents=True, exist_ok=True)
        self.layout.output.parent.mkdir(parents=True, exist_ok=True)
        save_run(directory, self.run)
        constraints = None
        if self.run.constraints is not None:
            self.layout.constraints.write_text(json.dumps(self.run.constraints, indent=1) + "\n",
                                               encoding="utf-8")
            constraints = self.layout.constraints
        command = kimodo_command(self.kimodo, self.run, self.layout.output, constraints)
        scratch = directory / "scratch"
        scratch.mkdir(exist_ok=True)
        self._spawn("kimodo", command, kimodo_environment(self.offline, scratch))
        self.state, self.message = "generating", f"Generating {self.run.samples} samples"

    def poll(self) -> str:
        """Advance the job if a stage finished; returns the state."""
        if self.finished or self.state == "pending":
            return self.state
        for item in list(self._running):
            code = item.process.poll()
            if code is None:
                continue
            item.log.close()
            self._running.remove(item)
            if code != 0:
                self._fail(f"{item.label} failed with exit code {code}; see {self.layout.logs / item.label}.log")
                return self.state
        if self._running:
            return self.state
        try:
            if self.state == "generating":
                self.samples = find_samples(self.layout.output, self.run.samples)
                self.layout.previews.mkdir(parents=True, exist_ok=True)
                self._queue = list(range(len(self.samples)))
                self.state = "previewing"
            if self.state == "previewing":
                while self._queue and len(self._running) < max(1, self.jobs):
                    sample = self._queue.pop(0)
                    command = self.preview(sample, self.samples[sample], self.layout.preview(sample))
                    self._spawn(f"preview-{sample:02d}", command, None)
                if self._running or self._queue:
                    return self.state
                missing = [path for path in map(self.layout.preview, range(self.run.samples)) if not path.is_file()]
                if missing:
                    raise RuntimeError(f"Preview renders did not write {missing[0].name}")
                videos = [self.layout.preview(sample) for sample in range(self.run.samples)]
                self._spawn("grid", grid_command(self.ffmpeg, videos, self.layout.grid), None)
                self.state, self.message = "tiling", "Tiling the sample grid"
                return self.state
            if self.state == "tiling":
                if not self.layout.grid.is_file():
                    raise RuntimeError("ffmpeg did not write the sample grid")
                self.state, self.message = "done", f"{self.run.samples} samples ready"
        except (OSError, RuntimeError) as error:
            self._fail(str(error))
        return self.state

    def cancel(self) -> None:
        for item in self._running:
            if item.process.poll() is None:
                item.process.terminate()
                try:
                    item.process.wait(timeout=5)
                except subprocess.TimeoutExpired:
                    item.process.kill()
                    item.process.wait()
            item.log.close()
        self._running.clear()
        self._queue.clear()
        if not self.finished:
            self.state, self.message = "cancelled", "Cancelled"

    def wait(self, interval: float = 0.2, timeout: float | None = None) -> str:
        """Poll until finished (for commands and tests)."""
        deadline = None if timeout is None else time.monotonic() + timeout
        while not self.finished:
            self.poll()
            if deadline is not None and time.monotonic() > deadline:
                self.cancel()
                self.state, self.message = "failed", "Timed out"
                break
            time.sleep(interval)
        return self.state

    def _spawn(self, label: str, command: list[str], environment: dict[str, str] | None) -> None:
        log = open(self.layout.logs / f"{label}.log", "w", encoding="utf-8")
        try:
            process = subprocess.Popen(command, stdout=log, stderr=subprocess.STDOUT, env=environment,
                                       cwd=self.layout.directory)
        except OSError as error:
            log.close()
            raise RuntimeError(f"Could not start {command[0]}: {error}") from error
        self._running.append(_Process(label, process, log))

    def _fail(self, message: str) -> None:
        self.cancel()
        self.state, self.message = "failed", message


def resolve_executable(configured: str, name: str) -> str:
    """A configured executable path, else one found on ``PATH``."""
    if configured:
        path = Path(configured).expanduser()
        if not path.is_file():
            raise RuntimeError(f"{name} is not at {path}")
        return str(path)
    found = shutil.which(name)
    if found is None:
        raise RuntimeError(f"{name} was not found; set its path in the extension preferences")
    return found
