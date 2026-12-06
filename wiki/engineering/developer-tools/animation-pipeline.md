# Developer Tools: Animation Pipeline

This page belongs to [Developer Tools](index.md). It covers how the animation pipeline protects Kimodo authoring
inputs, exports native idle clips, ingests and publishes reviewed locomotion sources, and exports the MotionBricks
runtime data. The [Animation Pipeline README](../../../tools/animation-pipeline/README.md) is the manual; the
[animation asset guide](../../../game/assets/animations/README.md) is the author's guide.

Runtime use of this content belongs elsewhere: [Character Movement](../character-movement.md#locomotion-sources) owns
roles, variants, stages, phase and dynamic windows, and the
[shared motion runtime](../player-movement.md#shared-motion-runtime) owns conversion, presentation and feedback. The
pipeline's job is to deliver truthful content and provenance for them, never proof that motion looks right at
runtime.

## Sources and Derivatives

The pipeline separates what people author from what tools produce, so a generated file can never quietly stand in for
a source.

- **Protected sources.** Under `game/assets/animations/authoring/`: the clean `Kimodo_Source` rig (no actions,
  meshes or materials), the character-neutral locomotion template, the read-only monolithic bootstrap input, and each
  character's calibrated retarget setup under `reference/<character>/`. Dedicated inputs, such as idle sources and
  reviewed takes with their review records, sit in ignored `source/` children beside their outputs.
- **Preservation.** Tools never save over a protected source. The fixed rig and template are bound to approved
  baseline digests; other inputs are hashed before and after each use. Replacing a fixed source needs deliberate
  baseline re-approval with coordinated path, validation and test updates. Retiring the monolithic input needs an
  approved replacement for every extraction and provenance dependency.
- **Derivatives.** Workspaces, staged copies, published reviewed sources and sets, MotionBricks exports, native idle
  clips and reports are derivatives. They keep truthful lineage but never replace a source because they hold similar
  data.
- **Missing inputs** fail clearly; a tool never falls back to a derivative. Source checks (path ownership,
  structure, digests, provenance) stay separate from behavioural tests, which use synthetic fixtures.
- **No upstream samples.** Evaluation-only upstream motions are never used as content.

## Calibrated Setups

A character's approved retarget setup is the unit of calibration reuse. Workspace composition, idle-source staging and
idle export work on a byte-verified copy of it, never the original.

- **Parity gate.** Every bake checks the setup copy against the approved baseline digests and a fingerprint of its
  calibration: helper rest and pose basis, roll and constraint mute state. A deviation is refused as a calibration
  failure that names the drifted helper or constraint, not as opaque byte drift.
- **Per character.** Each character records its own calibration and approval; adding or checking one never changes
  another's baseline. Matching root motion does not prove limb calibration.
- **Explicit targets.** Processing takes explicit target-rig and asset-root parameters and validates the resolved rig.
- **Reuse.** Using one character's source on another is explicit and validated: remaining tracks must bind and tracks
  for absent bones must do nothing. Automated setup transplantation is not supported.
- **Preview scale.** A setup may scale its reference model uniformly for comparison with the SOMA skeleton. That is
  not calibration, and export restores the character's real scale.

## Native Idle Clips

Catalogue idles (see [Animation Catalogue](../character-movement.md#animation-catalogue)) are native Godot animations
on the reference skeleton, exported from either a Kimodo source through the calibrated setup or a control rig such as
Rigify. Both paths share one exporter in three stages:

1. **Sample.** Blender samples the evaluated reference armature's deform bones at every frame, exactly what the author
   previews. The Kimodo path first passes the parity gate, binds the animated source action (slotted actions
   included) and refuses one that animates the calibration helpers. Either path refuses a result that is one frozen
   pose: keys spanning a duration do not prove motion.
2. **Build.** Godot, through external GDScript, converts the samples to local poses on the imported skeleton,
   recovering the importer's per-bone axis changes and verifying the rig scale. Bones the rig lacks, such as the
   twist helpers, stay at rest. It reloads the staged clip, checks that every mapped track binds on each requested
   skeleton, and records how far the clip's joints sit from the Blender preview.
3. **Publish.** Only after both stages succeed is the clip replaced atomically, keeping an existing resource UID.

Clips must live inside `game/`, outside authoring directories. The exporter writes the clip only; descriptors are
written by hand and checked by the variant validator.

**Idle-source staging** copies the setup, appends one animated Kimodo-space idle action from a donor file, rechecks
parity, and publishes the new source transactionally to the variant's ignored `source/` directory. It refuses to
overwrite an existing idle source and never writes to the donor or bootstrap inputs.

## Reviewed Locomotion Sources

Locomotion reaches runtime only as reviewed source sets. The repository supplies ingestion and publication, not
generation: source creation is external and owned by the artist.

### Source Production

- **One continuous take** per complete variant holds all eight Character Movement roles, each starting and ending in
  the variant's local reference posture through whole-pose placement: the pose is kept while the root follows each
  boundary's declared position and facing. Mirrors and reversed playback are not substitutes. A reviewed subset may
  support implementation work without claiming completeness.
- **Declared before creation.** The artist declares each role's intended cycles, acquisition and settling allowances,
  middle usable ranges and representative-speed intervals. Tools never pick favourable windows or shift a failed
  range; a deliberate revision is a new source and review, not a retroactive pass.
- **Provenance.** Record source, variant and posture, reference identity, roles, timing, constraints, trajectories and
  any known prompts and settings. Generator provenance is never invented for hand-authored actions. Short literal
  prompts are preferred; constraints carry spatial requirements.
- **Human approval.** A reviewer approves the full relevant window on the canonical source and a reference-character
  preview, bound to the source hash, action identity and accepted ranges. Boundary agreement, prompt wording and
  integrity checks cannot admit motion. Rejected takes and reports are kept. Previews follow the runtime's visual
  authority: Godot native playback, or a Blender preview shown to match it.
- **Defaults.** Feminine and masculine defaults are styles, feminine first, not claims about sex. Final default
  acceptance needs both, with previews; the masculine gap is tracked in
  [Character Movement](../character-movement.md#current-gaps).

### Ingestion

A maintained command ingests any approved Blender action from a small versioned descriptor and a separate approval
record, with no generation receipt.

- **Read-only evaluation.** It evaluates the original canonical Kimodo/SOMA poses without saving, rebaking or a
  MakeHuman round trip, and validates the source against the published canonical skeleton identity (joint names,
  parents and rest).
- **Representation only.** Changes are limited to coordinate, rest-orientation, parent-local and quaternion
  representation. The root is the evaluated hips. Nothing repairs gait, plants feet, invents steps, stitches seams or
  teleports endpoints; unsupported units, rates or non-rigid transforms are refused rather than guessed.
- **Full chronology.** Every sample is kept in order. Roles are ranges over the take, so windows of four consecutive
  30 Hz frames never cross unrelated role boundaries.
- **Measured, not intended.** Physical reference velocity, speed and facing progression are measured over the
  representative interval, separately from local velocity and from declared travel and phase. Stationary turns get no
  invented forward speed.
- **Integrity checks** reject non-finite data, unsupported skeletons, coordinates or rates, invalid ranges, mismatched
  identity and incomplete coverage for a claimed complete variant.

### Cycles

Cycles are identified by hand from actual source motion; there is no cycle-finding or repair tooling. Bounds, period,
endpoint convention and accumulated travel and facing are frozen before a raw repeated-sampling trial, which runs
without boundary processing. Boundary discrepancies are measured diagnostically; Character Movement's wrapped sampling
and actual-rig evidence decide cyclic use. Repetition metadata stays explicitly experimental until admitted.
Boundary processing is an optional fallback when discrepancies visibly harm generated motion: done in external
authoring, reviewed, and re-ingested as a new revision. Undeclared content runs out truthfully, never wrapped silently.

### Publication

- **One destination at a time.** Each publish validates, writes a staged copy, reads it back and atomically replaces
  one file; a failure keeps the previous bytes. Inputs and evidence can never be destinations.
- **Sets.** A set binds role windows from one or more reviewed bundles by hash, without merging their frame numbers
  or identities, and requires all eight roles of a variant stage. An incomplete selection is refused.
- **Coordinated switches.** There is no multi-file transaction: a set and its angular sidecar are replaced together,
  with consumers stopped. A live bundle is never overwritten; a new named bundle is published and the set switched.
- **Replay.** The shipped feminine source can be re-ingested in scratch space and compared against its published
  payload, which proves ingestion reproducibility, not motion quality or its historical review.

## MotionBricks Exports

Two read-only exporters produce the shared runtime rig data in `game/assets/animations/motionbricks/`:

- **Canonical skeleton.** One reads the calibrated setup and publishes the SOMA skeleton's names, parents and rests,
  the Blender source rests and input hashes. It publishes no clips or idle samples and no handmade calibration rows;
  publication validation rejects them.
- **Model frames.** The other exports the named SOMA joint frame offsets from the approved Kimodo installation, not
  evaluation motions or a substitute rest.
- **Source rests.** A Godot script derives each reference rig's native source rest from the F6 donor's rest table and
  the current imported body (see [Native Presentation](../player-movement.md#native-presentation)).

Each export validates before writing and replaces its destination atomically. Model weights are provisioned
separately (see [Content and Licensing](../player-movement.md#content-and-licensing)); the README links their setup
rather than bundling them.

## Validation Tools

- **Variant validator.** A headless Godot command runs the same descriptor and composition validation as catalogue
  loading, on descriptors and composed templates, without starting a character scene or writing files.
- **Motion frame oracles.** Commands regenerate the integration tests' expected frame conversions from Blender and
  Kimodo independently of the C# runtime, for deliberate fixture updates only.

## Key Decisions

- **Ingest, don't generate.** Source creation and artistic review stay with people; the repository proves identity,
  integrity and provenance. A generation runner would invite regenerating motion to hide runtime faults.
- **Approval bound to bytes.** Tying review to source hash, action and ranges makes any edit a new review, so an
  approved label cannot drift onto changed motion.
- **Representation changes only.** Cleanup that touches gait or contact would hide source problems and blur what was
  reviewed; problems are fixed in authoring and re-reviewed.
- **Parity by fingerprint.** Fingerprinting calibration state names what drifted, where a byte hash alone only says
  something did.
- **Native idle clips.** Exporting idles as Godot animations on the real skeleton makes the author's Blender preview
  and runtime playback agree, without a runtime conversion step.

## Constraints

- Protected sources and setups are never modified; failed processing leaves prior outputs and no partial result.
- Generated data is never hand-edited to hide a mismatch; unknown or contradictory bindings fail.
- Tooling publishes no stitch tables or seam-repair data; Character Movement owns runtime sampling.
- A delivered output loads from a clean checkout with documented prerequisites, not an undocumented local cache.
- Processing costs are measured diagnostically, never as new gates.

## External Dependencies

- **Blender**: source evaluation, idle sampling, ingestion and the skeleton export.
- **Kimodo**: the SOMA 77-joint skeleton definition and frame offsets, in an approved Python environment.
- **Godot (`godot-mono`)**: native clip building, source-rest derivation and variant validation, as external
  GDScript.

## Verification

- Source checks prove path ownership, baseline and before-and-after digests, provenance and clear missing-input
  failures; idle-source staging refuses to overwrite and publishes under the variant's ignored `source/`.
- The parity gate refuses calibration drift and names it; absent-bone reuse binds safely.
- Idle export refuses frozen results and helper-animating actions, keeps a clip's UID and leaves the previous clip on
  any failure.
- Ingestion rejects each integrity failure, keeps full ordered samples and binds approval to hash, action and ranges;
  publication preserves prior outputs and refuses unreviewed or incomplete sources.
- MotionBricks exports carry canonical identity, model frames and provenance only, with no calibration rows or idle
  samples, and loading needs only the reviewed set, its angular sidecar, the exports and variant descriptors.
- Real selected content and consumer loading are checked as well as synthetic fixtures; gaps are reported as gaps.
