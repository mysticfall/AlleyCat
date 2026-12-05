"""Prepare a reviewable SOMA idle Action without changing the generated take."""
from __future__ import annotations

import bpy
from bpy_extras.anim_utils import action_ensure_channelbag_for_slot, action_get_channelbag_for_slot
from mathutils import Quaternion, Vector

from .calibrated_setup import SOURCE_ARMATURE_NAME, bind_action_slot

ROTATION_MODES = "kimodo_idle_loop_rotation_modes"
FEET = ("LeftFoot", "RightFoot", "LeftToeBase", "RightToeBase")
LANDMARKS = ("Hips", *FEET)
MAX_ROTATION = 0.20  # radians of local bone correction
MAX_TRANSLATION = 0.025  # metres of local translation correction or root drift
MAX_FOOT_CORRECTION = 0.020  # metres, evaluated in world space


def apply_rotation_modes(owner, action):
    """Restore the authored rotation representation when appending a repaired Action."""
    for name, mode in action.get(ROTATION_MODES, {}).items():
        bone = owner.pose.bones.get(name)
        if bone is None or mode not in {"QUATERNION", "XYZ", "XZY", "YXZ", "YZX", "ZXY", "ZYX"}:
            raise ValueError(f'Invalid idle loop rotation mode for "{name}": {mode}')
        bone.rotation_mode = mode


def rotation_delta(first, second):
    delta = (second @ first.conjugated()).normalized()
    return -delta if delta.w < 0 else delta


def crossfade_spans(take_first, take_last, start, end, width):
    """Split a crossfade of up to 2 * width frames around the seam by the take context on each side.

    The span before the seam needs take frames before ``start`` (pre-roll); the span after the seam needs frames
    after ``end`` (post-roll). A side without enough context hands its share to the other side.
    """
    pre_roll, post_roll = start - take_first, take_last - end
    before = min(width, pre_roll)
    after = min(2 * width - before, post_roll)
    before = min(2 * width - after, pre_roll)
    # Keep at least one untouched interior sample between the two crossfade regions.
    while before + after > end - start - 2:
        if before >= after:
            before -= 1
        else:
            after -= 1
    return before, after


def smoothstep(value):
    value = min(1.0, max(0.0, value))
    return value * value * (3.0 - 2.0 * value)


def loop_channel(take, take_first, start, end, before, after, *, rotation):
    """Close one channel over ``start..end`` with a crossfade between the take and its one-period shift.

    On the unrolled timeline the loop plays the take ``s(t)`` before the seam and the next period ``s(t - L)``
    after it. Across ``[end - before, end + after]`` the output blends the two streams with a smoothstep, so
    both sides of the wrap use the take's own motion and the result is velocity-continuous. Without any take
    context, the closing gap is instead distributed linearly across the whole loop.
    """
    blend = Quaternion.slerp if rotation else Vector.lerp
    period = end - start

    def sample(frame):
        return take[frame - take_first]

    looped = [sample(frame).copy() for frame in range(start, end + 1)]
    if before + after == 0:
        offset = rotation_delta(sample(end), sample(start)) if rotation else sample(start) - sample(end)
        for index, value in enumerate(looped):
            share = index / period
            looped[index] = (Quaternion().slerp(offset, share) @ value if rotation else value + offset * share)
        looped[-1] = sample(start).copy()
        return looped

    def unrolled(time):
        # crossfade_spans keeps time within the take and time - period at or after its first frame.
        weight = smoothstep((time - (end - before)) / (before + after))
        return blend(sample(time), sample(time - period), weight)

    for frame in range(end - before, end + 1):
        looped[frame - start] = unrolled(frame)
    for frame in range(start, start + after + 1):
        looped[frame - start] = unrolled(frame + period)
    looped[-1] = looped[0].copy()
    return looped


def read_channels(rig, action):
    bag = action_get_channelbag_for_slot(action, rig.animation_data.action_slot)
    if bag is None or len(action.layers) != 1 or len(action.layers[0].strips) != 1:
        raise ValueError("Expected one keyframe layer for the generated SOMA Action.")
    supported = {}
    for bone in rig.pose.bones:
        if bone.name.endswith(("_RET", "_LOOK")):
            continue
        rotation = "rotation_quaternion" if bone.rotation_mode == "QUATERNION" else "rotation_euler"
        properties = ["location", "scale"]
        if bone.rotation_mode != "AXIS_ANGLE":
            properties.append(rotation)
        for prop in properties:
            supported[bone.path_from_id(prop)] = bone, prop
    paths = {curve.data_path for curve in bag.fcurves}
    if not paths or paths - supported.keys():
        raise ValueError(f"Expected SOMA pose channels only; unsupported channels: {sorted(paths - supported.keys())}.")
    return {path: supported[path] for path in sorted(paths)}


def measure(rig, names):
    evaluated = rig.evaluated_get(bpy.context.evaluated_depsgraph_get())
    return {name: evaluated.matrix_world @ evaluated.pose.bones[name].head for name in names}


def write_action(rig, name, start, end, channels, samples):
    action = bpy.data.actions.new(name)
    action.use_fake_user = True
    action.use_frame_range = True
    action.frame_start, action.frame_end = start, end
    action.use_cyclic = True  # Intent metadata; the sampled endpoints actually close the cycle.
    slot = action.slots.new(rig.id_type, rig.name)
    bag = action_ensure_channelbag_for_slot(action, slot)
    modes = {}
    for path, values in samples.items():
        bone, prop = channels[path]
        if prop.startswith("rotation"):
            modes[bone.name] = bone.rotation_mode
            coordinates = []
            for rotation in values:
                if prop == "rotation_euler":
                    value = (rotation.to_euler(bone.rotation_mode, coordinates[-1]) if coordinates
                             else rotation.to_euler(bone.rotation_mode))
                else:
                    value = rotation.copy()
                    if coordinates:
                        value.make_compatible(coordinates[-1])
                coordinates.append(value)
            values = coordinates
        for axis in range(len(values[0])):
            curve = bag.fcurves.new(path, index=axis, group_name=bone.name)
            curve.keyframe_points.add(len(values))
            curve.keyframe_points.foreach_set("co", [
                number for i, value in enumerate(values) for number in (start + i, value[axis])
            ])
            for key in curve.keyframe_points:
                key.interpolation = "LINEAR"
            curve.update()
    action[ROTATION_MODES] = modes
    rig.animation_data.action = action
    rig.animation_data.action_slot = slot
    return action


def seam_cost(joints, take_first, start, end, before, after):
    """Mean joint distance the crossfade must absorb per frame between the take and its one-period shift."""
    period = end - start
    times = range(end - before, end + after + 1)
    if not before + after:
        times = (end,)
    total = 0.0
    for time in times:
        current, shifted = joints[time - take_first], joints[time - period - take_first]
        total += sum((current[bone] - shifted[bone]).length for bone in current) / len(current)
    # A longer crossfade spreads the same mismatch over more frames, so it is cheaper.
    return total / len(times) / len(times)


def choose_range(joints, take_first, take_last, start, end, width, search):
    """Return the lowest-cost range with each end within ``search`` frames of the requested one."""
    best = None
    for candidate_start in range(max(take_first, start - search), start + search + 1):
        for candidate_end in range(end - search, min(take_last, end + search) + 1):
            if candidate_end - candidate_start < 2 * width + 3:
                continue
            spans = crossfade_spans(take_first, take_last, candidate_start, candidate_end, width)
            cost = seam_cost(joints, take_first, candidate_start, candidate_end, *spans)
            key = (cost, abs(candidate_start - start) + abs(candidate_end - end))
            if best is None or key < best[0]:
                best = key, candidate_start, candidate_end, spans
    if best is None:
        raise ValueError("The range is too short for the crossfade window.")
    return best[1], best[2], best[3]


def largest_step(rows):
    return max(max((row[bone] - previous[bone]).length for bone in row) for previous, row in zip(rows, rows[1:]))


def prepare_idle_loop(action_name, name, start, end, width, search=0):
    """Write a loop Action closing ``start..end`` and return a summary of the seam treatment."""
    scene = bpy.context.scene
    rig = scene.objects.get(SOURCE_ARMATURE_NAME)
    source = bpy.data.actions.get(action_name)
    if rig is None or rig.type != "ARMATURE" or source is None:
        raise ValueError(f'Expected a "{SOURCE_ARMATURE_NAME}" armature and Action "{action_name}".')
    if not name or bpy.data.actions.get(name) is not None:
        raise ValueError("Choose a new, non-empty loop Action name.")
    if width < 3 or search < 0:
        raise ValueError("The crossfade window needs at least three frames per side and the search must be >= 0.")
    take_first, take_last = (round(value) for value in source.frame_range)
    if not take_first <= start < end <= take_last:
        raise ValueError(f"Selected frames {start}..{end} are outside the Action range {take_first}..{take_last}.")
    if end - start < 2 * width + 3:
        raise ValueError("The range needs two crossfade windows and three untouched frames.")
    names = (*LANDMARKS, "Root") if rig.pose.bones.get("Root") else LANDMARKS
    if any(rig.pose.bones.get(bone) is None for bone in names):
        raise ValueError("Expected the SOMA hips, feet and toe landmarks.")
    data = rig.animation_data_create()
    data.action = source
    bind_action_slot(data, source)
    apply_rotation_modes(rig, source)
    data.use_nla = False
    channels = read_channels(rig, source)
    joint_names = [bone.name for bone in rig.pose.bones if not bone.name.endswith(("_RET", "_LOOK"))]
    take = {path: [] for path in channels}
    joints = []
    for frame in range(take_first, take_last + 1):
        scene.frame_set(frame)
        joints.append(measure(rig, joint_names))
        for path, (bone, prop) in channels.items():
            value = getattr(bone, prop)
            take[path].append(value.to_quaternion() if prop == "rotation_euler" else value.copy())

    start, end, (before, after) = choose_range(joints, take_first, take_last, start, end, width, search)
    used = joints[start - before - take_first:end + after + 1 - take_first]
    if "Root" in names and max((row["Root"] - used[0]["Root"]).length for row in used) > MAX_TRANSLATION:
        raise ValueError("The selected range has root travel. Choose an in-place idle segment.")

    samples = {}
    for path, (bone, prop) in channels.items():
        rotation = prop.startswith("rotation")
        original = take[path][start - take_first:end + 1 - take_first]
        looped = loop_channel(take[path], take_first, start, end, before, after, rotation=rotation)
        if rotation:
            largest = max(rotation_delta(a, b).angle for a, b in zip(original, looped, strict=True))
            limit = MAX_ROTATION
        else:
            largest = max((b - a).length for a, b in zip(original, looped, strict=True))
            limit = 0.01 if prop == "scale" else MAX_TRANSLATION
        if largest > limit:
            raise ValueError(f'Seam needs too much {prop} correction on "{bone.name}" ({largest:.3f} > {limit:.3f}).')
        samples[path] = looped

    action = write_action(rig, name, start, end, channels, samples)
    looped_joints = []
    for frame in range(start, end + 1):
        scene.frame_set(frame)
        looped_joints.append(measure(rig, joint_names))
        original = joints[frame - take_first]
        if max((looped_joints[-1][bone] - original[bone]).length for bone in FEET) > MAX_FOOT_CORRECTION:
            raise ValueError(f"Seam crossfade displaces a foot or toe by more than 2 cm at frame {frame}.")
    # The last key is a conceptual duplicate used by the Godot exporter. Blender's
    # inclusive playback range ends on the last unique sample.
    source.use_fake_user = True
    scene.frame_start, scene.frame_end = start, end - 1
    scene.frame_set(start)
    wrapped = looped_joints[-3:-1] + looped_joints[:3]  # The duplicate closing key equals the opening.
    return {
        "action": action.name,
        "frame_start": start,
        "frame_end": end,
        "crossfade_before": before,
        "crossfade_after": after,
        "seam_gap_m": max((joints[end - take_first][bone] - joints[start - take_first][bone]).length
                          for bone in joint_names),
        "largest_step_m": largest_step(looped_joints + looped_joints[1:2]),
        "take_largest_step_m": largest_step(joints),
        "wrap_largest_step_m": largest_step(wrapped),
    }
