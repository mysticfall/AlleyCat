"""Render a preview video of one generated sample on a calibrated character setup.

Runs inside a background Blender that opened a calibrated setup (``kimodo_retarget_setup.blend``)::

    blender --background --factory-startup SETUP --python-exit-code 1 --python render_sample.py -- \
        --bvh SAMPLE.bvh --video OUT.mp4 --label "Sample 03" [--view front|side]

The sample moves onto the setup's ``Kimodo_Source`` rig, which drives the character through the setup's own
calibration. The camera follows the pelvis at a fixed distance, framed from the character's opening facing (or
from its side), with a vertical pole beside the path as a lean reference. The setup file is never saved.
"""
from __future__ import annotations

import argparse
import sys
from pathlib import Path

import bpy
from mathutils import Vector

TOOL_ROOT = Path(__file__).resolve().parents[2]
if str(TOOL_ROOT) not in sys.path:
    sys.path.insert(0, str(TOOL_ROOT))

from animation_authoring.blender import motion  # noqa: E402

SOURCE_RIG = "Kimodo_Source"
PELVIS = "pelvis"
# Previews only screen out obviously bad samples before closer inspection in Blender, so they render small and at
# half the frame rate; the grid scales each tile to 320x360.
RESOLUTION = (240, 270)
FRAME_STEP = 2
DISTANCE = 4.2
HEIGHT = 0.95


def _arguments() -> argparse.Namespace:
    parser = argparse.ArgumentParser(prog="render_sample.py")
    parser.add_argument("--bvh", required=True, type=Path)
    parser.add_argument("--video", required=True, type=Path)
    parser.add_argument("--label", default="")
    parser.add_argument("--view", choices=("front", "side"), default="front")
    argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
    return parser.parse_args(argv)


def _character(source: bpy.types.Object) -> bpy.types.Object:
    for obj in bpy.context.scene.objects:
        if obj.type == "ARMATURE" and obj is not source and PELVIS in obj.pose.bones:
            return obj
    raise motion.MotionError("The setup has no character armature with a pelvis bone")


def _material(name: str, colour: tuple[float, float, float, float]) -> bpy.types.Material:
    material = bpy.data.materials.new(name)
    material.diffuse_color = colour
    return material


def _empty(name: str, location: Vector | tuple[float, float, float] = (0, 0, 0)) -> bpy.types.Object:
    obj = bpy.data.objects.new(name, None)
    obj.location = location
    bpy.context.scene.collection.objects.link(obj)
    return obj


def render(arguments: argparse.Namespace) -> None:
    scene = bpy.context.scene
    source = bpy.data.objects.get(SOURCE_RIG)
    if source is None or source.type != "ARMATURE":
        raise motion.MotionError(f"The setup has no {SOURCE_RIG} armature")
    character = _character(source)
    action, _ = motion.import_bvh(arguments.bvh, "sample", source)
    start, end = (int(round(value)) for value in action.frame_range)
    scene.frame_start, scene.frame_end = start, end
    scene.frame_set(start)

    for obj in scene.objects:
        if obj.type == "ARMATURE":
            obj.hide_render = True
        # Subdivision is invisible at tile size but re-evaluated every frame; it dominated the render time.
        for modifier in obj.modifiers:
            if modifier.type == "SUBSURF":
                modifier.show_render = False

    bpy.ops.mesh.primitive_plane_add(size=60, location=(0, 0, 0))
    floor = bpy.context.active_object
    floor.data.materials.append(_material("Floor", (0.55, 0.55, 0.55, 1)))

    pelvis = character.matrix_world @ character.pose.bones[PELVIS].matrix
    facing = Vector((pelvis.col[2][0], pelvis.col[2][1], 0))
    facing = facing.normalized() if facing.length > 1e-4 else Vector((0, -1, 0))
    side = Vector((facing.y, -facing.x, 0))
    direction = facing if arguments.view == "front" else side

    track = _empty("Track")
    follow = track.constraints.new("COPY_LOCATION")
    follow.target, follow.subtarget, follow.use_z = character, PELVIS, False
    aim = _empty("Aim", (0, 0, HEIGHT))
    aim.parent = track

    camera = bpy.data.objects.new("Camera", bpy.data.cameras.new("Camera"))
    camera.data.lens = 50
    scene.collection.objects.link(camera)
    camera.parent = track
    camera.location = direction * DISTANCE + Vector((0, 0, HEIGHT))
    look = camera.constraints.new("TRACK_TO")
    look.target, look.track_axis, look.up_axis = aim, "TRACK_NEGATIVE_Z", "UP_Y"
    scene.camera = camera

    bpy.ops.mesh.primitive_cylinder_add(radius=0.004, depth=1.9, location=-side * 0.6 + Vector((0, 0, HEIGHT)))
    pole = bpy.context.active_object
    pole.data.materials.append(_material("Pole", (0.8, 0.05, 0.05, 1)))

    scene.render.engine = "BLENDER_WORKBENCH"
    scene.display.shading.light = "STUDIO"
    scene.display.shading.color_type = "MATERIAL"
    scene.display.shading.show_shadows = True
    scene.render.resolution_x, scene.render.resolution_y = RESOLUTION
    # Skipping frames keeps the playback speed only if the video's frame rate drops by the same factor.
    scene.frame_step = FRAME_STEP
    scene.render.fps = max(1, round(scene.render.fps / FRAME_STEP))
    scene.render.resolution_percentage = 100
    scene.render.use_stamp = True
    for option in ("date", "time", "render_time", "frame_range", "memory", "hostname", "camera", "lens",
                   "scene", "marker", "filename", "sequencer_strip", "peak_memory"):
        attribute = f"use_stamp_{option}"
        if hasattr(scene.render, attribute):
            setattr(scene.render, attribute, False)
    scene.render.use_stamp_frame = True
    scene.render.use_stamp_note = bool(arguments.label)
    scene.render.stamp_note_text = arguments.label
    scene.render.stamp_font_size = 14

    settings = scene.render.image_settings
    if hasattr(settings, "media_type"):
        settings.media_type = "VIDEO"
    settings.file_format = "FFMPEG"
    scene.render.ffmpeg.format = "MPEG4"
    scene.render.ffmpeg.codec = "H264"
    scene.render.ffmpeg.constant_rate_factor = "HIGH"
    arguments.video.parent.mkdir(parents=True, exist_ok=True)
    scene.render.filepath = str(arguments.video)
    bpy.ops.render.render(animation=True)


def main() -> None:
    arguments = _arguments()
    try:
        render(arguments)
    except Exception as error:  # Reported to the run log; the exit code fails the run.
        print(f"RENDER_SAMPLE_ERROR: {error}", file=sys.stderr)
        sys.exit(1)
    if not arguments.video.is_file():
        print(f"RENDER_SAMPLE_ERROR: Blender did not write {arguments.video}", file=sys.stderr)
        sys.exit(1)


if __name__ == "__main__":
    main()
