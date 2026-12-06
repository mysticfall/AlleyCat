"""Validate and publish the canonical SOMA rig data the runtime reads.

The runtime reads two files under ``game/assets/animations/motionbricks/``:

- ``poses.json``: the canonical SOMA skeleton read from the calibrated setup's ``Kimodo_Source`` rig (names, parents,
  identity-rest local offsets, Blender rest matrices and the hashes of the inputs it was read from).
- ``model-frames.json``: Kimodo's SOMA77 global rotation offsets between its model frame and the standard T-pose.

Both are read-only exports: producing them never modifies the setup or any other input. Publication replaces one
destination at a time, and the previous bytes survive any validation or write failure.
"""

from __future__ import annotations

import json
import math
import os
import tempfile
from pathlib import Path
from typing import Any

POSES = "poses"
MODEL_FRAMES = "model-frames"
KINDS = (POSES, MODEL_FRAMES)
DIRECTORY = Path("assets/animations/motionbricks")
FILES = {POSES: "poses.json", MODEL_FRAMES: "model-frames.json"}


def _require(condition: bool, message: str) -> None:
    if not condition:
        raise ValueError(message)


def _numbers(values: Any, count: int) -> None:
    _require(isinstance(values, list) and len(values) == count, "Invalid numeric row size")
    _require(all(type(v) in (int, float) and math.isfinite(v) for v in values), "Non-finite numeric row")


def _matrix(value: Any, size: int) -> None:
    _require(isinstance(value, list) and len(value) == size, "Invalid matrix size")
    for row in value:
        _numbers(row, size)


def validate(data: Any, kind: str) -> None:
    """Checks structure and integrity only; raises :class:`ValueError` on the first problem."""
    _require(kind in KINDS, f"Unknown rig data kind {kind!r}")
    _require(isinstance(data, dict), "Expected an object")
    names = data.get("names")
    _require(isinstance(names, list) and bool(names) and all(isinstance(n, str) and n for n in names),
             "Missing joint names")
    _require(len(set(names)) == len(names) and names[0] == "Hips", "Invalid joint identity")
    count = len(names)
    if kind == MODEL_FRAMES:
        _require(set(data) == {"names", "offsets"}, "Unexpected model-frame fields")
        offsets = data.get("offsets")
        _require(isinstance(offsets, list) and len(offsets) == count, "Incomplete model frames")
        for offset in offsets:
            _matrix(offset, 3)
        return
    _require(set(data) == {"names", "parents", "rest", "blenderRest", "sources"}, "Unexpected pose fields")
    parents = data["parents"]
    _require(isinstance(parents, list) and len(parents) == count and parents[0] == -1, "Invalid parent layout")
    for index, parent in enumerate(parents[1:], 1):
        _require(type(parent) is int and 0 <= parent < index, "Parent must precede child")
    rest = data["rest"]
    _require(isinstance(rest, list) and len(rest) == count, "Incomplete rest pose")
    for row in rest:
        _numbers(row, 7)
        _require(any(v != 0 for v in row[3:]), "Zero quaternion")
    rests = data["blenderRest"]
    _require(isinstance(rests, list) and len(rests) == count, "Incomplete Blender rests")
    for matrix in rests:
        _matrix(matrix, 4)
    sources = data["sources"]
    _require(isinstance(sources, dict) and bool(sources), "Missing source hashes")
    for path, digest in sources.items():
        _require(isinstance(path, str) and bool(path) and isinstance(digest, str) and len(digest) == 64
                 and all(c in "0123456789abcdef" for c in digest), "Invalid source hash")


def destination(game_root: Path, kind: str) -> Path:
    _require(kind in KINDS, f"Unknown rig data kind {kind!r}")
    return Path(game_root) / DIRECTORY / FILES[kind]


def publish(path: Path, data: dict[str, Any], kind: str) -> None:
    """Validates, stages beside ``path``, re-reads the staged bytes and replaces ``path``."""
    validate(data, kind)
    text = json.dumps(data, separators=(",", ":"), allow_nan=False)
    path = Path(path)
    path.parent.mkdir(parents=True, exist_ok=True)
    descriptor, name = tempfile.mkstemp(prefix=f".{path.name}.", suffix=".tmp", dir=path.parent)
    staged = Path(name)
    try:
        os.close(descriptor)
        staged.write_text(text, encoding="utf-8")
        loaded = json.loads(staged.read_text(encoding="utf-8"))
        validate(loaded, kind)
        _require(loaded == data, "Staged rig data differs from the validated data")
        os.replace(staged, path)
    finally:
        staged.unlink(missing_ok=True)
