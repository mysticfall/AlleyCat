@tool
class_name AnimationProjectImport
extends RefCounted

## Turns an imported animation project `.blend` into its runtime form (TOOL-ANIM TR38).
##
## Godot imports each `take.<id>` Action of the project rig as an Animation named `take_<id>`. This step reads the
## project's sibling `animations.json`, keeps the usable takes of every variant for the bodies it supports, trims them
## to their approved ranges, sets presentation loop modes, and attaches the variant metadata the catalogue reads. The
## runtime never reads the manifest JSON. A malformed manifest leaves no animations and records the diagnostic.

const SCHEMA := "animation_project_v1"
const MANIFEST_NAME := "animations.json"
const BLEND_NAME := "animations.blend"
const CORE_PROJECT := "res://assets/animations/animations.blend"
const CONTENT_ROOT := "res://content/"
const PROJECT_META := "animation_project"
const ERROR_META := "animation_project_error"
const TAKE_PREFIX := "take_"
## Suffixes Godot's scene import strips from animation names (turning looping on), in the order it tests them.
const GODOT_LOOP_SUFFIXES: Array[String] = ["loop_mode", "loop", "cycle"]
const BODIES: Array[String] = ["female", "male"]
const BOTH := "both"
const APPROVALS: Array[String] = ["candidate", "approved", "rejected"]

## Roles of each category and whether their Animations loop for presentation.
const CATEGORIES := {
	"idle": {"loop": true},
	"locomotion": {
		"forward": true,
		"backward": true,
		"left_noncross": true,
		"right_noncross": true,
		"left_cross": true,
		"right_cross": true,
		"left_turn": false,
		"right_turn": false,
	},
}

const MEASUREMENTS := {
	"idle": {"loop": "idle_loop"},
	"locomotion": {
		"forward": "gait_cycle",
		"backward": "gait_cycle",
		"left_noncross": "gait_cycle",
		"right_noncross": "gait_cycle",
		"left_cross": "gait_cycle",
		"right_cross": "gait_cycle",
		"left_turn": "turn_reference",
		"right_turn": "turn_reference",
	},
}

const TOP_FIELDS: Array[String] = ["schema", "variants", "takes"]
const VARIANT_FIELDS: Array[String] = ["category", "id", "tags", "description", "roles"]
const TAKE_FIELDS: Array[String] = [
	"id", "category", "role", "body", "provenance", "frames", "range", "approval", "measurements",
]


## True when [param source] is an animation project: an `animations.blend` with a sibling manifest.
static func is_project(source: String) -> bool:
	return source.get_file() == BLEND_NAME and FileAccess.file_exists(source.get_base_dir().path_join(MANIFEST_NAME))


## Names the owner of a project path for diagnostics.
static func owner_label(source: String) -> String:
	if source.begins_with(CONTENT_ROOT):
		return "content pack \"%s\"" % source.trim_prefix(CONTENT_ROOT).get_slice("/", 0)
	return "the core game"


## Processes [param scene] in place. Returns an empty string, or the diagnostic when the project was rejected.
static func process(scene: Node, source: String) -> String:
	var player := _find_player(scene)
	var problems: Array[String] = []
	var manifest: Variant = _read_manifest(source.get_base_dir().path_join(MANIFEST_NAME), problems)
	if problems.is_empty():
		_validate(manifest, problems)
	if not problems.is_empty():
		var message := "Animation project of %s (%s) is malformed: %s" % [
			owner_label(source), source, "; ".join(problems),
		]
		_clear(player)
		scene.set_meta(ERROR_META, message)
		return message

	var takes := {}
	for take: Dictionary in manifest["takes"]:
		takes[take["id"]] = take

	var library := _library(player)
	var kept := {}
	var variants: Array[Dictionary] = []
	var reports: Array[String] = []
	for variant: Dictionary in manifest["variants"]:
		var category: String = variant["category"]
		var roles: Dictionary = CATEGORIES[category]
		var supported: Array[String] = []
		for body in BODIES:
			var complete := true
			for role: String in roles:
				if _usable(variant, role, body, takes, library) == "":
					complete = false
					break
			if complete:
				supported.append(body)
		var key := "%s/%s" % [category, variant["id"]]
		if supported.is_empty():
			reports.append("%s supports no body and was dropped" % key)
			continue
		var role_map := {}
		for role: String in roles:
			var bodies := {}
			for body in supported:
				var take_id := _usable(variant, role, body, takes, library)
				var name := TAKE_PREFIX + take_id
				bodies[body] = name
				kept[take_id] = true
			role_map[role] = bodies
		variants.append({
			"category": category,
			"id": variant["id"],
			"tags": PackedStringArray(variant["tags"]),
			"description": variant["description"],
			"bodies": PackedStringArray(supported),
			"roles": role_map,
		})

	var trimmed := {}
	for take_id: String in kept:
		var take: Dictionary = takes[take_id]
		var source_animation := library.get_animation(imported_name(take_id))
		var loops: bool = CATEGORIES[take["category"]][take["role"]]
		var animation := _trim(source_animation, take["range"], take["frames"]["rate"], loops, take["frames"]["count"])
		animation.resource_name = TAKE_PREFIX + take_id
		animation.set_meta("take", take_id)
		animation.set_meta("category", take["category"])
		animation.set_meta("role", take["role"])
		animation.set_meta("frame_rate", take["frames"]["rate"])
		animation.set_meta("range_start", take["range"][0])
		animation.set_meta("measurements", take["measurements"])
		trimmed[TAKE_PREFIX + take_id] = animation

	var imported_takes := {}
	for take_id: String in takes:
		imported_takes[imported_name(take_id)] = take_id
	for name: StringName in library.get_animation_list():
		var take_id: String = imported_takes.get(String(name), "")
		if not kept.has(take_id):
			if not take_id.is_empty():
				reports.append("take \"%s\" (%s) is not used by any supported variant and was dropped" % [
					take_id, takes[take_id]["approval"],
				])
			else:
				reports.append("Animation \"%s\" belongs to no take and was dropped" % name)
		library.remove_animation(name)
	for name: String in trimmed:
		library.add_animation(name, trimmed[name])

	scene.set_meta(PROJECT_META, {"owner": owner_label(source), "variants": variants})
	for report in reports:
		print("Animation project of %s: %s." % [owner_label(source), report])
	return ""


static func _find_player(scene: Node) -> AnimationPlayer:
	var players := scene.find_children("*", "AnimationPlayer", true, false)
	if not players.is_empty():
		return players[0]
	var player := AnimationPlayer.new()
	player.name = "AnimationPlayer"
	scene.add_child(player)
	player.owner = scene
	return player


static func _library(player: AnimationPlayer) -> AnimationLibrary:
	if not player.has_animation_library(""):
		player.add_animation_library("", AnimationLibrary.new())
	return player.get_animation_library("")


static func _clear(player: AnimationPlayer) -> void:
	for library_name: StringName in player.get_animation_library_list():
		player.remove_animation_library(library_name)


static func _read_manifest(path: String, problems: Array[String]) -> Variant:
	var text := FileAccess.get_file_as_string(path)
	if text.is_empty():
		problems.append("%s cannot be read" % path.get_file())
		return null
	var json := JSON.new()
	if json.parse(text) != OK:
		problems.append("invalid JSON at line %d: %s" % [json.get_error_line(), json.get_error_message()])
		return null
	return json.data


static func _check_fields(value: Variant, fields: Array[String], path: String, problems: Array[String]) -> bool:
	if typeof(value) != TYPE_DICTIONARY:
		problems.append("%s must be an object" % path)
		return false
	for key: Variant in value:
		if not fields.has(key):
			problems.append("%s.%s is not a known field" % [path, key])
	for field in fields:
		if not value.has(field):
			problems.append("%s.%s is missing" % [path, field])
	return problems.is_empty()


static func _validate(manifest: Variant, problems: Array[String]) -> void:
	if not _check_fields(manifest, TOP_FIELDS, "manifest", problems):
		return
	if manifest["schema"] != SCHEMA:
		problems.append("schema must be \"%s\"" % SCHEMA)
	if typeof(manifest["variants"]) != TYPE_ARRAY or typeof(manifest["takes"]) != TYPE_ARRAY:
		problems.append("variants and takes must be arrays")
		return
	var takes := {}
	for index in manifest["takes"].size():
		var take: Variant = manifest["takes"][index]
		var path := "takes[%d]" % index
		if not _check_fields(take, TAKE_FIELDS, path, problems):
			return
		if typeof(take["id"]) != TYPE_STRING or takes.has(take["id"]):
			problems.append("%s.id must be a unique string" % path)
			continue
		takes[take["id"]] = take
		if not CATEGORIES.has(take["category"]) or not CATEGORIES[take["category"]].has(take["role"]):
			problems.append("%s.role is not a role of its category" % path)
			continue
		if not (BODIES.has(take["body"]) or take["body"] == BOTH):
			problems.append("%s.body is not a body type" % path)
		if not APPROVALS.has(take["approval"]):
			problems.append("%s.approval is not an approval state" % path)
		var frames: Variant = take["frames"]
		if typeof(frames) != TYPE_DICTIONARY or not frames.has("count") or not frames.has("rate") \
				or frames["count"] < 1 or frames["rate"] <= 0:
			problems.append("%s.frames must give a positive count and rate" % path)
			continue
		var take_range: Variant = take["range"]
		if take_range != null:
			if typeof(take_range) != TYPE_ARRAY or take_range.size() != 2 \
					or take_range[0] < 0 or take_range[1] <= take_range[0] or take_range[1] > frames["count"]:
				problems.append("%s.range must lie within the take's frames" % path)
		elif take["approval"] == "approved":
			problems.append("%s.range is required for an approved take" % path)
		if typeof(take["measurements"]) != TYPE_DICTIONARY:
			problems.append("%s.measurements must be an object" % path)
		elif take["approval"] == "approved":
			var measurement: String = MEASUREMENTS[take["category"]][take["role"]]
			if not take["measurements"].has(measurement):
				problems.append("%s.measurements.%s is required for an approved take" % [path, measurement])
	var keys := {}
	for index in manifest["variants"].size():
		var variant: Variant = manifest["variants"][index]
		var path := "variants[%d]" % index
		if not _check_fields(variant, VARIANT_FIELDS, path, problems):
			return
		if not CATEGORIES.has(variant["category"]):
			problems.append("%s.category is not a known category" % path)
			continue
		var key := "%s/%s" % [variant["category"], variant["id"]]
		if typeof(variant["id"]) != TYPE_STRING or keys.has(key):
			problems.append("%s.id must be unique within its category" % path)
		keys[key] = true
		if typeof(variant["tags"]) != TYPE_ARRAY or variant["tags"].is_empty():
			problems.append("%s.tags must be a non-empty array" % path)
		if typeof(variant["description"]) != TYPE_STRING or variant["description"].strip_edges().is_empty():
			problems.append("%s.description must be non-empty text" % path)
		if typeof(variant["roles"]) != TYPE_DICTIONARY:
			problems.append("%s.roles must be an object" % path)
			continue
		for role: Variant in variant["roles"]:
			var bodies: Variant = variant["roles"][role]
			var role_path := "%s.roles.%s" % [path, role]
			if not CATEGORIES[variant["category"]].has(role):
				problems.append("%s is not a role of %s" % [role_path, variant["category"]])
				continue
			if typeof(bodies) != TYPE_DICTIONARY or bodies.is_empty() \
					or (bodies.has(BOTH) and bodies.size() > 1):
				problems.append("%s must map body types, or both alone, to takes" % role_path)
				continue
			for body: Variant in bodies:
				var take: Variant = takes.get(bodies[body])
				if take == null:
					problems.append("%s.%s names an unknown take" % [role_path, body])
				elif take["category"] != variant["category"] or take["role"] != role or take["body"] != body:
					problems.append("%s.%s names a take of another category, role or body" % [role_path, body])


## Returns the take serving [param body] for [param role], or an empty string when none is usable.
static func _usable(variant: Dictionary, role: String, body: String, takes: Dictionary, library: AnimationLibrary) -> String:
	var bodies: Dictionary = variant["roles"].get(role, {})
	var take_id: Variant = bodies.get(body, bodies.get(BOTH))
	if take_id == null:
		return ""
	var take: Dictionary = takes[take_id]
	if take["approval"] != "approved" or take["range"] == null:
		return ""
	if not library.has_animation(imported_name(take_id)):
		return ""
	return take_id


## The name Godot's scene import gives a take's Action `take.<id>`. The dot becomes an underscore, and like
## `ResourceImporterScene`, a trailing `_loop`, `_cycle` or `_loop_mode` (after trailing digits and underscores) is
## removed, so a take such as `default_male_loop` arrives as `take_default_male`. Kept Animations are renamed back to
## `take_<id>`.
static func imported_name(take_id: String) -> String:
	var name := TAKE_PREFIX + take_id
	for suffix in GODOT_LOOP_SUFFIXES:
		var stem := name
		while not stem.is_empty() and (stem[-1].is_valid_int() or stem[-1] == "_" or stem.unicode_at(stem.length() - 1) <= 32):
			stem = stem.left(-1)
		var ending := name.substr(stem.length())
		for separator in ["_", "-"]:
			if stem.to_lower().ends_with(separator + suffix):
				name = stem.left(stem.length() - suffix.length() - 1) + ending
				break
	return name


## Samples [param source] at every frame inside [param take_range] (sample indices, end exclusive) into a new
## Animation starting at time zero. Looping Animations end one frame before the excluded end, because playback wraps
## to the first frame; others keep that frame, so turn episodes include their end pose.
##
## Godot's `.blend` import keeps Blender's frame numbering (time = frame / rate) and samples from frame zero, while
## sample index zero is the Action's first frame. The imported Animation ends on the Action's last frame, so sample
## zero lies [param count] - 1 frames before its end.
static func _trim(source: Animation, take_range: Array, rate: float, loops: bool, count: int) -> Animation:
	var first: int = take_range[0]
	var end: int = take_range[1]
	var last := end - 1 if loops else end
	var origin := maxf(0.0, source.length - float(count - 1) / rate)
	var animation := Animation.new()
	animation.length = float(end - first) / rate
	animation.loop_mode = Animation.LOOP_LINEAR if loops else Animation.LOOP_NONE
	animation.step = 1.0 / rate
	for track in source.get_track_count():
		var type := source.track_get_type(track)
		if not type in [Animation.TYPE_POSITION_3D, Animation.TYPE_ROTATION_3D, Animation.TYPE_SCALE_3D]:
			continue
		var copy := animation.add_track(type)
		animation.track_set_path(copy, source.track_get_path(track))
		animation.track_set_interpolation_type(copy, Animation.INTERPOLATION_LINEAR)
		for frame in range(first, last + 1):
			var time := origin + float(frame) / rate
			var local := float(frame - first) / rate
			match type:
				Animation.TYPE_POSITION_3D:
					animation.position_track_insert_key(copy, local, source.position_track_interpolate(track, time))
				Animation.TYPE_ROTATION_3D:
					animation.rotation_track_insert_key(copy, local, source.rotation_track_interpolate(track, time))
				Animation.TYPE_SCALE_3D:
					animation.scale_track_insert_key(copy, local, source.scale_track_interpolate(track, time))
	return animation
