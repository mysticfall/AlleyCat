"""Blender parts of the animation authoring extension: preferences, workspace, operators and panels."""
from __future__ import annotations

import bpy

from . import operators, panels, preferences, state

_registered: list[type] = []


def register() -> None:
    classes = [*preferences.CLASSES, *state.CLASSES, *operators.CLASSES, *panels.classes()]
    for cls in classes:
        bpy.utils.register_class(cls)
        _registered.append(cls)
    state.register()


def unregister() -> None:
    state.unregister()
    while _registered:
        bpy.utils.unregister_class(_registered.pop())
