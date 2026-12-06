"""Idle workflow inside Blender: turn a range of an idle take into a seamless loop take."""

from __future__ import annotations

import bpy
from bpy_extras import anim_utils
from mathutils import Euler, Quaternion

from ..core import editing, idle, idle_loop
from ..core import manifest as manifest_module
from . import motion, workspace

OPERATION = "idle_loop"
PROPERTY_PATHS = {
    "location": idle_loop.LOCATION,
    "scale": idle_loop.SCALE,
    "rotation_quaternion": idle_loop.ROTATION,
    "rotation_euler": idle_loop.ROTATION,
}
CHANNEL_SIZES = {"location": 3, "scale": 3, "rotation_quaternion": 4, "rotation_euler": 3}


class IdleError(RuntimeError):
    pass


def _channelbag(action: bpy.types.Action):
    if not len(action.slots) or not len(action.layers) or not len(action.layers[0].strips):
        raise IdleError(f"{action.name} has no animation")
    bag = action.layers[0].strips[0].channelbag(action.slots[0])
    if bag is None:
        raise IdleError(f"{action.name} has no animation for its slot")
    return bag


def _curves(action: bpy.types.Action) -> dict[tuple[str, str], list]:
    """Group the Action's bone F-curves by ``(bone, rna property)``, indexed by array index."""
    grouped: dict[tuple[str, str], list] = {}
    for curve in _channelbag(action).fcurves:
        path = curve.data_path
        if not path.startswith('pose.bones["'):
            continue
        bone, rest = path[len('pose.bones["'):].split('"]', 1)
        prop = rest.lstrip(".")
        if prop not in PROPERTY_PATHS:
            raise IdleError(f'Unsupported channel "{prop}" on "{bone}"')
        if workspace.is_helper_bone(bone):
            raise IdleError(f'The take animates calibration helper "{bone}"')
        slots = grouped.setdefault((bone, prop), [None] * CHANNEL_SIZES[prop])
        slots[curve.array_index] = curve
    return grouped


def _default(prop: str, index: int) -> float:
    if prop == "scale" or (prop == "rotation_quaternion" and index == 0):
        return 1.0
    return 0.0


def _sample_channels(rig, grouped, first: int, count: int) -> dict[tuple[str, str], list]:
    channels: dict[tuple[str, str], list] = {}
    for (bone, prop), curves in grouped.items():
        values = []
        for frame in range(first, first + count):
            raw = [curve.evaluate(frame) if curve is not None else _default(prop, index)
                   for index, curve in enumerate(curves)]
            if prop == "rotation_euler":
                mode = rig.pose.bones[bone].rotation_mode
                q = Euler(raw, mode if mode in {"XYZ", "XZY", "YXZ", "YZX", "ZXY", "ZYX"} else "XYZ").to_quaternion()
                raw = [q.w, q.x, q.y, q.z]
            values.append(tuple(raw))
        channels[(bone, PROPERTY_PATHS[prop], prop)] = values
    return channels


def _sample_joints(rig, action, names, first: int, count: int) -> list[list[tuple[float, float, float]]]:
    scene = workspace.workspace_scene()
    previous = rig.animation_data.action if rig.animation_data else None
    current = scene.frame_current
    motion.assign(rig, action)
    world = rig.matrix_world
    rows = []
    try:
        for frame in range(first, first + count):
            scene.frame_set(frame)
            rows.append([tuple(world @ rig.pose.bones[name].head) for name in names])
    finally:
        motion.assign(rig, previous)
        scene.frame_set(current)
    return rows


def _write_action(rig, name: str, first: int, plan: idle_loop.LoopPlan, props: dict) -> bpy.types.Action:
    action = bpy.data.actions.new(name)
    action.use_fake_user = True
    action.use_frame_range = True
    action.frame_start = first
    action.frame_end = first + plan.period
    action.use_cyclic = True
    slot = action.slots.new(rig.id_type, rig.name)
    bag = anim_utils.action_ensure_channelbag_for_slot(action, slot)
    for (bone, kind), values in plan.channels.items():
        prop = props[(bone, kind)]
        path = f'pose.bones["{bone}"].{prop}'
        rows = []
        if prop == "rotation_euler":
            mode = rig.pose.bones[bone].rotation_mode
            mode = mode if mode in {"XYZ", "XZY", "YXZ", "YZX", "ZXY", "ZYX"} else "XYZ"
            previous = None
            for value in values:
                euler = Quaternion(value).to_euler(mode, previous) if previous else Quaternion(value).to_euler(mode)
                rows.append(tuple(euler))
                previous = euler
        elif prop == "rotation_quaternion":
            previous = None
            for value in values:
                q = Quaternion(value)
                if previous is not None:
                    q.make_compatible(previous)
                rows.append(tuple(q))
                previous = q
        else:
            rows = [tuple(value) for value in values]
        for index in range(CHANNEL_SIZES[prop]):
            curve = bag.fcurves.new(path, index=index, group_name=bone)
            curve.keyframe_points.add(len(rows))
            coordinates = []
            for i, row in enumerate(rows):
                coordinates.extend((first + i, row[index]))
            curve.keyframe_points.foreach_set("co", coordinates)
            for point in curve.keyframe_points:
                point.interpolation = "LINEAR"
            curve.update()
    return action


def prepare_loop(model: manifest_module.Manifest, owner_key: str, take: manifest_module.Take,
                 loop_range: list[int] | None, width: int = idle_loop.WIDTH, search: int = 0,
                 take_id: str = "", variant_id: str = "") -> tuple[manifest_module.Take, dict]:
    """Add a derived loop take made from ``loop_range`` of ``take``; returns the take and the seam summary.

    The loop crossfades into the take's own continuation (see ``core.idle_loop``) and keeps the source untouched.
    """
    if take.category != idle.IDLE.name or take.role != idle.LOOP:
        raise IdleError("Loops are prepared from idle loop takes")
    rig = workspace.project_rig()
    source = workspace.take_actions().get(take.action)
    if rig is None or source is None:
        raise IdleError(f"The Action of take {take.id} is not loaded")
    count = workspace.frame_count(source)
    first = workspace.frame_start(source)
    start, end = loop_range or take.range or [0, count - 1]
    end = min(end, count - 1)

    grouped = _curves(source)
    sampled = _sample_channels(rig, grouped, first, count)
    channels = {(bone, kind): values for (bone, kind, _), values in sampled.items()}
    props = {(bone, kind): prop for (bone, kind, prop) in sampled}
    names = [bone.name for bone in rig.pose.bones if not workspace.is_helper_bone(bone.name)]
    joints = _sample_joints(rig, source, names, first, count)
    try:
        plan = idle_loop.plan_loop(names, joints, channels, start, end, width, search)
    except idle_loop.LoopError as error:
        raise IdleError(str(error)) from error

    if not take_id:
        # The loop is what the game plays, so it gets the context's name; a source holding it becomes <name>_raw.
        stem = editing.take_id_stem(take.category, variant_id or take.id, take.role, take.body)
        if take.id == stem:
            old_id = take.id
            editing.rename_take(model, take, editing.unique_take_id(model, f"{stem}_raw"))
            workspace.rename_action(old_id, take.id)
        take_id = editing.unique_take_id(model, stem)
    action = _write_action(rig, f"loop.{take_id}", first, plan, props)
    try:
        looped = _sample_joints(rig, action, names, first, plan.period + 1)
        idle_loop.check_feet(names, joints, looped, plan.start)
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
        editing.set_measurement(derived, idle_loop_record_name(), {})
        workspace.adopt_action(action, take_id, owner_key)
    except Exception as error:
        if action.name in bpy.data.actions:
            bpy.data.actions.remove(action)
        existing = model.take(take_id)
        if existing is not None:
            editing.remove_take(model, existing)
        if isinstance(error, idle_loop.LoopError):
            raise IdleError(str(error)) from error
        raise
    return derived, plan.summary(joints, looped)


def idle_loop_record_name() -> str:
    return idle.IDLE.role(idle.LOOP).measurement
