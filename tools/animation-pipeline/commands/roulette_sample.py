"""Import one generated Kimodo BVH into a calibrated setup, save it and render its preview video.

Run inside Blender with a calibrated ``kimodo_retarget_setup.blend`` opened; ``role_roulette.py`` drives it:

    blender --background --factory-startup SETUP.blend --python-exit-code 1 --python roulette_sample.py -- \
        --bvh SAMPLE.bvh --action NAME --source OUT.blend --video OUT.mp4 --label TEXT [--view front|side]

The BVH is imported through the Kimodo Bridge onto the setup's reusable ``Kimodo_Source`` rig, exactly as
interactive generation does, so the saved blend is a ready authoring source. The preview hides every armature,
follows the character's pelvis and looks at it from the front or side of the character's opening facing, so a
backward walk or a turn is framed the same way as a forward walk.
"""
from __future__ import annotations

import argparse
import sys
from pathlib import Path

import addon_utils
import bpy
from mathutils import Vector

SOURCE_RIG = "Kimodo_Source"


def import_take(bvh: Path, action_name: str):
    addon_utils.enable("kimodo_blender_bridge")
    source = bpy.data.objects[SOURCE_RIG]
    if bpy.ops.kimodo.import_bvh("EXEC_DEFAULT", filepath=str(bvh)) != {"FINISHED"}:
        raise RuntimeError(f"Kimodo Bridge could not import {bvh}.")
    armatures = [o for o in bpy.data.objects if o.type == "ARMATURE"]
    targets = [o for o in armatures if o is not source]
    if len(targets) != 1:
        raise RuntimeError(f"Expected the source rig and one character rig; found {[o.name for o in armatures]}.")
    action = source.animation_data.action
    action.name = action_name
    scene = bpy.context.scene
    scene.frame_start, scene.frame_end = int(action.frame_range.x), int(action.frame_range.y)
    scene.frame_set(scene.frame_start)
    for other in list(bpy.data.actions):
        if other != action and other.users == 0:
            bpy.data.actions.remove(other)
    return targets[0]


def save(output: Path) -> None:
    bpy.context.preferences.filepaths.save_version = 0
    output.parent.mkdir(parents=True, exist_ok=True)
    if bpy.ops.wm.save_as_mainfile(filepath=str(output), compress=True) != {"FINISHED"}:
        raise RuntimeError(f"Blender could not save {output}.")


def render(rig, video: Path, label: str, view: str) -> None:
    scene = bpy.context.scene
    scene.render.engine = "BLENDER_WORKBENCH"
    scene.display.shading.light = "STUDIO"
    scene.display.shading.color_type = "MATERIAL"
    scene.display.shading.show_shadows = True
    scene.render.resolution_x, scene.render.resolution_y = 640, 720
    for o in scene.objects:
        if o.type == "ARMATURE":
            o.hide_render = True

    bpy.ops.mesh.primitive_plane_add(size=60)
    floor = bpy.data.materials.new("Floor")
    floor.diffuse_color = (0.55, 0.55, 0.52, 1)
    bpy.context.active_object.data.materials.append(floor)

    scene.frame_set(scene.frame_start)
    # The MakeHuman pelvis bone's Z axis points to the character's front.
    facing = (rig.matrix_world.to_3x3() @ rig.pose.bones["pelvis"].matrix.to_3x3()).col[2]
    facing = Vector((facing.x, facing.y, 0))
    facing = facing.normalized() if facing.length > 1e-6 else Vector((0, -1, 0))
    side = Vector((facing.y, -facing.x, 0))

    track = bpy.data.objects.new("Track", None)
    scene.collection.objects.link(track)
    follow = track.constraints.new("COPY_LOCATION")
    follow.target, follow.subtarget, follow.use_z = rig, "pelvis", False
    camera = bpy.data.objects.new("Preview", bpy.data.cameras.new("Preview"))
    camera.data.lens = 50
    scene.collection.objects.link(camera)
    camera.parent = track
    camera.location = (facing if view == "front" else side) * 4.2 + Vector((0, 0, 0.95))
    aim = bpy.data.objects.new("Aim", None)
    scene.collection.objects.link(aim)
    aim.parent, aim.location = track, (0, 0, 0.95)
    look = camera.constraints.new("TRACK_TO")
    look.target, look.track_axis, look.up_axis = aim, "TRACK_NEGATIVE_Z", "UP_Y"
    scene.camera = camera

    # A vertical pole beside the character makes lean readable.
    bpy.ops.mesh.primitive_cylinder_add(radius=0.004, depth=1.9)
    pole = bpy.context.active_object
    pole.parent = track
    pole.location = -(side if view == "front" else facing) * 0.6 + Vector((0, 0, 0.95))
    red = bpy.data.materials.new("Pole")
    red.diffuse_color = (0.8, 0.15, 0.1, 1)
    pole.data.materials.append(red)

    stamp = scene.render
    stamp.use_stamp = True
    stamp.use_stamp_frame = stamp.use_stamp_note = True
    for flag in ("date", "time", "render_time", "filename", "camera", "scene", "lens"):
        setattr(stamp, f"use_stamp_{flag}", False)
    stamp.stamp_note_text = label
    stamp.stamp_font_size = 22

    settings = scene.render.image_settings
    if hasattr(settings, "media_type"):
        settings.media_type = "VIDEO"
    settings.file_format = "FFMPEG"
    scene.render.ffmpeg.format = "MPEG4"
    scene.render.ffmpeg.codec = "H264"
    scene.render.ffmpeg.constant_rate_factor = "HIGH"
    video.parent.mkdir(parents=True, exist_ok=True)
    scene.render.filepath = str(video)
    scene.frame_set(scene.frame_start)
    bpy.ops.render.render(animation=True)


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--bvh", type=Path, required=True)
    parser.add_argument("--action", required=True)
    parser.add_argument("--source", type=Path, required=True, help="Authoring blend to save")
    parser.add_argument("--video", type=Path, required=True)
    parser.add_argument("--label", required=True)
    parser.add_argument("--view", choices=("front", "side"), default="front")
    args = parser.parse_args(sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else [])
    try:
        rig = import_take(args.bvh.resolve(), args.action)
        # Save before rendering so the source holds no preview camera, floor or pole.
        save(args.source.resolve())
        render(rig, args.video.resolve(), args.label, args.view)
    except (KeyError, RuntimeError) as error:
        print(f"ROULETTE_SAMPLE_ERROR: {error}", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
