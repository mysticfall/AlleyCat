"""UI-free core of the animation authoring tool.

Nothing in this package imports Blender, so manifests, owner discovery, generation runs and measurements on sampled
motion work (and are tested) in plain Python.
"""
from . import categories, editing, manifest, projects  # noqa: F401
