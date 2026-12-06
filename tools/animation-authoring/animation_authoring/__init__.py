"""AlleyCat animation authoring tool.

This package is both the Blender extension (see ``blender_manifest.toml``) and the home of the UI-free ``core``
library. Importing it never imports Blender; the extension's Blender parts load only when Blender registers it.
"""


def register() -> None:
    """Register the extension's Blender classes (called by Blender only)."""
    from . import blender

    blender.register()


def unregister() -> None:
    """Unregister the extension's Blender classes (called by Blender only)."""
    from . import blender

    blender.unregister()
