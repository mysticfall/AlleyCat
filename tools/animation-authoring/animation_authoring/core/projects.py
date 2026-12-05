"""Animation project owners, locations and paired saves.

Every owner (the core game, or one content pack) has at most one animation project: an action-only ``.blend`` and its
JSON manifest side by side. Owners are discovered from locations alone; no repository code names a specific pack.
See `specs/tooling/animation-authoring/project-format.md`.
"""
from __future__ import annotations

import os
import tempfile
from dataclasses import dataclass
from pathlib import Path
from typing import Callable, Iterable, Mapping

from . import manifest as manifest_module
from .manifest import Issue, Manifest, ManifestError

CORE = "core"
PACK = "pack"
BLEND_NAME = "animations.blend"
MANIFEST_NAME = "animations.json"
CORE_DIRECTORY = Path("assets/animations")
CONTENT_DIRECTORY = Path("content")
PACK_DIRECTORY = Path("animations")


@dataclass(frozen=True)
class Owner:
    """The core game or one content pack, located under a Godot project root (the repository's ``game/``)."""

    kind: str
    name: str
    directory: Path

    @property
    def label(self) -> str:
        return "the core game" if self.kind == CORE else f'content pack "{self.name}"'

    @property
    def blend(self) -> Path:
        return self.directory / BLEND_NAME

    @property
    def manifest(self) -> Path:
        return self.directory / MANIFEST_NAME

    @property
    def state(self) -> str:
        """``missing`` (no project yet), ``complete``, or ``incomplete`` (one file of the pair is absent)."""
        blend, manifest = self.blend.is_file(), self.manifest.is_file()
        if blend and manifest:
            return "complete"
        return "incomplete" if blend or manifest else "missing"


def core_owner(game_root: os.PathLike | str) -> Owner:
    return Owner(CORE, CORE, Path(game_root) / CORE_DIRECTORY)


def pack_owner(game_root: os.PathLike | str, pack: str) -> Owner:
    return Owner(PACK, pack, Path(game_root) / CONTENT_DIRECTORY / pack / PACK_DIRECTORY)


def discover(game_root: os.PathLike | str) -> list[Owner]:
    """The core owner followed by one owner per directory directly under ``content/``, sorted by name.

    Packs are listed whether or not they already have an animation project, so the tool can create one.
    """
    root = Path(game_root)
    owners = [core_owner(root)]
    content = root / CONTENT_DIRECTORY
    if content.is_dir():
        packs = sorted(entry.name for entry in content.iterdir()
                       if entry.is_dir() and not entry.name.startswith("."))
        owners.extend(pack_owner(root, pack) for pack in packs)
    return owners


def owner_of(path: os.PathLike | str, game_root: os.PathLike | str) -> Owner | None:
    """The owner whose project contains ``path`` (its ``.blend`` or manifest), or ``None``."""
    target = Path(path).resolve()
    for owner in discover(game_root):
        if target.parent == owner.directory.resolve():
            return owner
    return None


def load(owner: Owner) -> Manifest:
    """Read and validate an owner's manifest; the error names the owner."""
    if owner.state != "complete":
        raise ManifestError([Issue("", f"project is {owner.state}: expected {owner.blend} and {owner.manifest}")],
                            owner.label)
    return manifest_module.load(owner.manifest, owner.label)


# --- Blend consistency -----------------------------------------------------------------------------------------------


def check_actions(manifest: Manifest, actions: Mapping[str, int]) -> list[Issue]:
    """Compare a project's Actions (name → sampled frame count) with its takes.

    Reports take Actions no take refers to, takes whose Action is missing, frame counts that disagree, and Actions
    that are not take Actions at all. An interrupted save shows up here as one of the first two.
    """
    issues: list[Issue] = []
    takes = {take.action: (index, take) for index, take in enumerate(manifest.takes)}
    for name in sorted(actions):
        if name in takes:
            index, take = takes[name]
            if actions[name] != take.frames["count"]:
                issues.append(Issue(f"takes[{index}].frames.count",
                                    f"Action {name} has {actions[name]} frames, manifest says {take.frames['count']}"))
        elif manifest_module.take_id_of(name) is not None:
            issues.append(Issue("", f"Action {name} belongs to no take"))
        else:
            issues.append(Issue("", f"Action {name} is not a take Action and will be ignored"))
    for name, (index, take) in takes.items():
        if name not in actions:
            issues.append(Issue(f"takes[{index}]", f"Action {name} is missing from the .blend"))
    return issues


# --- Paired save -----------------------------------------------------------------------------------------------------


BlendWriter = Callable[[Path], None]
BlendReader = Callable[[Path], Mapping[str, int]]


def save(owner: Owner, manifest: Manifest, write_blend: BlendWriter,
         read_actions: BlendReader | None = None) -> None:
    """Write an owner's project as a pair, keeping the previous pair if anything fails before replacement.

    ``write_blend`` writes the action-only ``.blend`` to the staging path it is given. When ``read_actions`` is
    supplied, the staged ``.blend`` is checked against the manifest before anything is replaced. The ``.blend``
    replaces its predecessor first and the manifest last, so an interruption between the two is detected by
    :func:`check_actions` as unreferenced Actions or takes without Actions.
    """
    text = manifest_module.dumps(manifest)
    owner.directory.mkdir(parents=True, exist_ok=True)
    staged_blend = _staging_path(owner.directory, ".blend")
    staged_manifest = _staging_path(owner.directory, ".json")
    try:
        write_blend(staged_blend)
        if not staged_blend.is_file():
            raise ManifestError([Issue("", "the .blend writer produced no file")], owner.label)
        if read_actions is not None:
            issues = [issue for issue in check_actions(manifest, read_actions(staged_blend))
                      if "will be ignored" not in issue.message]
            if issues:
                raise ManifestError(issues, owner.label)
        staged_manifest.write_text(text, encoding="utf-8")
        os.replace(staged_blend, owner.blend)
        os.replace(staged_manifest, owner.manifest)
    finally:
        for path in (staged_blend, staged_manifest):
            path.unlink(missing_ok=True)


def _staging_path(directory: Path, suffix: str) -> Path:
    handle, name = tempfile.mkstemp(prefix=".animations-staging-", suffix=suffix, dir=directory)
    os.close(handle)
    path = Path(name)
    path.unlink()
    return path


def validate_all(owners: Iterable[Owner]) -> dict[str, list[str]]:
    """Validate every owner's manifest without Blender; returns problems keyed by owner label."""
    report: dict[str, list[str]] = {}
    for owner in owners:
        if owner.state == "missing":
            continue
        try:
            load(owner)
            report[owner.label] = []
        except ManifestError as error:
            report[owner.label] = [str(issue) for issue in error.issues]
    return report
