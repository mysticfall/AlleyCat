"""Importing Kimodo BVH motion onto an existing SOMA rig.

Kimodo writes BVH files in the standard SOMA T-pose. Blender's own BVH importer reads them onto a temporary
armature with the same settings Kimodo Bridge uses; the resulting Action then moves to the target rig, whose
bones take the BVH's native rotation orders, and the temporary armature is removed. Nothing here depends on the
Kimodo Bridge add-on.
"""
from __future__ import annotations

from pathlib import Path

import addon_utils
import bpy

BVH_ADDON = "io_anim_bvh"


class MotionError(RuntimeError):
    pass


def _ensure_importer() -> None:
    if not hasattr(bpy.types, "IMPORT_ANIM_OT_bvh"):
        addon_utils.enable(BVH_ADDON, default_set=False)
    if not hasattr(bpy.types, "IMPORT_ANIM_OT_bvh"):
        raise MotionError("Blender's BVH importer is unavailable")


def assign(obj: bpy.types.Object, action: bpy.types.Action | None) -> None:
    """Assign an Action and its first slot to an object."""
    data = obj.animation_data or obj.animation_data_create()
    data.action = action
    if action is not None and len(action.slots) and data.action_slot is None:
        data.action_slot = action.slots[0]


def rotation_modes(rig: bpy.types.Object) -> dict[str, str]:
    return {bone.name: bone.rotation_mode for bone in rig.pose.bones}


def apply_rotation_modes(rig: bpy.types.Object, modes: dict[str, str]) -> None:
    for bone in rig.pose.bones:
        mode = modes.get(bone.name)
        if mode is not None and bone.rotation_mode != mode:
            bone.rotation_mode = mode


def import_bvh(path: Path, name: str, target: bpy.types.Object | None = None) -> tuple[bpy.types.Action, dict[str, str]]:
    """Import a BVH file as an Action named ``name``; returns it with the BVH's rotation order per bone.

    When ``target`` is given, the target takes those rotation orders and the Action. The scene's frame rate and
    the existing objects are left untouched.
    """
    path = Path(path)
    if not path.is_file():
        raise MotionError(f"BVH file not found: {path}")
    _ensure_importer()
    scene = bpy.context.scene
    before = set(bpy.data.objects)
    actions_before = set(bpy.data.actions)
    frame_start, frame_end = scene.frame_start, scene.frame_end
    result = bpy.ops.import_anim.bvh(
        filepath=str(path), axis_forward="-Z", axis_up="Y", target="ARMATURE", global_scale=0.01,
        frame_start=1, use_fps_scale=False, update_scene_fps=False, update_scene_duration=False,
        use_cyclic=False, rotate_mode="NATIVE")
    scene.frame_start, scene.frame_end = frame_start, frame_end
    created = [obj for obj in bpy.data.objects if obj not in before]
    try:
        if "FINISHED" not in result:
            raise MotionError(f"Blender could not import {path}")
        armature = next((obj for obj in created if obj.type == "ARMATURE"), None)
        if armature is None or armature.animation_data is None or armature.animation_data.action is None:
            raise MotionError(f"{path} produced no animated armature")
        action = armature.animation_data.action
        modes = rotation_modes(armature)
        armature.animation_data.action = None
    finally:
        for obj in created:
            data = obj.data
            bpy.data.objects.remove(obj)
            if isinstance(data, bpy.types.Armature) and data.users == 0:
                bpy.data.armatures.remove(data)
    for stray in [item for item in bpy.data.actions if item not in actions_before and item != action]:
        bpy.data.actions.remove(stray)
    action.name = name
    action.use_fake_user = True
    if target is not None:
        apply_rotation_modes(target, modes)
        assign(target, action)
    return action, modes
