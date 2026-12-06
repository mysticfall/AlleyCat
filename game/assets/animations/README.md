# Animation Variants

This guide is for anyone adding idle stances or gaits to AlleyCat characters, including external content-pack
authors. Variants come from **animation projects** authored with the [Animation Authoring Tool][tool]; you select
them in character template scenes with a text editor, without changing code or opening the Godot editor. See
[Animation Variant Format][variant-format] and [Animation Project Format][project-format] for the normative
contracts.

[tool]: ../../../tools/animation-authoring/README.md
[variant-format]: ../../../specs/animation/003-animation-catalogue/variant-format.md
[project-format]: ../../../specs/tooling/animation-authoring/project-format.md
[layers]: ../../../specs/animation/003-animation-catalogue/index.md#character-catalogue-and-layering
[content-packs]: ../../../docs/content-packs.md
[female-base]: ../characters/templates/reference_female/reference_female_base.tscn

1. Author and approve your variants in your owner's [animation project](#animation-projects) with the tool.
2. Add, remove or replace entries in your [character template](#selecting-variants-in-template-scenes).
3. [Validate](#validating-variants) the project and the composed template before playing or exporting.

## Animation Projects

Each owner keeps at most one project, an action-only `animations.blend` with its `animations.json` manifest:

- **Core game:** `game/assets/animations/animations.blend` (`res://assets/animations/animations.blend`). It provides
  `idle/default` and `locomotion/default`, each with female and male takes.
- **Content pack:** `game/content/<pack>/animations/animations.blend`
  (`res://content/<pack>/animations/animations.blend`).

Godot imports a project automatically through the import step in [`import/`](import/): it keeps each variant's
approved takes, trimmed to their approved ranges, as native Animations on the SOMA skeleton, and attaches the variant
metadata and measurements the catalogue reads. The game never reads the manifest itself.

A variant is identified by `(category, id)`; the same id may appear in both categories. Ids take the form
`<name>[_<qualifiers>]`, such as `default` or `relaxed_arms_crossed`, and never name a body type: one variant carries
female and male takes, or one take for both, and each character plays the takes for its own body type. A variant
that lacks a take for a character's body type is not available to that character.

Other storage:

- `motionbricks/` is shared runtime rig data: canonical calibration, model frame offsets and source-rest scenes.
- `player-pose/`, `hand-pose/` and `eyes/` are built-in assets, not catalogue entries.
- Shared rigs, setups and workspace templates stay in `authoring/`. Runtime does not load it.

### Player Pose Provenance

The [female model importer][female-import] owns all twelve external `player-pose/` clips. The
[female generator config][female-generator] selects `player-pose/source/animations_rigify.blend` upstream,
with the same exact actions. This traces the configured inputs, not a replay of model generation.
The pose state machine still uses its existing subset; the other exports remain model library members.

| Player Pose Clips (`.tres`) | Model and Configured Rigify Actions |
| --- | --- |
| `All Fours`, `All Fours-enter`, `All Fours-forward` | `All Fours-loop`, `All Fours-enter`, `All Fours-forward-loop` |
| `Crouch`, `Crouch-enter`, `Crouch-seek` | `Crouch-loop`, `Crouch-enter`, `Crouch-seek` |
| `Idle` | `Idle-loop` (not a catalogue idle) |
| `Kneel`, `Kneel-enter`, `Kneel-seek` | `Kneel-loop`, `Kneel-enter`, `Kneel-seek` |
| `Sit`, `Sit-enter` | `Sit-loop`, `Sit-enter` |

The unreferenced standalone `Walk Forward.tres` was removed. The model and forearm-twist fixture keep their own
embedded `Walk Forward` animations, and `Walk Forward-loop` remains in `authoring/reference/female/animations.blend`.

### Hand and Eye Provenance

- `hand-pose/Grab-ball-40.tres`, `Grab-pipe-10.tres` and `Reset.tres` are historical female model exports of
  the identically named actions. The configured upstream input `authoring/reference/female/animations.blend`
  contains all three actions and `Walk Forward-loop`. The current model embeds its same-named hand clips
  separately. The ball and pipe clips serve their respective grab points; optical tracking also samples
  `Grab-pipe-10.tres` for flexion and `Reset.tres` for neutral. The hand tree's `Reset` key resolves to
  the embedded animation, not this standalone neutral sample.
- `hand_fist.tres`, `hand_thumb_opposition.tres` and `hand_thumb_spread.tres` in `hand-pose/` retain their
  historical female model export keys and configured UID/fallback targets. Their names match the historical
  import keys, but the current model and configured inputs lack these actions. A fresh model library does not
  contain them, no independent runtime reader was found, and earlier upstream sources are unknown.
- `eyes/eyes.tres` is the legacy Godot library loaded by the female tracking fixture: `eyes_blink.tres`,
  `eyes_right_left.tres` and `eyes_up_down.tres` supply `Eyes Blink`, `Eyes Right Left` and `Eyes Up Down`,
  respectively. No upstream Blender action is established for these resources. Production eye curves are
  generated by the [character importer][eye-import] from each model's own topology and morphs, not from the
  fixture library.

[female-import]: ../characters/reference/female/reference_female.blend.import
[female-generator]: ../characters/reference/female/reference_female.json
[eye-import]: ../characters/import/character_eye_animation_import.gd

## Selecting Variants in Template Scenes

Put one `AnimationVariantLayer` node directly under `AnimationCatalogue` in each contributing template scene.
Use a distinct child name; do not override an inherited layer's `Operations`. [Layers][layers] apply in template
ancestry order, then in the array's written order. Installation never discovers variants from files on disk, and
installing a pack does not make its variants available by itself.

This `.tscn` fragment assumes a local template in the pack `my_pack`, derived from a shipped NPC role. It adds the
pack's `idle/quiet` and replaces the inherited `idle/default` with the pack's own `idle/default`. Insert the
declarations into the corresponding external resource, subresource and node sections of your scene, and choose
unused resource ids.

```text
[ext_resource type="Script" path="res://src/Animations/AnimationVariantLayer.cs" id="cat_layer"]
[ext_resource type="Script" path="res://src/Animations/AnimationVariantOperation.cs" id="cat_op"]

[sub_resource type="Resource" id="AddQuiet"]
script = ExtResource("cat_op")
Kind = 0
Project = "res://content/my_pack/animations/animations.blend"
Category = "idle"
EntryID = "quiet"

[sub_resource type="Resource" id="ReplaceDefault"]
script = ExtResource("cat_op")
Kind = 2
Project = "res://content/my_pack/animations/animations.blend"
Category = "idle"
EntryID = "default"

[node name="LocalVariants" type="Node" parent="AnimationCatalogue"]
script = ExtResource("cat_layer")
Operations = [SubResource("AddQuiet"), SubResource("ReplaceDefault")]
```

- **Add (`Kind = 0`):** names a `Project`. Without `Category` and `EntryID` it adds every variant of the project in
  project order; either field narrows the selection. Every added key must be absent, and the filter must match at
  least one variant.
- **Remove (`Kind = 1`):** use only `Category` and `EntryID`; the other entries keep their order.
- **Replace (`Kind = 2`):** use `Project`, `Category` and `EntryID`. It removes the inherited key and appends the
  project's variant with the same key. Two operations on one key in the same layer are invalid, as is removing or
  replacing an absent key.

`Project` is the owner's canonical `res://` project path: the core project, or the active pack's. Any other path,
including another pack's project, is rejected. For the shipped example, see `BaseVariants` in the
[female base scene][female-base].

### External Content Workflow

Install the pack under `game/content/<pack-id>/` with a valid start scene as described in the
[content-pack guide][content-packs]. Open the pack's project with the tool (it creates a missing one), author and
approve your variants, and save. Put the local template beside your character scene and configure the character's
installer to use it ([CHAR-002](../../../specs/character/002-character-root/index.md)). Then explicitly select the
variants in that template and launch or validate with the pack active.

## Template Defaults

The `AnimationCatalogue` node exports `DefaultIdle` and `DefaultLocomotion`. A character uses, in order:

1. the NPC's own choice, once it has made one;
2. the template default;
3. the first compatible entry of that category in the composed catalogue order.

In your derived template, omit either property to inherit it, write an entry id to override it, or write `""`
to clear it. To set `quiet` as the idle default and leave the gait default inherited, put this node override
above the `LocalVariants` child. If the scene already has that override node, edit it instead of adding another:

```text
[node name="AnimationCatalogue" parent="."]
DefaultIdle = "quiet"
```

Set defaults on the catalogue node, not in `Operations`. Removing an entry does not clear the default.

A default that names an unknown or incompatible entry is ignored with a log line. Base templates set both defaults to
`default`, and NPC and player role templates inherit them. The idle default has no effect on the player, because
catalogue idles never play there.

## Writing Descriptions and Tags

- **Descriptions** are the only thing other characters perceive when an NPC changes stance or gait. Write an external,
  visible account in the third person without a subject: "stands with slumped shoulders and a lowered gaze", "walks
  with an easy, relaxed gait". Do not write in the first person, and do not mention ids, tags or feelings that are
  not visible.
- **Tags** help the NPC itself choose. Use a few short lowercase words about mood or manner (`sad`, `relaxed`,
  `weary`). Observers never see them.

## Authoring Idles and Gaits

Author takes with the [Animation Authoring Tool][tool]. Idles and gaits both play through the SOMA rig, so one take
serves every character of its body type. A good idle:

- **starts on a settled pose**, because the game blends into its first frame and the frames just after it;
- **loops cleanly**; prepare the loop with the tool's idle workflow before approving it;
- has no entry or exit markers; the game can leave an idle at any frame.

A gait variant needs an approved take for each of the eight locomotion roles, each measured with the tool: a gait
cycle for the six travel roles and a turn episode for the two turns.

## Validating Variants

Build the game and import the projects, then run the validator from the repository root. It applies the same checks
as catalogue loading, never writes files, and checks the core project and all shipped role templates here:

```sh
godot-mono --headless --xr-mode off --path game \
  --script "$PWD/tools/animation-authoring/godot/commands/validate_catalogue.gd" -- \
  --project=res://assets/animations/animations.blend \
  --template=res://assets/characters/templates/reference_female/reference_female_npc.tscn \
  --template=res://assets/characters/templates/reference_male/reference_male_npc.tscn \
  --template=res://assets/characters/templates/reference_female/reference_female_player.tscn \
  --require-compatible
```

- Use at least one `--project=` or `--template=`; both are repeatable. A project check samples every take of every
  variant and binds each gait's eight roles with their measurements. A template check validates its inherited
  selection and reports bindings, incompatibilities and invalid defaults, without starting a character scene.
- For optional content, add `--content-pack=my_pack` **before** the `--` separator and pass the pack's
  `res://content/my_pack/...` paths after it. The pack must resolve through normal startup rules.
- Exit `0` means valid; non-strict checks can still report incompatibilities or invalid defaults. Exit `1` means
  invalid content or composition, or those findings under `--require-compatible`. Exit `2` means bad usage or
  the validator script could not load its command. Read the `ANIMATION_VARIANT_VALIDATION_JSON=` summary for
  `valid`, `passed`, `errors`, `incompatible` and `invalid_defaults`.

## Exporting Builds

Exports carry the imported project resources. Manifests are import inputs, not runtime files, and need no export
include filter.

