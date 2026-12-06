"""Per-machine settings of the extension. Nothing here is stored in the repository."""
from __future__ import annotations

import os
from pathlib import Path

import bpy

PACKAGE = __package__.rsplit(".", 1)[0]
GAME_ROOT_VARIABLE = "ANIMATION_AUTHORING_GAME_ROOT"


def detect_game_root() -> Path | None:
    """The repository's ``game/`` directory when the extension runs from a repository checkout."""
    for parent in Path(__file__).resolve().parents:
        candidate = parent / "game"
        if (candidate / "project.godot").is_file():
            return candidate
    return None


class AnimationAuthoringPreferences(bpy.types.AddonPreferences):
    bl_idname = PACKAGE

    game_root: bpy.props.StringProperty(
        name="Game Directory",
        description="The Godot project directory (game/). Leave empty to use the checkout the extension runs from",
        subtype="DIR_PATH",
    )
    kimodo_gen: bpy.props.StringProperty(
        name="kimodo_gen",
        description="Path to the kimodo_gen executable. Leave empty to find it on PATH",
        subtype="FILE_PATH",
    )
    offline: bpy.props.BoolProperty(
        name="Offline",
        description="Run Kimodo without contacting the model hub (models must already be downloaded)",
        default=True,
    )
    model: bpy.props.StringProperty(name="Model", default="Kimodo-SOMA-RP-v1")
    jobs: bpy.props.IntProperty(name="Render Jobs", description="Sample previews rendered in parallel",
                                default=3, min=1, max=16)

    def draw(self, context: bpy.types.Context) -> None:
        layout = self.layout
        layout.prop(self, "game_root")
        detected = detect_game_root()
        if not self.game_root:
            if detected is not None:
                layout.label(text=f"Using {detected}", icon="INFO")
            elif os.environ.get(GAME_ROOT_VARIABLE):
                layout.label(text=f"Using {os.environ[GAME_ROOT_VARIABLE]} from {GAME_ROOT_VARIABLE}", icon="INFO")
            else:
                layout.label(text="Set the game directory: it cannot be detected from this install", icon="ERROR")
        layout.prop(self, "kimodo_gen")
        layout.prop(self, "model")
        layout.prop(self, "offline")
        layout.prop(self, "jobs")


def get(context: bpy.types.Context | None = None) -> AnimationAuthoringPreferences | None:
    context = context or bpy.context
    addon = context.preferences.addons.get(PACKAGE)
    return addon.preferences if addon is not None else None


def game_root(context: bpy.types.Context | None = None) -> Path:
    """The game directory: `ANIMATION_AUTHORING_GAME_ROOT`, then the preference, then the checkout we live in."""
    override = os.environ.get(GAME_ROOT_VARIABLE)
    if override:
        return Path(override)
    prefs = get(context)
    if prefs is not None and prefs.game_root:
        return Path(bpy.path.abspath(prefs.game_root))
    detected = detect_game_root()
    if detected is None:
        raise RuntimeError("Set the game directory in the Animation Authoring preferences")
    return detected


CLASSES = (AnimationAuthoringPreferences,)
