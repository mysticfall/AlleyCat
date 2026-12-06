@tool
class_name AnimationProjectPostImportPlugin
extends EditorScenePostImportPlugin

## Runs [AnimationProjectImport] on every animation project `.blend` Godot imports (TOOL-ANIM TR38).
##
## Projects are recognised by location and their sibling manifest, so content packs need no per-file import settings.
## Scene post-import plugins receive no source path, but Godot asks each plugin for its import options right before
## importing a file, on the same thread, and scene imports never run in parallel. The path seen there is the file the
## following post-process belongs to.

var _source := ""


func _get_import_options(path: String) -> void:
	_source = path


func _post_process(scene: Node) -> void:
	var source := _source
	_source = ""
	if source.is_empty() or not AnimationProjectImport.is_project(source):
		return
	var problem := AnimationProjectImport.process(scene, source)
	if not problem.is_empty():
		push_error(problem)
