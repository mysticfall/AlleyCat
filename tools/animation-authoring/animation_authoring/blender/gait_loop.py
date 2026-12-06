"""Gait loop workflow inside Blender: turn several strides of a walk take into a seamless, travelling loop take."""

from __future__ import annotations

import bpy
from mathutils import Matrix, Quaternion, Vector

from ..core import categories, editing, gait_loop, idle_loop, locomotion, locomotion_measure
from ..core import manifest as manifest_module
from . import idle, motion, workspace

OPERATION = "gait_loop"
CARRIERS = ("Root", "Hips")
STILL = 1e-5


class GaitLoopError(RuntimeError):
    pass


def _varies(curves) -> bool:
    """Whether any of the F-curves changes value; constant keys do not animate a bone."""
    for curve in curves:
        if curve is None or not len(curve.keyframe_points):
            continue
        values = [point.co[1] for point in curve.keyframe_points]
        if max(values) - min(values) > STILL:
            return True
    return False


def _carrier(rig, grouped) -> str:
    """The topmost bone that carries the root travel: ``Root`` when its location moves, else ``Hips``."""
    moving = {bone for (bone, _), curves in grouped.items() if _varies(curves)}
    for name in CARRIERS:
        if (name, "location") in grouped and name in moving:
            bone = rig.pose.bones.get(name)
            if bone is None:
                break
            animated = [parent.name for parent in bone.parent_recursive if parent.name in moving]
            if animated:
                raise GaitLoopError(f'"{name}" carries the travel but its parent {animated[0]} is animated too')
            if bone.rotation_mode == "AXIS_ANGLE":
                raise GaitLoopError(f'"{name}" uses axis-angle rotation, which walk loops do not support')
            return name
    raise GaitLoopError("The take moves neither Root nor Hips, so it has no root travel to loop")


def _sample_poses(rig, action, names, carrier: str, first: int, count: int):
    """Per-frame world joint heads and the carrier's world ``(location, rotation, scale)``."""
    scene = workspace.workspace_scene()
    previous = rig.animation_data.action if rig.animation_data else None
    current = scene.frame_current
    motion.assign(rig, action)
    world = rig.matrix_world
    rows, poses = [], []
    try:
        for frame in range(first, first + count):
            scene.frame_set(frame)
            rows.append([tuple(world @ rig.pose.bones[name].head) for name in names])
            location, rotation, scale = (world @ rig.pose.bones[carrier].matrix).decompose()
            poses.append((tuple(location), tuple(rotation), tuple(scale)))
    finally:
        motion.assign(rig, previous)
        scene.frame_set(current)
    return rows, poses


def _carrier_basis(rig, action, carrier: str, first: int, plan: gait_loop.GaitLoopPlan,
                   scales: list) -> tuple[list, list]:
    """Convert the looped world poses back to the carrier's local (basis) location and rotation.

    The carrier's parents are not animated, so the conversion reads them at any frame of the take.
    """
    scene = workspace.workspace_scene()
    previous = rig.animation_data.action if rig.animation_data else None
    current = scene.frame_current
    motion.assign(rig, action)
    bone = rig.pose.bones[carrier]
    to_armature = rig.matrix_world.inverted()
    locations, rotations = [], []
    try:
        scene.frame_set(first)
        for (location, rotation), scale in zip(plan.carrier, scales):
            world = Matrix.LocRotScale(Vector(location), Quaternion(rotation), Vector(scale))
            basis = rig.convert_space(pose_bone=bone, matrix=to_armature @ world, from_space="POSE",
                                      to_space="LOCAL")
            loc, rot, _ = basis.decompose()
            locations.append(tuple(loc))
            rotations.append(tuple(rot))
    finally:
        motion.assign(rig, previous)
        scene.frame_set(current)
    return locations, rotations


def _motion(names: list[str], rows: list) -> locomotion_measure.Motion:
    indices = [names.index(name) for name in locomotion_measure.REQUIRED]
    converted = [[locomotion_measure.from_blender(row[i]) for i in indices] for row in rows]
    return locomotion_measure.Motion(list(locomotion_measure.REQUIRED), converted, workspace.FPS)


def prepare_loop(model: manifest_module.Manifest, owner_key: str, take: manifest_module.Take,
                 loop_range: list[int] | None, width: int = gait_loop.WIDTH, search: int = gait_loop.SEARCH,
                 take_id: str = "", variant_id: str = "") -> tuple[manifest_module.Take, dict]:
    """Add a derived walk loop made from ``loop_range`` of ``take`` (proposed when ``None``).

    The proposal is the longest whole number of strides in the take's middle with the best seam; the loop crossfades
    into the take's own continuation (see ``core.gait_loop``) and keeps the source untouched. Returns the derived take
    and a summary with the strides, frames, travel and seam figures.
    """
    if take.category != locomotion.LOCOMOTION.name:
        raise GaitLoopError(f'Take "{take.id}" is not a locomotion take')
    try:
        gait_loop.require_gait_role(take.role)
    except idle_loop.LoopError as error:
        raise GaitLoopError(str(error)) from error
    rig = workspace.project_rig()
    source = workspace.take_actions().get(take.action)
    if rig is None or source is None:
        raise GaitLoopError(f'The Action of take "{take.id}" is not loaded')
    count = workspace.frame_count(source)
    first = workspace.frame_start(source)

    try:
        grouped = idle._curves(source)
    except idle.IdleError as error:
        raise GaitLoopError(str(error)) from error
    carrier = _carrier(rig, grouped)
    sampled = idle._sample_channels(rig, grouped, first, count)
    props = {(bone, kind): prop for (bone, kind, prop) in sampled}
    channels = {(bone, kind): values for (bone, kind, _), values in sampled.items()
                if not (bone == carrier and kind in (idle_loop.LOCATION, idle_loop.ROTATION))}
    # Only the carrier's subtree travels with it; bones outside would seem to move by the travel once it is removed.
    subtree = {carrier, *(bone.name for bone in rig.pose.bones[carrier].children_recursive)}
    names = [bone.name for bone in rig.pose.bones if bone.name in subtree and not workspace.is_helper_bone(bone.name)]
    missing = [name for name in locomotion_measure.REQUIRED if name not in names]
    if missing:
        raise GaitLoopError(f'The carrier "{carrier}" does not move {", ".join(missing)}')
    rows, poses = _sample_poses(rig, source, names, carrier, first, count)
    carrier_poses = [(location, rotation) for location, rotation, _ in poses]
    local = gait_loop.local_joints(rows, carrier_poses)

    try:
        stride = locomotion_measure.find_gait_cycle(_motion(names, rows))
        stride = stride[1] - stride[0]
    except locomotion_measure.MeasureError:
        stride = 0
    try:
        if loop_range is None:
            if not stride:
                raise GaitLoopError("No stride repeats in the take; set the timeline preview range instead")
            start, end, strides = gait_loop.propose_range(local, stride, width, search, workspace.FPS)
        else:
            start, end = loop_range
            end = min(end, count - 1)
            strides = round((end - start) / stride) if stride else 0
        plan = gait_loop.plan_gait_loop(take.role, channels, carrier, carrier_poses, start, end, width)
    except idle_loop.LoopError as error:
        raise GaitLoopError(str(error)) from error

    # Only location and rotation come back from the conversion; the source's world scale keeps the matrix faithful.
    scales = [poses[plan.start + i][2] for i in range(plan.period)] + [poses[plan.start][2]]
    locations, rotations = _carrier_basis(rig, source, carrier, first, plan, scales)
    looped = idle_loop.LoopPlan(plan.start, plan.end, plan.before, plan.after, dict(plan.channels))
    looped.channels[(carrier, idle_loop.LOCATION)] = locations
    looped.channels[(carrier, idle_loop.ROTATION)] = rotations
    props.setdefault((carrier, idle_loop.LOCATION), "location")
    props.setdefault((carrier, idle_loop.ROTATION),
                     "rotation_quaternion" if rig.pose.bones[carrier].rotation_mode == "QUATERNION"
                     else "rotation_euler")

    renamed = None
    if not take_id:
        # The loop is what the game plays, so it gets the context's name; a source holding it becomes <name>_raw.
        stem = editing.take_id_stem(take.category, variant_id or take.id, take.role, take.body)
        if take.id == stem:
            renamed = take.id
            editing.rename_take(model, take, editing.unique_take_id(model, f"{stem}_raw"))
            workspace.rename_action(renamed, take.id)
        take_id = editing.unique_take_id(model, stem)
    action = idle._write_action(rig, f"walk_loop.{take_id}", first, looped, props)
    try:
        derived = manifest_module.Take(
            id=take_id,
            category=take.category,
            role=take.role,
            body=take.body,
            provenance={"kind": "derived", "take": take.id, "range": [plan.start, plan.end], "operation": OPERATION},
            frames={"count": plan.period + 1, "rate": workspace.FPS},
            range=[0, plan.period],
        )
        editing.add_take(model, derived)
        workspace.adopt_action(action, take_id, owner_key)
        loop_rows, loop_poses = _sample_poses(rig, action, names, carrier, first, plan.period + 1)
        record = locomotion_measure.measure_gait_cycle(_motion(names, loop_rows), 0, plan.period)
        editing.set_measurement(derived, categories.GAIT_CYCLE, record)
    except Exception as error:
        if action.name in bpy.data.actions:
            bpy.data.actions.remove(action)
        existing = model.take(take_id)
        if existing is not None:
            editing.remove_take(model, existing)
        if renamed is not None:
            current = take.id
            editing.rename_take(model, take, renamed)
            workspace.rename_action(current, renamed)
        if isinstance(error, locomotion_measure.MeasureError):
            raise GaitLoopError(str(error)) from error
        raise

    loop_local = gait_loop.local_joints(loop_rows, [(location, rotation) for location, rotation, _ in loop_poses])
    summary = plan.summary(local, loop_local)
    feet = [names.index(name) for name in idle_loop.FEET if name in names]
    summary.update({
        "strides": strides,
        "stride_frames": stride,
        "period": plan.period,
        "carrier": carrier,
        "travel": record["travel"],
        "speed": record["speed"],
        # Feet against the source, both with the travel removed; the crossfade is where they may slide.
        "largest_foot_drift_m": max((idle_loop._distance(row[i], local[plan.start + f][i])
                                     for f, row in enumerate(loop_local[:-1]) for i in feet), default=0.0),
    })
    return derived, summary
