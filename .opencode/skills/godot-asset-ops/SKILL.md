---
name: godot-asset-ops
description: Use for all tasks related to creating, editing, or managing Godot scenes and resource assets.
---

# Godot Scene and Resource Operations

Use this skill to modify Godot scenes/resources through engine APIs, not by hand-editing serialised files.

## Why This Approach

- Manual edits to `.tscn`/`.tres` are fragile.
- API-driven edits preserve node ownership and resource integrity.

## Quick Workflow

1. Clarify target assets and expected outcome.
2. Use Context7 for uncertain Godot API details.
3. Write a task-specific GDScript under `@game/temp`.
4. Execute the script with `godot-mono` (always pass `--xr-mode off`).
5. Verify results.
6. Remove the temporary script unless asked to keep it.

## Importing Changed Assets

For assets in the delivery project, try `godot-mono --editor --quit --path game`. This may open an editor window;
use a virtual framebuffer if a window would be disruptive. `--path game` targets that project's assets, not scratch
assets elsewhere. Exit code `0` does not establish that a changed asset was imported: inspect import logs, the
`.import` sidecar, and relevant cache/source hashes to confirm a new import occurred.

When batch import must finish before quitting, use `godot-mono --headless --xr-mode off --path game --import`.
Direct `.blend` import needs a valid Blender executable path in Editor Settings
(`filesystem/import/blender/blender_path`); the separate project setting `filesystem/import/blender/enabled` must
also permit import. Inspect errors, sidecars, and cache results regardless of exit code. Headless import is not a
substitute for visual screenshot capture.

## Temporary Script Rule

Always create a dedicated script before making scene/resource changes.

- Path pattern: `@game/temp/asset_ops_<short-task-name>.gd` (which resolves to
  `temp/asset_ops_<short-task-name>.gd`)
- Keep each script focused on one operation bundle.
- Do not patch serialised scene/resource text directly.

## SceneUtils (Shared Helper)

Use `@game/scripts/scene_utils.gd` (`SceneUtils`) when it helps reduce boilerplate.

Current helpers:

- **Scene helpers** — `load_scene`, `instantiate_scene`, `save_scene`, `require_node`
- **Wait helpers** — `wait_frames`, `wait_seconds`
- **Capture helpers** — `capture_screenshot`, `capture_viewport_screenshot`
- **Utility helpers** — `to_safe_file_component`, `fatal_error_and_quit`

For photobooth scene operations, use the `Photobooth` API on instantiated scenes:

- `add_camera_rig`, `get_camera_rig`, `remove_camera`
- `add_marker`, `get_marker`, `remove_marker`
- `capture_screenshots`

For per-camera captures, use `CameraRig.capture_screenshot`.

SceneUtils is fail-fast for setup and capture flows: on fatal errors it logs and quits with non-zero exit.

Use SceneUtils where useful, not only for visual probes. The same helpers are valid for general asset scripting
workflows (for example, scene instantiation, required node lookup, and controlled wait steps).

## Test Scene Environment

For Godot test, playtest, and verification scenes, instance `res://assets/testing/test_environment.tscn` by default for
world/environment lighting.

- Do not create ad-hoc `WorldEnvironment` nodes for test scenes unless the task or spec gives a specific reason to
  customise the environment.
- Prefer the reusable environment to keep screenshots, lighting, and renderer-dependent checks repeatable.
- If a custom environment is required, document why the reusable test environment is unsuitable.

## Example Scenarios

### Scene/Resource Mutation

Use this when you need a safe and robust way to edit scenes and resources via Godot APIs.

```gdscript
extends SceneTree

func _init() -> void:
	var packed: PackedScene = load("res://assets/ui/splash_screen.tscn")
	if packed == null:
		push_error("Failed to load scene")
		quit(1)
		return

	var root := packed.instantiate()
	# Apply edits here.

	var out := PackedScene.new()
	if out.pack(root) != OK:
		push_error("Failed to pack scene")
		quit(1)
		return

	if ResourceSaver.save(out, "res://assets/ui/splash_screen.tscn") != OK:
		push_error("Failed to save scene")
		quit(1)
		return

	quit(0)
```

Use headless mode to run mutation scripts (for example `@game/temp/asset_ops_<task>.gd`):

```bash
godot-mono -d -s --headless --xr-mode off --path game "temp/asset_ops_<task>.gd"
```

## Inherited Scene Limitations

### Editing Children Of Inherited Sub-Scenes

When a scene inherits from a base scene (via `instance=ExtResource(...)`), adding nodes under an inherited sub-scene's
**internal** nodes (for example adding a child to a skeleton inside an imported `.blend` character) requires
Godot-specific serialisation features:

- `[editable path="Subject/Character"]` to mark the sub-scene as expanded for editing.
- `parent_id_path=PackedInt32Array(...)` to reference the correct parent by instance ID.

These features are difficult to produce correctly by hand-editing `.tscn` text. **Do not attempt manual `.tscn`
text editing for inherited scene modifications.** Instead:

1. Prefer the GDScript API approach (load, instantiate, modify, pack, save).
2. If the GDScript approach fails (for example because C# scripts cannot load in headless mode), **escalate to the
   user** and ask them to make the scene edit in the Godot editor.
3. Only hand-edit `.tscn` text for simple, non-inherited node additions where the parent is the scene root or a
   node owned by the scene root.

## Custom Type Script Metadata

When assigning a C# script to a node in a scene, if that script defines a custom node type, you must also set the
`_custom_type_script` metadata on the node to preserve custom type tracking in the serialised scene file.

Desired `.tscn` output format:

```text
script = ExtResource("1_4of4h")
metadata/_custom_type_script = "uid://dv076impllmml"
```

### GDScript Pattern

After assigning the script to a node:

```gdscript
var script: Script = load("res://path/to/script.cs")
node.set_script(script)

# Get the UID and set the metadata
var script_uid: String = script.get_uid()
node.set_meta("_custom_type_script", script_uid)
```

## Verification Checklist

- Script exits with code `0`.
- Expected assets or screenshots are written to intended paths.
- Updated scenes/resources reload successfully.
- Requested nodes/properties/resources are present.

## Output Expectations

Report:

- Temporary script path used in `@game/temp` (or equivalent project-relative path).
- Assets changed (if any).
- What was validated.
- Follow-up action needed from the user (if any).

## UID Preservation

When mutating scenes/resources that reference other assets via `ExtResource`, preserve the UID metadata on those
references. Godot's `ResourceSaver.save()` often strips UID metadata from external resource entries, leading to
 UID mismatches and broken references after asset mutations.

### Problem

A scene that references another resource like this:

```text
[ext_resource type="AnimationTree" path="res://path/to/resource.tres" uid="uid://abc123"]
```

May lose the `uid="uid://abc123"` part after a `ResourceSaver.save()`, leaving only the path reference. This can
cause UID mismatch warnings and reload issues, especially in projects that rely on UID-based loading.

### Required Practice

1. **Before saving**, capture the original ext-resource UIDs from the scene/resource header.
2. **After saving**, restore the UID metadata on each `ExtResource` entry if it was stripped.
3. **Verify** by loading the saved scene/resource by UID and confirming it resolves correctly.

### Minimal UID Repair Pattern

```gdscript
func repair_ext_resource_uids(p_scene: PackedScene, p_ressource_path: String) -> void:
    # Load original to capture UIDs
    var original := load(p_ressource_path) as PackedScene
    if not original:
        return
    
    var original_exts := original.get_external_resources()
    var saved_exts := p_scene.get_external_resources()
    
    # Patch UID metadata on each ext_resource entry (implementation-specific)
    # Then re-save or use text-level repair if Godot API cannot preserve UIDs
```

For simple cases, a targeted text-level post-save repair script that adds only the missing `uid="..."` metadata
to the serialised `.tscn`/`.tres` file is acceptable. Verify the result with `ResourceLoader.load("uid://...")`.
