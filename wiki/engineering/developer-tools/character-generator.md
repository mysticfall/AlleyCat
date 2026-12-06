# Developer Tools: Character Generator

This page belongs to [Developer Tools](index.md). It covers how the character generator turns an MPFB/MakeHuman preset
into a rigged character `.blend`, its paired collider `.blend` and the Godot import metadata that makes both load as
[Characters](../characters.md#humanoid-skeleton) expect. The [Character Generator
README](../../../tools/character-generator/README.md) is the manual.

Characters must be reproducible from a preset and a short configuration, without hand edits to generated files or
imports. The output must meet the humanoid skeleton and character root contracts, carry the
[forearm-twist](../player-body.md#forearm-twist) helpers and the authored rest the
[shared motion runtime](../player-movement.md#native-presentation) loads, and keep its blendshapes and subdivided
surface through import.

## Configuration

- **Four fields.** A JSON file has exactly `preset`, `name`, `outputFile` and `amimations` (the misspelling is part
  of the schema). Generation needs no other field and no manual artist step.
- **Paths.** `outputFile` and animation sources resolve relative to `game/`. Absolute paths and `..` segments are
  rejected.
- **Presets.** The repository distributes generic reference presets and rig sources under
  `tools/character-generator/mpfb/`, targeting Blender 5.2, MPFB 2.0.17 and rig schema `110`. Contributors install
  them into MPFB by hand; there is no installation script. Character-specific presets are supplied and installed by
  their author.
- **Installed preset binding.** Every run resolves the preset through the enabled MPFB extension's own location
  service, so it reads the same installed file MPFB builds from, and records its name, path and digest in the run's
  ownership evidence. A missing installed preset fails with installation guidance.
- **Blender.** The wrapper command honours `BLENDER_BIN`.

## Generation Pipeline

Generation runs in background Blender in a fixed order, because each stage depends on the topology and bones the one
before it leaves:

1. **Build and export.** MPFB creates the human from the preset and makes its export copy, with ARKit face units,
   visemes and baked shape keys.
2. **Bake subdivision** into the export meshes (see [Subdivision Baking](#subdivision-baking)).
3. **Snapshot memberships.** Record every export vertex's complete physical group membership, zero-weight keys
   included, before any cleanup.
4. **Name and rig.** Rename exported objects to the configured character name, so no downstream asset depends on
   preset or legacy names, and re-parent each hand onto its twist helper.
5. **Author forearm weights** (see [Forearm-Twist Weights](#forearm-twist-weights)) and write their evidence files
   beside the output.
6. **Save and externalise.** Save to the final path, then unpack textures beside it, so the `.blend` is portable.
   Configure the project HDRI world afterwards, so the shared HDRI is not copied locally.
7. **Colliders** from the saved neutral character (see [Colliders](#colliders)).
8. **Animations.** Reopen the character and add each configured animation source (see [Animations](#animations)).
9. **Authored rest.** Add `AuthoredT` (see [Authored Rest](#authored-rest)), save, write the ownership evidence and
   update existing import sidecars (see [Godot Import](#godot-import)).

Blender-side tooling never serialises Godot scenes or resources, and never invents Godot UIDs, remaps, dependencies
or imported-scene metadata.

## Subdivision Baking

MPFB export copies carry subdivision modifiers that only render at level 1, and the importer applies no modifiers, so
exported meshes would otherwise be raw low-resolution geometry. Applying the modifiers is not an option: Blender cannot
apply subdivision to a mesh with shape keys, which would destroy the ARKit and viseme blendshapes.

- **Evaluate, then rebuild.** The baker evaluates each mesh through the dependency graph at its render level, keeping
  vertex groups, UVs and materials, and rebuilds every shape key on the subdivided mesh from full per-vertex deltas
  against the basis, with its name, order, value, mute, range and the active index.
- **Scope.** Only subdivision modifiers with a positive render level are consumed and removed. Other modifiers, such
  as armature and mask, are disabled for evaluation, then restored and left live.
- **Placement.** Baking runs straight after the export copy and before the membership snapshot, so weights,
  manifests and colliders all see the final topology.
- **Fail closed.** It requires object mode, refuses absolute shape keys, and fails when the vertex count did not grow
  or rebuilt keys differ in count, name or order.

## Forearm-Twist Weights

Each side gets exactly one twist helper between lower arm and hand, the chain `LowerArm → ForearmTwist → Hand`, placed
deterministically from the installed generic sources and wrist geometry, never tuned per character. Helpers stay
deform-only and outside the humanoid profile, bone map and retargeting. Inserting helpers shifts bone order, so
regenerating a character refreshes the stored `BoneAttachment3D` indices in its templates, keeping each index in step
with its bone name (not yet; see [Current Gaps](#current-gaps)).

Weights are authored from what the export actually contains, not inferred:

- **Protect ambiguity.** Before mirrored cleanup, a source vertex weighted on both physical sides keeps both
  assignments. Suffix, small weight or position alone never prove exporter contamination; cleanup removes a
  counterpart only with independent evidence, and makes no speculative transfer.
- **Axial authoring.** After cleanup, eligibility is recensused and a conserved lower-arm, helper and hand pool is
  redistributed along the forearm axis. An anchor without original positive weight gains none: its share
  concentrates on the helper, so a handless sleeve ends on the helper rather than inventing hand weight.
- **Reference snapshot.** The authored distribution, clamped to the storable range as Blender clamps on write, is
  frozen as the reference that ownership and import validation compare against.
- **Zero memberships.** Every original zero-weight membership survives to the saved file. The only exceptions are a
  zero helper membership promoted on an eligible same-side vertex, and an opposite-hand finger membership that
  independent evidence attributes to the exporter. A calculated zero never creates a membership.
- **Side-anchor rule.** An originally positive side key may reach zero only by authored concentration onto a side
  anchor: the helper within the pool, or the lone anchor at a boundary where the blend completes with no twist
  support. Comparisons are exact.

Evidence covers authored ownership and its equivalence to the reference. It does not prove runtime deformation
quality; [Player Body](../player-body.md#forearm-twist) owns visual approval.

## Colliders

- **Pairing.** The collider file is `<stem>.colliders.blend` beside the character, paired by filename stem.
- **Hulls.** They are generated from the character's body mesh in its neutral pose, after resetting armature and
  body pose, with outward-facing normals.
- **Clean output.** Animation actions and linked libraries are stripped, then the collider armature receives its own
  muted `AuthoredT`, built by the same procedure from the same rig as the main one, so colliders import with the
  same skeleton rest as the body. The action does not change hull geometry.

## Animations

- **Plain sources** are appended as local actions on the generated armature.
- **Rigify sources** are detected by a `<name>.rigify` object, or a single unique `*.rigify` object, so shared
  reference animation files work for any character name. Several unmatched candidates fail as ambiguous rather than
  being appended as plain actions.
- **Retarget and bake.** Rigify actions are retargeted and baked onto the generated armature. Source names may carry
  the legacy `-noexp` suffix, which is stripped, or already be final, without name collisions.
- **Persistence.** Source files persist their actions through fake users or muted NLA references, not an active
  action alone. Source and baked actions must be multi-frame, keyed and not static; a rest-only action fails, naming
  it.
- **Cleanup.** Rigify source objects and actions are removed, leaving only persisted local and baked actions.

## Authored Rest

`AuthoredT` is a static action on the generated armature: the T-pose body with natural MakeHuman hands. Godot loads it
as the skeleton rest, so native retargeting and every rest-dependent consumer share one rest.

- **Deterministic.** It is constructed from the generated rig without posing the live armature, in each bone's native
  rotation mode, with every location, rotation and scale channel keyed.
- **Non-invasive.** It never replaces an existing `AuthoredT` and leaves the active action and playback unchanged.
  Modifiers stay unapplied.
- **Round trip.** Generation fails before saving if the keyed action does not reproduce the derived pose.
- **Migration.** A separate command adds it to an existing main or collider file in place.

## Godot Import

Sidecar tooling edits existing `.blend.import` files only. When Godot has not imported a file yet, it reports the
missing sidecar and tells the user to run Godot import and rerun the generator or updater.

- **Preserve.** Updates keep remaps, dependencies, UIDs, imported scene paths, animation subresources and unrelated
  importer settings, with empty or populated subresource blocks.
- **Main root.** The main sidecar sets the character root import: root type `CharacterBody3D`, root name from the
  configured name, the UID-backed character root script (see [Character Root](../characters.md#character-root)) and
  the post-import script `res://assets/characters/import/character_import.gd`. Collider sidecars receive neither.
- **Skeleton recipe.** Every main skeleton entry, and the collider `PATH:Ragdoll/Skeleton3D` entry, carries the
  MakeHuman bone map, silhouette correction off with no filter key, and the rest loaded from `AuthoredT` mid-action.
  The main sidecar keeps modifiers off. Existing skeleton entries, including legacy-named ones, are updated in place;
  without one, the configured-name skeleton path is used.
- **Post-import.** The main post-import script runs focused modules: one builds the `eyes` animation library the eye
  and face systems need; another, once the collider import exists, creates or refreshes `<stem>_colliders.tscn` and
  `body_collider_profile.tres` deterministically, byte-identical across reimports.
- **Guard.** If the collider sidecar exists but its skeleton entry deviates from the recipe, the collider module fails
  loudly, names the sidecar and the updater-then-reimport remedy, and skips wrapper and profile generation.
- **Check.** An on-demand check validates main and collider sidecars against the recipe and exits non-zero with
  per-file results.
- **Out of scope.** Assigning templates and collider profiles to role scenes is the
  [scene installers'](../runtime-foundations/scene-installers.md) job, not the generator's.

## Current Gaps

- **Bone-binding indices.** Regeneration does not refresh stored `BoneAttachment3D` indices (see
  [Forearm-Twist Weights](#forearm-twist-weights)). Today a separate template-maintenance command refreshes them,
  and a read-only check confirms each index agrees with its bone name.

## Key Decisions

- **Bake, don't apply.** Evaluating through the dependency graph keeps shape keys that modifier application would
  destroy, and leaves the importer's no-modifier setting intact.
- **Bake before snapshot.** Every weight and collider contract is defined on the final topology; baking later would
  invalidate the membership comparison.
- **Evidence over heuristics.** Suffix, weight and position cannot tell exporter noise from intent, so ambiguous
  weights are protected and only independently attributed ones change.
- **Edit sidecars, never fabricate them.** Godot owns UIDs and import data; the generator only adjusts what Godot
  created, so imports stay consistent with the editor.
- **Rest as data.** Authoring `AuthoredT` as an action that the importer loads, instead of reposing the rig, keeps
  modifiers and existing animation untouched and makes the rest reproducible.

## Constraints

- Protected inputs: installed MPFB presets and rig sources, and configured animation sources, are read, never
  written. The generator writes only the configured output, its collider pair, their evidence files and edits to
  existing import sidecars.
- The configuration stays at four fields; new behaviour needs no new field or manual step.
- Generated `.blend` files and imports are never edited by hand; fixes go through the generator or its commands.
- Collider and main outputs stay paired by stem.

## External Dependencies

- **Blender 5.2 with MPFB 2.0.17**: character creation, export copy, retargeting and baking.
- **Godot**: import, the post-import scripts and the scene they produce.

## Verification

- Configuration validation rejects extra or missing fields and unsafe paths.
- Generated characters carry configured names, one twist helper per side with the re-parented chain, persisted
  multi-frame actions and `AuthoredT` that reproduces the derived rest when the saved file is reopened.
- The baker subdivides meshes, keeps every shape key and data layer, leaves no subdivision modifier and fails closed
  on each guard; collider output is unchanged by baking.
- Saved memberships match the export snapshot except the permitted promotions and attributed removals; protected
  maps survive intact.
- Sidecar updates preserve unrelated data and apply the root and skeleton recipe only where specified; the check and
  the collider guard fail on each deviation.
- Repeated imports of a healthy collider sidecar leave wrapper and profile assets byte-identical.
