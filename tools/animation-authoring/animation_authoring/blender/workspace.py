"""The tool-owned workspace scene and the project's Blender half.

The workspace scene holds the project rig (a clean SOMA ``Kimodo_Source`` with one Action per take) and read-only
library overrides of the calibrated female and male setups for preview. Only the separate project scene, which
contains nothing but the project rig, is ever written to an animation project's ``.blend``.
"""
from __future__ import annotations

from pathlib import Path

import bpy

from ..core import manifest as manifest_module

PROJECT_RIG = "Kimodo_Source"
PROJECT_SCENE = "Animation Project"
WORKSPACE_SCENE = "Animation Workspace"
SETUP_COLLECTION = "Collection"
SETUP_PATH = Path("assets/animations/authoring/reference/{body}/kimodo_retarget_setup.blend")
HELPER_SUFFIXES = ("_RET", "_LOOK")
PROJECT_TAG = "animation_authoring_project"
BODY_TAG = "animation_authoring_body"
FPS = 30


class WorkspaceError(RuntimeError):
    pass


def setup_path(game_root: Path, body: str) -> Path:
    return Path(game_root) / str(SETUP_PATH).format(body=body)


def is_helper_bone(name: str) -> bool:
    return name.endswith(HELPER_SUFFIXES)


# --- Scenes ----------------------------------------------------------------------------------------------------------


def workspace_scene(create: bool = True) -> bpy.types.Scene | None:
    scene = bpy.data.scenes.get(WORKSPACE_SCENE)
    if scene is None and create:
        scene = bpy.data.scenes.new(WORKSPACE_SCENE)
        scene.render.fps = FPS
        scene.render.fps_base = 1.0
    return scene


def activate(scene: bpy.types.Scene) -> None:
    window = bpy.context.window
    if window is not None:
        window.scene = scene


def project_scene() -> bpy.types.Scene | None:
    scene = bpy.data.scenes.get(PROJECT_SCENE)
    return scene if scene is not None and scene.get(PROJECT_TAG) else None


def project_rig() -> bpy.types.Object | None:
    scene = project_scene()
    if scene is None:
        return None
    return next((obj for obj in scene.collection.all_objects if obj.type == "ARMATURE"), None)


def take_actions() -> dict[str, bpy.types.Action]:
    return {action.name: action for action in bpy.data.actions
            if action.get(PROJECT_TAG) and manifest_module.take_id_of(action.name)}


# --- Project lifecycle -----------------------------------------------------------------------------------------------


def close_project() -> None:
    """Remove the open project's scene, rig and take Actions from the session."""
    for action in [action for action in bpy.data.actions if action.get(PROJECT_TAG)]:
        bpy.data.actions.remove(action)
    scene = project_scene()
    if scene is None:
        return
    for obj in list(scene.collection.all_objects):
        data = obj.data
        bpy.data.objects.remove(obj)
        if data is not None and data.users == 0:
            bpy.data.armatures.remove(data)
    for collection in list(scene.collection.children):
        bpy.data.collections.remove(collection)
    bpy.data.scenes.remove(scene)


def _new_project_scene(owner_key: str) -> bpy.types.Scene:
    scene = bpy.data.scenes.new(PROJECT_SCENE)
    scene[PROJECT_TAG] = owner_key
    scene.render.fps = FPS
    scene.render.fps_base = 1.0
    return scene


def new_project(game_root: Path, owner_key: str) -> bpy.types.Object:
    """Start an empty project whose rig is built from the canonical SOMA skeleton of the female setup."""
    close_project()
    scene = _new_project_scene(owner_key)
    rig = build_project_rig(setup_path(game_root, "female"), scene)
    _attach(scene)
    return rig


def open_project(blend: Path, owner_key: str) -> bpy.types.Object:
    """Load a project's scene and take Actions from its ``.blend``."""
    close_project()
    with bpy.data.libraries.load(str(blend), link=False) as (data_from, data_to):
        if PROJECT_SCENE not in data_from.scenes:
            raise WorkspaceError(f'{blend} has no "{PROJECT_SCENE}" scene')
        data_to.scenes = [PROJECT_SCENE]
        data_to.actions = list(data_from.actions)
    scene = data_to.scenes[0]
    scene[PROJECT_TAG] = owner_key
    for action in data_to.actions:
        if action is not None:
            action[PROJECT_TAG] = owner_key
    rig = project_rig()
    if rig is None:
        raise WorkspaceError(f"{blend} has no project rig")
    _attach(scene)
    return rig


def _attach(scene: bpy.types.Scene) -> None:
    """Show the project rig inside the workspace scene (hidden; previews play on the setups)."""
    workspace = workspace_scene()
    for collection in scene.collection.children:
        if collection.name not in workspace.collection.children:
            workspace.collection.children.link(collection)
        layer = workspace.view_layers[0].layer_collection.children.get(collection.name)
        if layer is not None:
            layer.hide_viewport = True


def build_project_rig(setup: Path, scene: bpy.types.Scene) -> bpy.types.Object:
    """Append the setup's source rig and strip it to the canonical SOMA skeleton (Root plus 77 joints)."""
    if not setup.is_file():
        raise WorkspaceError(f"Calibrated setup not found: {setup}")
    with bpy.data.libraries.load(str(setup), link=False) as (data_from, data_to):
        if PROJECT_RIG not in data_from.objects:
            raise WorkspaceError(f'{setup} has no "{PROJECT_RIG}" rig')
        data_to.objects = [PROJECT_RIG]
    rig = data_to.objects[0]
    collection = bpy.data.collections.new(PROJECT_SCENE)
    scene.collection.children.link(collection)
    collection.objects.link(rig)
    rig.animation_data_clear()
    rig.data.animation_data_clear()
    for bone in rig.pose.bones:
        for constraint in list(bone.constraints):
            bone.constraints.remove(constraint)
    rig.matrix_world.identity()
    rig.name = PROJECT_RIG
    rig.data.name = PROJECT_RIG

    helper_scene = bpy.data.scenes.new("Animation Rig Build")
    try:
        helper_scene.collection.objects.link(rig)
        view_layer = helper_scene.view_layers[0]
        with bpy.context.temp_override(scene=helper_scene, view_layer=view_layer, active_object=rig,
                                       object=rig, selected_objects=[rig]):
            view_layer.objects.active = rig
            bpy.ops.object.mode_set(mode="EDIT")
            for bone in [bone for bone in rig.data.edit_bones if is_helper_bone(bone.name)]:
                rig.data.edit_bones.remove(bone)
            bpy.ops.object.mode_set(mode="OBJECT")
    finally:
        bpy.data.scenes.remove(helper_scene)
    return rig


# --- Setups ----------------------------------------------------------------------------------------------------------


def setup_collection(body: str) -> bpy.types.Collection | None:
    return next((c for c in bpy.data.collections if c.get(BODY_TAG) == body and c.library is None), None)


def link_setup(game_root: Path, body: str) -> bpy.types.Collection:
    """Link one calibrated setup into the workspace as an editable override; the setup file is never written."""
    existing = setup_collection(body)
    if existing is not None:
        return existing
    path = setup_path(game_root, body)
    if not path.is_file():
        raise WorkspaceError(f"Calibrated setup not found: {path}")
    scene = workspace_scene()
    with bpy.data.libraries.load(str(path), link=True, relative=False) as (data_from, data_to):
        if SETUP_COLLECTION not in data_from.collections:
            raise WorkspaceError(f'{path} has no "{SETUP_COLLECTION}" collection')
        if PROJECT_RIG not in data_from.objects:
            raise WorkspaceError(f'{path} has no "{PROJECT_RIG}" rig')
        data_to.collections = [SETUP_COLLECTION]
        data_to.objects = [PROJECT_RIG]
    linked, source = data_to.collections[0], data_to.objects[0]
    # A local wrapper holds the overridden setup collection and, when the setup keeps its source rig outside that
    # collection, an override of the rig; remapping local usages points the character's constraints at it.
    wrapper = bpy.data.collections.new(f"{body.capitalize()} Preview")
    wrapper[BODY_TAG] = body
    scene.collection.children.link(wrapper)
    scene.collection.children.link(linked)
    override = linked.override_hierarchy_create(scene, scene.view_layers[0], do_fully_editable=True)
    for collection in (linked, override):
        if collection.name in scene.collection.children:
            scene.collection.children.unlink(collection)
    wrapper.children.link(override)
    if not any(_overrides(obj, source) for obj in override.all_objects):
        rig = source.override_create(remap_local_usages=True)
        wrapper.objects.link(rig)
    return wrapper


def _overrides(obj: bpy.types.Object, reference: bpy.types.ID) -> bool:
    return obj.override_library is not None and obj.override_library.reference == reference


def preview_rig(body: str) -> bpy.types.Object | None:
    collection = setup_collection(body)
    if collection is None:
        return None
    for obj in collection.all_objects:
        reference = obj.override_library.reference if obj.override_library else None
        if obj.type == "ARMATURE" and reference is not None and reference.name == PROJECT_RIG:
            return obj
    return None


def show_body(body: str) -> None:
    scene = workspace_scene()
    for collection in bpy.data.collections:
        name = collection.get(BODY_TAG)
        if name is None or collection.library is not None:
            continue
        layer = scene.view_layers[0].layer_collection.children.get(collection.name)
        if layer is not None:
            layer.hide_viewport = name != body


# --- Takes -----------------------------------------------------------------------------------------------------------


def frame_count(action: bpy.types.Action) -> int:
    start, end = action.frame_range
    return int(round(end - start)) + 1


def frame_start(action: bpy.types.Action) -> int:
    return int(round(action.frame_range[0]))


def animated_bones(action: bpy.types.Action) -> set[str]:
    names: set[str] = set()
    for layer in action.layers:
        for strip in layer.strips:
            for slot in action.slots:
                bag = strip.channelbag(slot)
                if bag is None:
                    continue
                for curve in bag.fcurves:
                    path = curve.data_path
                    if path.startswith('pose.bones["'):
                        names.add(path[len('pose.bones["'):].split('"', 1)[0])
    return names


def _assign(obj: bpy.types.Object, action: bpy.types.Action | None) -> None:
    data = obj.animation_data or obj.animation_data_create()
    data.action = action
    if action is not None and len(action.slots) and data.action_slot is None:
        data.action_slot = action.slots[0]


def preview(action: bpy.types.Action, take_range: list[int] | None) -> None:
    """Play an Action on the project rig and on both setups; the timeline shows the whole Action."""
    for obj in (project_rig(), preview_rig("female"), preview_rig("male")):
        if obj is not None:
            _assign(obj, action)
    scene = workspace_scene()
    start = frame_start(action)
    scene.frame_start = start
    scene.frame_end = start + frame_count(action) - 1
    if take_range:
        scene.use_preview_range = True
        scene.frame_preview_start = start + take_range[0]
        scene.frame_preview_end = start + take_range[1] - 1
    else:
        scene.use_preview_range = False
    scene.frame_set(start + (take_range[0] if take_range else 0))


def preview_range(action: bpy.types.Action) -> list[int] | None:
    """The workspace preview range as a take range (sample indices, exclusive end)."""
    scene = workspace_scene()
    if not scene.use_preview_range:
        return None
    start = frame_start(action)
    return [scene.frame_preview_start - start, scene.frame_preview_end - start + 1]


def import_action(path: Path, name: str, take_id: str, owner_key: str) -> bpy.types.Action:
    """Append an Action from another ``.blend`` as a take Action, refusing motion on calibration helpers."""
    with bpy.data.libraries.load(str(path), link=False) as (data_from, data_to):
        if name not in data_from.actions:
            raise WorkspaceError(f'{path} has no Action "{name}"')
        data_to.actions = [name]
    action = data_to.actions[0]
    helpers = sorted(bone for bone in animated_bones(action) if is_helper_bone(bone))
    if helpers:
        bpy.data.actions.remove(action)
        raise WorkspaceError(f"Action {name} animates calibration helpers: {', '.join(helpers[:4])}")
    return adopt_action(action, take_id, owner_key)


def adopt_action(action: bpy.types.Action, take_id: str, owner_key: str) -> bpy.types.Action:
    action.name = manifest_module.action_name(take_id)
    if action.name != manifest_module.action_name(take_id):
        raise WorkspaceError(f"An Action named {manifest_module.action_name(take_id)} already exists")
    action[PROJECT_TAG] = owner_key
    action.use_fake_user = True
    return action


def rename_action(old_id: str, new_id: str) -> None:
    """Rename a take's Action to follow its take; a missing Action is left for the open-time check to report."""
    action = take_actions().get(manifest_module.action_name(old_id))
    if action is None:
        return
    target = manifest_module.action_name(new_id)
    if target in bpy.data.actions:
        raise WorkspaceError(f'An Action named "{target}" already exists')
    action.name = target


def remove_action(take_id: str) -> None:
    action = take_actions().get(manifest_module.action_name(take_id))
    if action is not None:
        bpy.data.actions.remove(action)


# --- Saving ----------------------------------------------------------------------------------------------------------


def write_blend(path: Path) -> None:
    """Write only the project scene (its rig) and the take Actions; preview assignments are not saved."""
    scene = project_scene()
    rig = project_rig()
    if scene is None or rig is None:
        raise WorkspaceError("No project is open")
    previous = rig.animation_data.action if rig.animation_data else None
    if rig.animation_data:
        rig.animation_data.action = None
    try:
        blocks = {scene, *take_actions().values()}
        bpy.data.libraries.write(str(path), blocks, path_remap="NONE", fake_user=True, compress=True)
    finally:
        if previous is not None:
            _assign(rig, previous)


def read_actions(path: Path) -> dict[str, int]:
    """Action names in a written ``.blend`` with their frame counts."""
    with bpy.data.libraries.load(str(path), link=False) as (data_from, _):
        names = list(data_from.actions)
    actions = bpy.data.actions
    return {name: frame_count(actions[name]) if name in actions else 0 for name in names}
