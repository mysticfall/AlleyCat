extends SceneTree

# Headless ANIM-003 catalogue validator. Runs the game's shared project and template validation through
# AnimationVariantValidationCommand, the same checks catalogue loading applies, and never modifies authored files.
# Requires the game's C# assembly to be built and the projects to be imported.
#
# Usage (user arguments after `--`):
#   [--project=res://assets/animations/animations.blend]...
#   [--template=<res:// character template scene>]... [--require-compatible]
#
# Exit status: 0 valid, 1 invalid (or incompatible with --require-compatible), 2 bad arguments.

const COMMAND := "res://src/Animations/AnimationVariantValidationCommand.cs"


func _init() -> void:
	var script := load(COMMAND) as Script
	if script == null:
		printerr("ANIMATION_VARIANT_VALIDATION_ERROR: %s is unavailable; build the game's C# project first." % COMMAND)
		quit(2)
		return
	var command: Object = script.new()
	var status: int = command.Run(PackedStringArray(OS.get_cmdline_user_args()))
	quit(status)
