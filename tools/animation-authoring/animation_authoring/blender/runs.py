"""Generation runs inside Blender: background jobs, samples as workspace Actions, and picking a sample as a take.

Runs live in the ignored per-owner workspace (``core.generation``). Samples are imported as untagged Actions named
``sample.<run id>.<NN>`` so they never reach the project file; picking copies one into a project take.
"""
from __future__ import annotations

from pathlib import Path

import bpy

from ..core import editing, generation
from ..core import manifest as manifest_module
from . import motion, preferences, workspace

RENDER_SCRIPT = Path(__file__).with_name("render_sample.py")
SAMPLE_TAG = "animation_authoring_sample"
POLL_SECONDS = 0.5

_jobs: dict[str, generation.RunJob] = {}


def job(directory: str | Path) -> generation.RunJob | None:
    return _jobs.get(str(directory))


def active() -> bool:
    return any(not item.finished for item in _jobs.values())


def start(context: bpy.types.Context, run: generation.Run) -> Path:
    """Start a run in the background; returns its workspace directory."""
    prefs = preferences.get(context)
    game_root = preferences.game_root(context)
    kimodo = generation.resolve_executable(prefs.kimodo_gen if prefs else "", "kimodo_gen")
    ffmpeg = generation.resolve_executable("", "ffmpeg")
    blender = bpy.app.binary_path
    setup = workspace.setup_path(game_root, run.body)

    def preview(sample: int, bvh: Path, video: Path) -> list[str]:
        return generation.preview_command(blender, setup, RENDER_SCRIPT, bvh, video, f"Sample {sample:02d}")

    layout = generation.layout(game_root, run)
    item = generation.RunJob(run, layout, kimodo, ffmpeg, preview,
                             offline=prefs.offline if prefs else True, jobs=prefs.jobs if prefs else 6)
    item.start()
    _jobs[str(layout.directory)] = item
    if not bpy.app.timers.is_registered(_tick):
        bpy.app.timers.register(_tick, first_interval=POLL_SECONDS, persistent=True)
    return layout.directory


def cancel(directory: str | Path) -> None:
    item = job(directory)
    if item is not None:
        item.cancel()


def cancel_all() -> None:
    for item in _jobs.values():
        item.cancel()


def status(directory: str | Path) -> str:
    """A short status line: the live job's progress, else what is on disk."""
    item = job(directory)
    if item is not None:
        return item.progress if not item.finished else item.message
    layout = generation.RunLayout(Path(directory))
    if layout.grid.is_file():
        return "Samples ready"
    return "Incomplete run"


def _tick() -> float | None:
    for item in list(_jobs.values()):
        if not item.finished:
            item.poll()
    for window in getattr(bpy.context.window_manager, "windows", []):
        for area in window.screen.areas:
            if area.type == "VIEW_3D":
                area.tag_redraw()
    return POLL_SECONDS if active() else None


def sample_name(run: generation.Run, sample: int) -> str:
    return f"sample.{run.id}.{sample:02d}"


def sample_action(directory: str | Path, sample: int) -> bpy.types.Action | None:
    run = generation.load_run(Path(directory))
    return bpy.data.actions.get(sample_name(run, sample))


def load_samples(directory: str | Path) -> list[bpy.types.Action]:
    """Import the run's sample BVHs as workspace Actions (once); returns them in sample order."""
    directory = Path(directory)
    run = generation.load_run(directory)
    layout = generation.RunLayout(directory)
    paths = generation.find_samples(layout.output, run.samples)
    rig = workspace.project_rig()
    actions = []
    for index, path in enumerate(paths):
        name = sample_name(run, index)
        action = bpy.data.actions.get(name)
        if action is None:
            action, modes = motion.import_bvh(path, name)
            action[SAMPLE_TAG] = str(directory)
            for target in (rig, workspace.preview_rig("female"), workspace.preview_rig("male")):
                if target is not None:
                    try:
                        motion.apply_rotation_modes(target, modes)
                    except (AttributeError, TypeError, RuntimeError):
                        pass  # overridden pose bones may refuse edits; the BVH modes match the setups already
        actions.append(action)
    return actions


def preview_sample(directory: str | Path, sample: int) -> None:
    action = sample_action(directory, sample)
    if action is None:
        raise RuntimeError(f"Sample {sample} is not loaded; load the samples first")
    workspace.preview(action, None)


def pick(model: manifest_module.Manifest, owner_key: str, directory: str | Path, sample: int, body: str,
         take_id: str = "") -> manifest_module.Take:
    """Copy a loaded sample into the project as a candidate take of the run's role."""
    directory = Path(directory)
    run = generation.load_run(directory)
    source = sample_action(directory, sample)
    if source is None:
        raise RuntimeError(f"Sample {sample} is not loaded; load the samples first")
    take_id = take_id or editing.unique_take_id(model, f"{run.role}_{body}")
    take = manifest_module.Take(
        id=take_id,
        category=run.category,
        role=run.role,
        body=body,
        provenance=run.provenance(sample),
        frames={"count": workspace.frame_count(source), "rate": workspace.FPS},
    )
    editing.add_take(model, take)
    action = source.copy()
    if SAMPLE_TAG in action:
        del action[SAMPLE_TAG]
    try:
        workspace.adopt_action(action, take_id, owner_key)
    except Exception:
        bpy.data.actions.remove(action)
        editing.remove_take(model, take)
        raise
    return take


def runs(context: bpy.types.Context, owner_key: str) -> list[tuple[Path, generation.Run]]:
    """The owner's runs, newest first, skipping unreadable records."""
    found = []
    for directory in generation.list_runs(preferences.game_root(context), owner_key):
        try:
            found.append((directory, generation.load_run(directory)))
        except (OSError, ValueError, KeyError, TypeError):
            continue
    return found
