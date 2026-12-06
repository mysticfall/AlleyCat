"""Locomotion workflow in Blender: sample a take, propose its cycle or turn episode, and measure it."""

from __future__ import annotations

from ..core import categories, editing, locomotion, locomotion_measure
from ..core import manifest as manifest_module
from . import idle, workspace


class LocomotionError(RuntimeError):
    pass


def _sign(role: str) -> int:
    return 1 if role.startswith("left") else -1


def sample(take: manifest_module.Take) -> locomotion_measure.Motion:
    """Sample the take's Action on the project rig in the canonical SOMA frame."""
    if take.category != locomotion.LOCOMOTION.name:
        raise LocomotionError(f'Take "{take.id}" is not a locomotion take')
    rig = workspace.project_rig()
    action = workspace.take_actions().get(take.action)
    if rig is None or action is None:
        raise LocomotionError(f'The Action of take "{take.id}" is not loaded')
    names = list(locomotion_measure.REQUIRED)
    rows = idle._sample_joints(rig, action, names, workspace.frame_start(action), workspace.frame_count(action))
    converted = [[locomotion_measure.from_blender(point) for point in row] for row in rows]
    return locomotion_measure.Motion(names, converted, workspace.FPS)


def propose(take: manifest_module.Take, motion: locomotion_measure.Motion | None = None) -> tuple[int, int]:
    """Propose a ``[start, end)`` range: a gait cycle or the middle turn episode."""
    motion = motion or sample(take)
    role = categories.require(take.category).role(take.role)
    if role.measurement == categories.GAIT_CYCLE:
        return locomotion_measure.find_gait_cycle(motion)
    return locomotion_measure.find_turn_episode(motion, _sign(take.role))


def measure(take: manifest_module.Take, take_range: list[int] | None,
            motion: locomotion_measure.Motion | None = None) -> dict:
    """Set the take's range (proposed when ``take_range`` is ``None``) and record its measurement."""
    motion = motion or sample(take)
    start, end = take_range if take_range is not None else propose(take, motion)
    role = categories.require(take.category).role(take.role)
    try:
        if role.measurement == categories.GAIT_CYCLE:
            if end >= len(motion):
                raise locomotion_measure.MeasureError("A gait cycle needs the frame after its range")
            record = locomotion_measure.measure_gait_cycle(motion, start, end)
        else:
            record = locomotion_measure.measure_turn(motion, start, end, _sign(take.role))
    except locomotion_measure.MeasureError as error:
        raise LocomotionError(str(error)) from error
    editing.set_range(take, start, end)
    editing.set_measurement(take, role.measurement, record)
    return record
