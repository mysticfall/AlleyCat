"""Full-body pose constraints authored by posing SOMA with the control rig.

The author poses the workspace SOMA copy through the control rig and captures its evaluated pose at a clip frame.
Each capture is a :class:`Pose`: the frame index in the generated clip (frame 0 is the clip's first frame, at
:data:`FPS`), the 77 canonical joints' local rotations as Kimodo axis-angle vectors, and the Hips position. Poses are
kept per owner in the ignored workspace, beside the control rig's workspace file, so they survive restarts.

:func:`fullbody_constraint` turns the poses into one Kimodo ``fullbody`` constraint for a run of a given duration,
refusing frames outside the clip, and :func:`merge` joins it with a recipe's constraints into the run's list.

Coordinates follow Kimodo: Y up, metres. Blender is Z up, so :func:`canonical_pose` converts Blender world
rotations with :data:`BLENDER_TO_KIMODO`. The maths uses plain 3×3 lists, so it runs without Blender.
"""
from __future__ import annotations

import json
import math
import os
import tempfile
from dataclasses import dataclass, field
from pathlib import Path
from typing import Any, Sequence

FPS = 30
SCHEMA = "animation_authoring_poses_v1"
JOINTS = 77
DIRECTORY = "pose"
POSES_FILE = "poses.json"
RIG_FILE = "control_rig.blend"

Matrix3 = Sequence[Sequence[float]]

BLENDER_TO_KIMODO = ((1.0, 0.0, 0.0), (0.0, 0.0, 1.0), (0.0, -1.0, 0.0))
"""Blender's Z-up world to Kimodo's Y-up world (and Blender's -Y forward to Kimodo's +Z forward)."""


class PoseError(ValueError):
    pass


# --- Rotation maths --------------------------------------------------------------------------------------------------


def multiply(a: Matrix3, b: Matrix3) -> list[list[float]]:
    return [[sum(a[row][k] * b[k][column] for k in range(3)) for column in range(3)] for row in range(3)]


def transpose(a: Matrix3) -> list[list[float]]:
    return [[a[column][row] for column in range(3)] for row in range(3)]


def orthonormal(a: Matrix3) -> list[list[float]]:
    """``a`` with unit columns, which is the inverse-by-transpose precondition for bone rotations."""
    columns = []
    for column in range(3):
        length = math.sqrt(sum(a[row][column] ** 2 for row in range(3)))
        if length < 1e-12:
            raise PoseError("Degenerate rotation matrix")
        columns.append([a[row][column] / length for row in range(3)])
    return [[columns[column][row] for column in range(3)] for row in range(3)]


def axis_angle(m: Matrix3) -> list[float]:
    """The rotation vector (axis × angle in radians, angle in [0, π]) of a rotation matrix."""
    trace = m[0][0] + m[1][1] + m[2][2]
    if trace > 0:
        s = 2.0 * math.sqrt(trace + 1.0)
        w, x, y, z = 0.25 * s, (m[2][1] - m[1][2]) / s, (m[0][2] - m[2][0]) / s, (m[1][0] - m[0][1]) / s
    elif m[0][0] > m[1][1] and m[0][0] > m[2][2]:
        s = 2.0 * math.sqrt(1.0 + m[0][0] - m[1][1] - m[2][2])
        w, x, y, z = (m[2][1] - m[1][2]) / s, 0.25 * s, (m[0][1] + m[1][0]) / s, (m[0][2] + m[2][0]) / s
    elif m[1][1] > m[2][2]:
        s = 2.0 * math.sqrt(1.0 + m[1][1] - m[0][0] - m[2][2])
        w, x, y, z = (m[0][2] - m[2][0]) / s, (m[0][1] + m[1][0]) / s, 0.25 * s, (m[1][2] + m[2][1]) / s
    else:
        s = 2.0 * math.sqrt(1.0 + m[2][2] - m[0][0] - m[1][1])
        w, x, y, z = (m[1][0] - m[0][1]) / s, (m[0][2] + m[2][0]) / s, (m[1][2] + m[2][1]) / s, 0.25 * s
    if w < 0:
        w, x, y, z = -w, -x, -y, -z
    sine = math.sqrt(x * x + y * y + z * z)
    if sine < 1e-12:
        return [0.0, 0.0, 0.0]
    angle = 2.0 * math.atan2(sine, w)
    return [x / sine * angle, y / sine * angle, z / sine * angle]


def rotation(vector: Sequence[float]) -> list[list[float]]:
    """The rotation matrix of a rotation vector (Rodrigues)."""
    angle = math.sqrt(sum(value * value for value in vector))
    if angle < 1e-12:
        return [[1.0, 0.0, 0.0], [0.0, 1.0, 0.0], [0.0, 0.0, 1.0]]
    x, y, z = (value / angle for value in vector)
    c, s, t = math.cos(angle), math.sin(angle), 1.0 - math.cos(angle)
    return [[t * x * x + c, t * x * y - s * z, t * x * z + s * y],
            [t * x * y + s * z, t * y * y + c, t * y * z - s * x],
            [t * x * z - s * y, t * y * z + s * x, t * z * z + c]]


def canonical_pose(parents: Sequence[int], pose_globals: Sequence[Matrix3], rest_globals: Sequence[Matrix3],
                   hips: Sequence[float]) -> tuple[list[list[float]], list[float]]:
    """Kimodo local rotations and root position of a posed SOMA skeleton.

    ``pose_globals`` and ``rest_globals`` are the Blender world rotations of the canonical joints, in canonical
    order, posed and at rest; ``parents`` holds each joint's canonical parent index (``-1`` for Hips). Kimodo's
    global rotation of a joint is its rotation from rest, carried into Kimodo's axes; local rotations are relative
    to the parent's global rotation. ``hips`` is the Blender world position of the Hips head.
    """
    if not len(parents) == len(pose_globals) == len(rest_globals):
        raise PoseError("Parents, posed and rest rotations must describe the same joints")
    axes, back = BLENDER_TO_KIMODO, transpose(BLENDER_TO_KIMODO)
    globals_ = []
    for posed, rest in zip(pose_globals, rest_globals):
        delta = multiply(orthonormal(posed), transpose(orthonormal(rest)))
        globals_.append(multiply(multiply(axes, delta), back))
    local = []
    for index, parent in enumerate(parents):
        if parent >= index:
            raise PoseError("Joints must follow their parents")
        matrix = globals_[index] if parent < 0 else multiply(transpose(globals_[parent]), globals_[index])
        local.append([_clean(value) for value in axis_angle(matrix)])
    root = [float(sum(axes[row][k] * hips[k] for k in range(3))) for row in range(3)]
    return local, root


def _clean(value: float) -> float:
    rounded = round(value, 7)
    return 0.0 if rounded == 0 else rounded


# --- Poses -----------------------------------------------------------------------------------------------------------


@dataclass
class Pose:
    """One captured full-body pose at a clip frame."""

    frame: int
    rotations: list[list[float]]
    root: list[float]

    def validate(self) -> None:
        if not isinstance(self.frame, int) or isinstance(self.frame, bool) or self.frame < 0:
            raise PoseError(f"A pose frame must be a non-negative whole number, not {self.frame!r}")
        if len(self.rotations) != JOINTS or any(len(rotation) != 3 for rotation in self.rotations):
            raise PoseError(f"A pose needs {JOINTS} joint rotations of three values")
        if len(self.root) != 3:
            raise PoseError("A pose needs a three-value root position")
        if not all(math.isfinite(value) for value in (*self.root, *(v for r in self.rotations for v in r))):
            raise PoseError("A pose holds a non-finite value")


@dataclass
class PoseSet:
    """An owner's captured poses, sorted by frame, and whether the first pose also ends the clip."""

    poses: list[Pose] = field(default_factory=list)
    same_start_end: bool = False

    def add(self, pose: Pose) -> bool:
        """Add a pose, replacing one at the same frame; returns whether one was replaced."""
        pose.validate()
        replaced = self.remove(pose.frame)
        self.poses.append(pose)
        self.poses.sort(key=lambda item: item.frame)
        return replaced

    def remove(self, frame: int) -> bool:
        before = len(self.poses)
        self.poses = [pose for pose in self.poses if pose.frame != frame]
        return len(self.poses) != before

    def frames(self) -> list[int]:
        return [pose.frame for pose in self.poses]


def frame_count(duration: float) -> int:
    """Frames in a generated clip of ``duration`` seconds."""
    return int(round(duration * FPS))


def fullbody_constraint(pose_set: PoseSet, duration: float) -> dict[str, Any] | None:
    """One Kimodo ``fullbody`` constraint holding every pose, or ``None`` without poses.

    With ``same_start_end`` the pose at frame 0 is repeated at the clip's last frame. Raises :class:`PoseError` with
    the offending frames when a pose falls outside a clip of ``duration`` seconds.
    """
    if not pose_set.poses:
        if pose_set.same_start_end:
            raise PoseError("Using the same pose at start and end needs a pose at frame 0")
        return None
    count = frame_count(duration)
    last = count - 1
    outside = [pose.frame for pose in pose_set.poses if not 0 <= pose.frame <= last]
    if outside:
        raise PoseError(f"Pose frames {', '.join(map(str, outside))} are outside the {duration:g} s clip "
                        f"(frames 0–{last}); lengthen the run or remove those poses")
    poses = list(pose_set.poses)
    if pose_set.same_start_end:
        first = next((pose for pose in poses if pose.frame == 0), None)
        if first is None:
            raise PoseError("Using the same pose at start and end needs a pose at frame 0")
        if last == 0:
            raise PoseError("A one-frame clip cannot end on a separate pose")
        if any(pose.frame == last for pose in poses):
            raise PoseError(f"Frame {last} already has its own pose; remove it to end on the start pose")
        poses.append(Pose(last, first.rotations, first.root))
    for pose in poses:
        pose.validate()
    return {
        "type": "fullbody",
        "frame_indices": [pose.frame for pose in poses],
        "local_joints_rot": [[list(rotation) for rotation in pose.rotations] for pose in poses],
        "root_positions": [list(pose.root) for pose in poses],
    }


def merge(*lists: list[dict[str, Any]] | None) -> list[dict[str, Any]] | None:
    """Join constraint lists into one run's list; ``None`` when nothing constrains the run."""
    merged = [constraint for constraints in lists if constraints for constraint in constraints]
    return merged or None


# --- Storage ---------------------------------------------------------------------------------------------------------


def pose_directory(workspace_root: Path) -> Path:
    return Path(workspace_root) / DIRECTORY


def poses_path(workspace_root: Path) -> Path:
    return pose_directory(workspace_root) / POSES_FILE


def rig_path(workspace_root: Path) -> Path:
    """The control rig's workspace file, which holds the rig and its keys."""
    return pose_directory(workspace_root) / RIG_FILE


def to_data(pose_set: PoseSet) -> dict[str, Any]:
    return {"schema": SCHEMA, "same_start_end": pose_set.same_start_end,
            "poses": [{"frame": pose.frame, "rotations": pose.rotations, "root": pose.root}
                      for pose in pose_set.poses]}


def from_data(data: Any) -> PoseSet:
    if not isinstance(data, dict) or data.get("schema") != SCHEMA:
        raise PoseError("Not an animation authoring pose file")
    pose_set = PoseSet(same_start_end=bool(data.get("same_start_end", False)))
    for item in data.get("poses", []):
        try:
            pose = Pose(item["frame"], [list(map(float, rotation)) for rotation in item["rotations"]],
                        list(map(float, item["root"])))
        except (KeyError, TypeError, ValueError) as error:
            raise PoseError(f"Invalid pose entry: {error}") from error
        pose_set.add(pose)
    return pose_set


def load(path: Path) -> PoseSet:
    """The poses stored at ``path``; an empty set when the file does not exist."""
    path = Path(path)
    if not path.is_file():
        return PoseSet()
    try:
        data = json.loads(path.read_text(encoding="utf-8"))
    except json.JSONDecodeError as error:
        raise PoseError(f"{path} is not valid JSON: {error}") from error
    return from_data(data)


def save(path: Path, pose_set: PoseSet) -> None:
    """Write the poses atomically, so an interrupted write keeps the previous file."""
    path = Path(path)
    path.parent.mkdir(parents=True, exist_ok=True)
    handle, staged = tempfile.mkstemp(dir=path.parent, prefix=".poses-", suffix=".json")
    try:
        with os.fdopen(handle, "w", encoding="utf-8") as stream:
            json.dump(to_data(pose_set), stream, indent=1)
            stream.write("\n")
        os.replace(staged, path)
    except BaseException:
        Path(staged).unlink(missing_ok=True)
        raise
