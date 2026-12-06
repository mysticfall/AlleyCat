"""Blender parts of the animation authoring extension: preferences, workspace, operators and panels."""
from __future__ import annotations

import bpy

from . import operators, panels, posing, preferences, runs, state

_registered: list[type] = []


def register() -> None:
    classes = [*preferences.CLASSES, *state.CLASSES, *operators.CLASSES, *posing.CLASSES, *panels.classes()]
    for cls in classes:
        bpy.utils.register_class(cls)
        _registered.append(cls)
    state.register()


def unregister() -> None:
    runs.cancel_all()
    state.unregister()
    while _registered:
        bpy.utils.unregister_class(_registered.pop())
