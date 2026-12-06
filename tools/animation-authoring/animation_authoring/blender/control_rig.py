"""The IK control rig for posing SOMA, and capturing its poses as full-body constraints.

The control rig is a Rigify rig generated from a human metarig fitted to the canonical SOMA skeleton. It lives only
in the session and in the owner's workspace file (``game/temp/animation-authoring/<owner>/pose/control_rig.blend``),
never in the project: it drives a workspace copy of the project's ``Kimodo_Source``, and the reference bodies follow
that copy, so the project rig never receives a constraint or driver.

How the copy follows the rig: for every mapped SOMA joint the rig holds a ``SOMA-<joint>`` helper bone with the
joint's exact rest transform, parented to the Rigify ``ORG`` bone that moves like the joint. The copy's joint copies
its helper's world rotation (and, for Hips, its world location), so the copy's rotation from rest is the ``ORG``
bone's rotation from rest. Calibration helpers (``_RET``, ``_LOOK``) are never driven. Unmapped joints (eyes, jaw,
end sites) keep their rest pose relative to their parent.
"""
from __future__ import annotations

import importlib
import json
from pathlib import Path

import addon_utils
import bpy
from mathutils import Vector

from ..core import generation
from ..core import pose_constraints as poses
from . import workspace

RIG_NAME = "Animation Control Rig"
SOURCE_NAME = "Kimodo_Source Pose"
COLLECTION = "Animation Control Rig"
TAG = "animation_authoring_control_rig"
UI_TEXT = "animation_authoring_rig_ui"
HELPER_PREFIX = "SOMA-"
PREVIEW_CONSTRAINT = "Animation Control Rig"
POSES_DATA = Path("assets/animations/motionbricks/poses.json")
ELBOW_BEND = 0.002
"""Metres the metarig's elbows sit behind SOMA's straight T-pose arms, so Rigify finds each arm's bend plane.

Rigify cannot solve a straight arm chain. SOMA copies the rig's rotations onto its straight arm, so a bent elbow
moves SOMA's wrist off the IK target by up to twice this distance; 2 mm keeps that within a few millimetres."""


class ControlRigError(RuntimeError):
    pass


def _metarig_map() -> dict[str, str]:
    """Rigify human metarig bone to the SOMA joint it moves."""
    mapping = {"spine": "Hips", "spine.001": "Spine1", "spine.002": "Spine2", "spine.003": "Chest",
               "spine.004": "Neck1", "spine.005": "Neck2", "spine.006": "Head"}
    for side, soma in (("L", "Left"), ("R", "Right")):
        mapping.update({f"shoulder.{side}": f"{soma}Shoulder", f"upper_arm.{side}": f"{soma}Arm",
                        f"forearm.{side}": f"{soma}ForeArm", f"hand.{side}": f"{soma}Hand",
                        f"thigh.{side}": f"{soma}Leg", f"shin.{side}": f"{soma}Shin",
                        f"foot.{side}": f"{soma}Foot", f"toe.{side}": f"{soma}ToeBase"})
        for index in range(1, 4):
            mapping[f"thumb.0{index}.{side}"] = f"{soma}HandThumb{index}"
        # SOMA's first finger joints are the metacarpals, which Rigify calls palm bones.
        for palm, (rigify, finger) in enumerate((("f_index", "Index"), ("f_middle", "Middle"),
                                                 ("f_ring", "Ring"), ("f_pinky", "Pinky")), start=1):
            mapping[f"palm.0{palm}.{side}"] = f"{soma}Hand{finger}1"
            for index in range(1, 4):
                mapping[f"{rigify}.0{index}.{side}"] = f"{soma}Hand{finger}{index + 1}"
    return mapping


METARIG_MAP = _metarig_map()


# --- Canonical skeleton ----------------------------------------------------------------------------------------------


def canonical_skeleton(game_root: Path) -> tuple[list[str], list[int]]:
    """Kimodo's 77 SOMA joint names and parent indices, in Kimodo's order, from the published rig data."""
    path = Path(game_root) / POSES_DATA
    if not path.is_file():
        raise ControlRigError(f"Canonical SOMA rig data not found: {path}")
    data = json.loads(path.read_text(encoding="utf-8"))
    names, parents = data.get("names"), data.get("parents")
    if not isinstance(names, list) or len(names) != poses.JOINTS or len(parents or []) != poses.JOINTS:
        raise ControlRigError(f"{path} does not describe the {poses.JOINTS}-joint SOMA skeleton")
    return names, parents


# --- Session objects -------------------------------------------------------------------------------------------------


def control_rig() -> bpy.types.Object | None:
    return next((obj for obj in bpy.data.objects if obj.get(TAG) == "rig"), None)


def source_copy() -> bpy.types.Object | None:
    return next((obj for obj in bpy.data.objects if obj.get(TAG) == "source"), None)


def is_shown() -> bool:
    return control_rig() is not None


def _collection() -> bpy.types.Collection:
    collection = next((c for c in bpy.data.collections if c.get(TAG) == "collection"), None)
    if collection is None:
        collection = bpy.data.collections.new(COLLECTION)
        collection[TAG] = "collection"
    scene = workspace.workspace_scene()
    if collection.name not in scene.collection.children:
        scene.collection.children.link(collection)
    return collection


def rig_file(game_root: Path, owner: str) -> Path:
    return poses.rig_path(generation.workspace_root(game_root, owner))


def poses_file(game_root: Path, owner: str) -> Path:
    return poses.poses_path(generation.workspace_root(game_root, owner))


# --- Showing and hiding ----------------------------------------------------------------------------------------------


def show(game_root: Path, owner: str) -> bpy.types.Object:
    """Load the owner's control rig from its workspace file, or generate one, and let it pose the reference bodies."""
    project = workspace.project_rig()
    if project is None:
        raise ControlRigError("No project is open")
    rig = control_rig()
    if rig is None:
        _enable_rigify()
        path = rig_file(game_root, owner)
        if path.is_file():
            rig = _load(path)
            _collection().objects.link(rig)
            _register_ui(rig)
        else:
            rig = _generate(project)
            _collection().objects.link(rig)
            save(game_root, owner)
    copy = source_copy() or _make_copy(project, rig)
    _drive_previews(copy)
    scene = workspace.workspace_scene()
    scene.frame_start = 0
    scene.use_preview_range = False
    view_layer = scene.view_layers[0]
    view_layer.update()
    copy.hide_set(True, view_layer=view_layer)
    view_layer.objects.active = rig
    rig.select_set(True, view_layer=view_layer)
    return rig


def hide(game_root: Path, owner: str, discard: bool = False) -> None:
    """Remove the control rig, its SOMA copy and their effects from the session.

    The rig and its keys are first written to the owner's workspace file, or that file is deleted with ``discard``.
    """
    rig = control_rig()
    if rig is not None:
        if discard:
            rig_file(game_root, owner).unlink(missing_ok=True)
        else:
            save(game_root, owner)
    remove_from_session()


def remove_from_session() -> None:
    for body in ("female", "male"):
        preview = workspace.preview_rig(body)
        if preview is None:
            continue
        for bone in preview.pose.bones:
            for constraint in [c for c in bone.constraints if c.name.startswith(PREVIEW_CONSTRAINT)]:
                bone.constraints.remove(constraint)
    rig = control_rig()
    shapes = set()
    text = None
    if rig is not None:
        shapes = {bone.custom_shape for bone in rig.pose.bones if bone.custom_shape is not None}
        text = rig.get(UI_TEXT)
        action = rig.animation_data.action if rig.animation_data else None
        _remove_object(rig)
        if action is not None and action.users == 0:
            bpy.data.actions.remove(action)
    copy = source_copy()
    if copy is not None:
        _remove_object(copy)
    for shape in shapes:
        if shape.name in bpy.data.objects and shape.users <= len(shape.users_collection):
            _remove_object(shape)
    for collection in [c for c in bpy.data.collections if c.get(TAG) in ("collection", "widgets")]:
        if not collection.all_objects:
            bpy.data.collections.remove(collection)
    if isinstance(text, bpy.types.Text) and text.name in bpy.data.texts:
        bpy.data.texts.remove(text)


def _remove_object(obj: bpy.types.Object) -> None:
    data = obj.data
    bpy.data.objects.remove(obj)
    if data is None or data.users:
        return
    if isinstance(data, bpy.types.Armature):
        bpy.data.armatures.remove(data)
    elif isinstance(data, bpy.types.Mesh):
        bpy.data.meshes.remove(data)


def save(game_root: Path, owner: str) -> Path:
    """Write the control rig and its keys to the owner's workspace file."""
    rig = control_rig()
    if rig is None:
        raise ControlRigError("The control rig is not shown")
    path = rig_file(game_root, owner)
    path.parent.mkdir(parents=True, exist_ok=True)
    staged = path.with_name(path.name + ".tmp")
    bpy.data.libraries.write(str(staged), {rig}, path_remap="NONE", fake_user=False, compress=True)
    staged.replace(path)
    return path


def _load(path: Path) -> bpy.types.Object:
    with bpy.data.libraries.load(str(path), link=False) as (data_from, data_to):
        if RIG_NAME not in data_from.objects:
            raise ControlRigError(f'{path} has no "{RIG_NAME}"; discard the control rig to rebuild it')
        data_to.objects = [RIG_NAME]
    rig = data_to.objects[0]
    rig[TAG] = "rig"
    return rig


def _enable_rigify() -> None:
    if not addon_utils.check("rigify")[1]:
        # Rigify reads its own preferences while registering, so it must be enabled as a preference add-on.
        addon_utils.enable("rigify", default_set=True)
    if not hasattr(bpy.ops.pose, "rigify_generate"):
        raise ControlRigError("The Rigify add-on is not available in this Blender")


def _register_ui(rig: bpy.types.Object) -> None:
    """Run the rig's Rigify UI script (IK/FK switches); Blender does not run scripts of appended data by itself."""
    text = rig.get(UI_TEXT)
    if not isinstance(text, bpy.types.Text) or bpy.app.background:
        return
    try:
        exec(compile(text.as_string(), text.name, "exec"), {"__name__": text.name})  # noqa: S102 - our rig's UI
    except Exception as error:  # noqa: BLE001 - the rig poses without its UI panel
        print(f"Animation authoring: the control rig UI did not register: {error}")


# --- Generating ------------------------------------------------------------------------------------------------------


def _generate(project: bpy.types.Object) -> bpy.types.Object:
    """Generate a Rigify rig over SOMA's rest pose, with a helper bone per mapped SOMA joint."""
    rest = {bone.name: (bone.head_local.copy(), bone.tail_local.copy(), bone.matrix_local.copy(), bone.length)
            for bone in project.data.bones}
    missing = sorted(name for name in [*METARIG_MAP.values(), "HeadEnd"] if name not in rest)
    if missing:
        raise ControlRigError(f"{project.name} lacks SOMA joints: {', '.join(missing[:4])}")
    texts, collections = set(bpy.data.texts), set(bpy.data.collections)
    # Rigify's generator follows the active object of the context's own view layer, so the build happens there, in
    # a temporary collection, with the previous active object and selection restored afterwards.
    scene, view_layer = bpy.context.scene, bpy.context.view_layer
    if bpy.context.mode != "OBJECT":
        bpy.ops.object.mode_set(mode="OBJECT")
    active, selected = view_layer.objects.active, list(bpy.context.selected_objects)
    for obj in selected:
        obj.select_set(False)
    build = bpy.data.collections.new("Animation Control Rig Build")
    scene.collection.children.link(build)
    metarig = rig = None
    try:
        metarig = bpy.data.objects.new("metarig", bpy.data.armatures.new("metarig"))
        build.objects.link(metarig)
        rig = bpy.data.objects.new(RIG_NAME, bpy.data.armatures.new(RIG_NAME))
        build.objects.link(rig)
        metarig.select_set(True)
        view_layer.objects.active = metarig
        importlib.import_module("rigify.metarigs.human").create(metarig)
        bpy.ops.object.mode_set(mode="OBJECT")
        metarig.data.rigify_target_rig = rig
        _fit_metarig(metarig, rest)
        view_layer.objects.active = metarig
        bpy.ops.pose.rigify_generate()
        rig = bpy.data.objects.get(RIG_NAME) or rig
        _add_helpers(rig, rest)
        for bone in rig.pose.bones:
            # Rigify lets IK chains shrink as well as stretch; SOMA joints are rigid, so lengths must not change.
            bone.ik_stretch = 0.0
            if "IK_Stretch" in bone:
                bone["IK_Stretch"] = 0.0
    except Exception:
        if rig is not None and rig.name in bpy.data.objects:
            _remove_object(rig)
        raise
    finally:
        if metarig is not None and metarig.name in bpy.data.objects:
            _remove_object(metarig)
        for collection in set(bpy.data.collections) - collections - {build}:
            collection[TAG] = "widgets"
            for parent in [scene.collection, *scene.collection.children_recursive]:
                if collection.name in parent.children:
                    parent.children.unlink(collection)
        if rig is not None and rig.name in bpy.data.objects:
            for collection in list(rig.users_collection):
                collection.objects.unlink(rig)
        bpy.data.collections.remove(build)
        for obj in selected:
            if obj.name in view_layer.objects:
                obj.select_set(True)
        view_layer.objects.active = active if active is not None and active.name in view_layer.objects else None
    for text in set(bpy.data.texts) - texts:
        rig[UI_TEXT] = text
    rig[TAG] = "rig"
    rig.matrix_world.identity()
    return rig


def _fit_metarig(metarig: bpy.types.Object, rest: dict) -> None:
    """Move the metarig's bones onto SOMA's joints, keeping each bone's roll relative to its direction."""
    bpy.ops.object.mode_set(mode="EDIT")
    bones = metarig.data.edit_bones
    for bone in [bone for bone in bones if bone.name not in METARIG_MAP and not bone.name.startswith("heel.02")]:
        bones.remove(bone)
    frames = {name: (bones[name].y_axis.copy(), bones[name].z_axis.copy()) for name in METARIG_MAP}
    connected = {bone.name: bone.use_connect for bone in bones}
    for bone in bones:
        bone.use_connect = False
    for name, joint in METARIG_MAP.items():
        head, tail = rest[joint][0], rest[joint][1]
        if joint == "Hips":
            tail = rest["Spine1"][0]
        elif joint == "Chest":
            tail = rest["Neck1"][0]
        elif joint == "Head":
            tail = rest["HeadEnd"][0]
        bones[name].head, bones[name].tail = head, tail
    for side, sign in (("L", 1.0), ("R", -1.0)):
        elbow = bones[f"forearm.{side}"].head + Vector((0.0, ELBOW_BEND, 0.0))
        bones[f"forearm.{side}"].head = elbow
        bones[f"upper_arm.{side}"].tail = elbow
        ankle = bones[f"foot.{side}"].head
        heel = bones[f"heel.02.{side}"]
        heel.head = Vector((ankle.x - 0.04 * sign, ankle.y + 0.04, 0.0))
        heel.tail = Vector((ankle.x + 0.04 * sign, ankle.y + 0.04, 0.0))
    for name, (direction, z_axis) in frames.items():
        bone = bones[name]
        bone.align_roll(direction.rotation_difference(bone.y_axis) @ z_axis)
    for bone in bones:
        if connected.get(bone.name) and bone.parent is not None and (bone.parent.tail - bone.head).length < 1e-5:
            bone.use_connect = True
    bpy.ops.object.mode_set(mode="OBJECT")


def _add_helpers(rig: bpy.types.Object, rest: dict) -> None:
    bpy.context.view_layer.objects.active = rig
    bpy.ops.object.mode_set(mode="EDIT")
    bones = rig.data.edit_bones
    for metarig_bone, joint in METARIG_MAP.items():
        parent = bones.get("ORG-" + metarig_bone)
        if parent is None:
            bpy.ops.object.mode_set(mode="OBJECT")
            raise ControlRigError(f"Rigify generated no ORG-{metarig_bone}")
        helper = bones.new(HELPER_PREFIX + joint)
        helper.length = rest[joint][3]
        helper.matrix = rest[joint][2]
        helper.parent = parent
        helper.use_deform = False
    bpy.ops.object.mode_set(mode="OBJECT")
    collection = rig.data.collections.new("SOMA Helpers")
    for joint in METARIG_MAP.values():
        collection.assign(rig.data.bones[HELPER_PREFIX + joint])
    collection.is_visible = False


# --- SOMA copy and previews ------------------------------------------------------------------------------------------


def _make_copy(project: bpy.types.Object, rig: bpy.types.Object) -> bpy.types.Object:
    copy = project.copy()
    copy.data = project.data.copy()
    copy.name = copy.data.name = SOURCE_NAME
    copy[TAG] = "source"
    copy.animation_data_clear()
    copy.data.animation_data_clear()
    for bone in copy.pose.bones:
        for constraint in list(bone.constraints):
            bone.constraints.remove(constraint)
        bone.matrix_basis.identity()
    for joint in METARIG_MAP.values():
        if workspace.is_helper_bone(joint):
            continue
        bone = copy.pose.bones[joint]
        rotation = bone.constraints.new("COPY_ROTATION")
        rotation.target, rotation.subtarget = rig, HELPER_PREFIX + joint
        if joint == "Hips":
            location = bone.constraints.new("COPY_LOCATION")
            location.target, location.subtarget = rig, HELPER_PREFIX + joint
    _collection().objects.link(copy)
    return copy


def _drive_previews(copy: bpy.types.Object) -> None:
    """Make each reference body's SOMA rig follow the copy's local pose, over any take assigned to it."""
    names = [bone.name for bone in copy.data.bones if not workspace.is_helper_bone(bone.name)]
    for body in ("female", "male"):
        preview = workspace.preview_rig(body)
        if preview is None:
            continue
        for name in names:
            bone = preview.pose.bones.get(name)
            if bone is None or any(c.name.startswith(PREVIEW_CONSTRAINT) for c in bone.constraints):
                continue
            constraint = bone.constraints.new("COPY_TRANSFORMS")
            constraint.name = PREVIEW_CONSTRAINT
            constraint.target, constraint.subtarget = copy, name
            constraint.owner_space = constraint.target_space = "LOCAL"


# --- Capturing -------------------------------------------------------------------------------------------------------


def capture(game_root: Path) -> poses.Pose:
    """The evaluated SOMA copy's pose at the workspace's current frame, which is the clip frame."""
    copy = source_copy()
    if copy is None:
        raise ControlRigError("Show the control rig first")
    scene = workspace.workspace_scene()
    frame = scene.frame_current
    if frame < 0:
        raise ControlRigError(f"Frame {frame} is before the clip; clip frames start at 0")
    names, parents = canonical_skeleton(game_root)
    view_layer = scene.view_layers[0]
    scene.frame_set(frame)
    evaluated = copy.evaluated_get(view_layer.depsgraph)
    world = copy.matrix_world.to_3x3()
    posed, rested = [], []
    for name in names:
        bone = evaluated.pose.bones.get(name)
        if bone is None:
            raise ControlRigError(f"{copy.name} has no SOMA joint {name}")
        posed.append([list(row) for row in world @ bone.matrix.to_3x3()])
        rested.append([list(row) for row in world @ copy.data.bones[name].matrix_local.to_3x3()])
    hips = evaluated.matrix_world @ evaluated.pose.bones["Hips"].head
    rotations, root = poses.canonical_pose(parents, posed, rested, list(hips))
    return poses.Pose(frame, rotations, root)


# --- Stored poses ----------------------------------------------------------------------------------------------------

_cache: dict[Path, tuple[int, poses.PoseSet]] = {}


def pose_set(game_root: Path, owner: str) -> poses.PoseSet:
    """The owner's stored poses (cached by file modification time; callers must not mutate the result)."""
    path = poses_file(game_root, owner)
    stamp = path.stat().st_mtime_ns if path.is_file() else -1
    cached = _cache.get(path)
    if cached is None or cached[0] != stamp:
        cached = (stamp, poses.load(path))
        _cache[path] = cached
    return cached[1]


def editable_pose_set(game_root: Path, owner: str) -> poses.PoseSet:
    return poses.load(poses_file(game_root, owner))


def store_pose_set(game_root: Path, owner: str, pose_set_: poses.PoseSet) -> None:
    path = poses_file(game_root, owner)
    poses.save(path, pose_set_)
    _cache.pop(path, None)
