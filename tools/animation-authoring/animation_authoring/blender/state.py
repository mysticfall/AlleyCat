"""Editor state of the open project, kept on the workspace scene so undo and the session see one copy.

The manifest is held as unvalidated JSON (``manifest.to_data``) so work in progress may be invalid; saving validates.
"""
from __future__ import annotations

import json

import bpy

from ..core import manifest as manifest_module
from ..core import projects
from . import workspace

CORE_KEY = "core"
PACK_PREFIX = "pack:"

_cache: dict[str, tuple[manifest_module.Manifest, list[manifest_module.Issue]]] = {}


def owner_key(owner: projects.Owner) -> str:
    return CORE_KEY if owner.kind == projects.CORE else PACK_PREFIX + owner.name


def owner_from_key(game_root, key: str) -> projects.Owner:
    if key == CORE_KEY:
        return projects.core_owner(game_root)
    if key.startswith(PACK_PREFIX):
        return projects.pack_owner(game_root, key[len(PACK_PREFIX):])
    raise ValueError(f"unknown owner {key!r}")


BODY_ITEMS = tuple((body, body.capitalize(), f"Preview on the {body} reference body")
                   for body in manifest_module.BODIES)


class AnimationAuthoringTake(bpy.types.PropertyGroup):
    """Read-only mirror of one manifest take, so Blender's list widget can show it."""

    name: bpy.props.StringProperty(name="Take")
    category: bpy.props.StringProperty()
    role: bpy.props.StringProperty()
    body: bpy.props.StringProperty()
    approval: bpy.props.StringProperty()


_syncing = False


def _take_index_changed(state: "AnimationAuthoringState", context) -> None:
    if _syncing or not 0 <= state.take_index < len(state.takes):
        return
    state.take = state.takes[state.take_index].name
    preview_selected(state)


class AnimationAuthoringState(bpy.types.PropertyGroup):
    owner: bpy.props.StringProperty(name="Owner", description="Owner of the open project ('core' or 'pack:<name>')")
    manifest: bpy.props.StringProperty(name="Manifest", description="Unsaved manifest of the open project")
    dirty: bpy.props.BoolProperty(name="Unsaved Changes")
    variant_index: bpy.props.IntProperty(name="Variant", default=-1)
    take: bpy.props.StringProperty(name="Take", description="Selected take id")
    # Switching is done by the show_body operator: an update lambda here runs where module names are unbound.
    body: bpy.props.EnumProperty(name="Body", items=BODY_ITEMS)
    run: bpy.props.StringProperty(name="Run", description="Workspace directory of the selected generation run")
    sample: bpy.props.IntProperty(name="Sample", default=-1, description="Selected sample of the run")
    takes: bpy.props.CollectionProperty(type=AnimationAuthoringTake)
    take_index: bpy.props.IntProperty(name="Take", default=-1, update=_take_index_changed)


def get(context: bpy.types.Context | None = None) -> AnimationAuthoringState | None:
    scene = workspace.workspace_scene(create=False)
    return scene.animation_authoring if scene is not None else None


def require(context: bpy.types.Context | None = None) -> AnimationAuthoringState:
    state = get(context)
    if state is None or not state.owner:
        raise RuntimeError("No animation project is open")
    return state


def is_open(context: bpy.types.Context | None = None) -> bool:
    state = get(context)
    return state is not None and bool(state.owner)


def parsed(state: AnimationAuthoringState) -> tuple[manifest_module.Manifest, list[manifest_module.Issue]]:
    """The manifest model and its structural problems (cached by text; callers must not mutate the result)."""
    text = state.manifest or "{}"
    if text not in _cache:
        if len(_cache) > 8:
            _cache.clear()
        data = json.loads(text) if state.manifest else {"schema": manifest_module.SCHEMA, "variants": [], "takes": []}
        model, issues = manifest_module.parse(data)
        if not issues:
            issues = manifest_module.validate(model)
        _cache[text] = (model, issues)
    return _cache[text]


def editable(state: AnimationAuthoringState) -> manifest_module.Manifest:
    """A fresh model to edit; store it back with `store`."""
    data = json.loads(state.manifest) if state.manifest else {"schema": manifest_module.SCHEMA,
                                                                "variants": [], "takes": []}
    model, _ = manifest_module.parse(data)
    return model


def store(state: AnimationAuthoringState, model: manifest_module.Manifest, dirty: bool = True) -> None:
    state.manifest = json.dumps(manifest_module.to_data(model))
    if dirty:
        state.dirty = True
    sync_takes(state)


def sync_takes(state: AnimationAuthoringState) -> None:
    """Refresh the take list mirror and its selection without previewing anything."""
    global _syncing
    model = parsed(state)[0]
    _syncing = True
    try:
        state.takes.clear()
        for take in model.takes:
            item = state.takes.add()
            item.name, item.category, item.role = take.id, take.category, take.role
            item.body, item.approval = take.body, take.approval
        state.take_index = next((index for index, take in enumerate(model.takes) if take.id == state.take), -1)
    finally:
        _syncing = False


def select_take(state: AnimationAuthoringState, take_id: str) -> None:
    """Select a take, keep the list's highlight in step, and play it on the reference bodies."""
    state.take = take_id
    sync_takes(state)
    preview_selected(state)


def preview_selected(state: AnimationAuthoringState) -> None:
    take = selected_take(state)
    if take is None:
        return
    action = workspace.take_actions().get(take.action)
    if action is not None:
        workspace.preview(action, take.range)


def selected_variant(state: AnimationAuthoringState,
                     model: manifest_module.Manifest | None = None) -> manifest_module.Variant | None:
    model = model or parsed(state)[0]
    if 0 <= state.variant_index < len(model.variants):
        return model.variants[state.variant_index]
    return None


def selected_take(state: AnimationAuthoringState,
                  model: manifest_module.Manifest | None = None) -> manifest_module.Take | None:
    model = model or parsed(state)[0]
    return model.take(state.take) if state.take else None


CLASSES = (AnimationAuthoringTake, AnimationAuthoringState)


def register() -> None:
    bpy.types.Scene.animation_authoring = bpy.props.PointerProperty(type=AnimationAuthoringState)


def unregister() -> None:
    del bpy.types.Scene.animation_authoring
