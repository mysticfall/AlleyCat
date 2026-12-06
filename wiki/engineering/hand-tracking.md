# Hand Tracking

## Overview

Hand tracking connects the game to the XR runtime and lets the player use optically tracked hands instead of
controllers. An XR manager selects and starts a runtime behind one runtime-agnostic contract, which also serves the
origin, camera and controllers other areas use. On top of it, a bilateral mode arbiter commits both hands to either
controllers or optical tracking; the optical wrist feeds the existing hand-target pipeline; a player-only skeleton
modifier retargets tracked finger rotations onto the avatar through constrained anatomical models; and a per-hand
presentation arbiter hands finger control to authored grip poses around optical grabs. The same anatomical
projection supplies the measurements that optical grab recognition consumes. The experience it must deliver is on
the [Hand Tracking game page](../game/hand-tracking.md).

## Design

### Parts

| Part                          | Role                                                                                     |
|-------------------------------|------------------------------------------------------------------------------------------|
| XR manager                    | Chooses the runtime scene, starts it and publishes startup state and runtime events.     |
| `IXRRuntime`                  | Runtime contract: origin, camera, controllers, hand-pose mode, sources and joints.       |
| OpenXR runtime                | The production runtime over Godot's OpenXR interface and hand trackers.                  |
| Mock runtime                  | Deterministic runtime for integration tests, with hooks to inject every input.           |
| Observation policy            | Classifies each side's runtime signals as a controller, optical or ambiguous proposal.   |
| Mode arbiter                  | Commits the one global hand-pose mode from both sides' proposals.                        |
| Hand-pose sources             | Per-side calibrated wrist for the committed mode, with freeze on optical loss.           |
| Hand-joint provider           | Gated optical joint samples for finger retargeting and grab recognition.                 |
| Finger retargeting modifier   | Writes the 30 canonical finger bones from tracked joints in optical mode.                |
| Shared finger projection      | Turns raw joint samples into destination-local finger rotations for both consumers.      |
| Calibration profile           | Project-owned source neutrals and thumb response records for one headset and runtime.    |
| Presentation arbiter          | Per-hand record of whether live tracking, a pending grab or a held grab owns the fingers. |

### XR Runtime Boundary

The XR manager is a global service (see [Global Scene](runtime-foundations/index.md#global-scene)). On ready it
instantiates exactly one runtime root from an exported scene: the OpenXR scene normally, the mock scene under
integration tests. Startup asks the runtime to initialise with the UI viewport, which the runtime composites as an
in-headset panel, and a refresh-rate cap. The manager records whether initialisation was attempted and whether it
succeeded, then emits an initialised signal with the result. Consumers that subscribe late read the recorded state
instead of waiting for the signal (see [Game Shell](game-shell.md) and
[Player Body](player-body.md#player-vr-integration)).

Gameplay reaches XR only through the manager and `IXRRuntime`: origin and world scale, camera, both hand
controllers with their action events and calibrated hand-position marker, the committed hand-pose mode with its
change event, per-side hand-pose sources, the optical joint provider and pose recentring. The manager re-emits
recentring and mode changes as its own signals and owns the presentation arbiter, which exists as soon as the
manager does.

The OpenXR runtime fails initialisation when the OpenXR interface is not found or not initialised. When the runtime
does not support articulated hand tracking, it serves a controller-only surface: the mode is permanently
`Controller`, wrists come from the controller markers and the joint provider is empty. Otherwise optical mode is
available without any player setting.

### Hand-Pose Mode

One global mode, `Controller` or `Optical`, applies to both hands. It starts as `Controller`.

Each physics tick, before character IK samples hand sources, the runtime classifies both sides and evaluates the
arbiter once with the pair. A side proposes:

- **Optical** when its hand tracker has data and a fully tracked wrist, and either the runtime reports an
  unobstructed optical source or, when the runtime reports no source, the controller is untracked or bound to a
  hand-emulation interaction profile;
- **Controller** when the controller is tracked under a vendor controller profile and the hand tracker is absent,
  has no data, or reports a controller or untracked source;
- **Ambiguous** for every other combination.

Any combination neither test matches is ambiguous and leaves the mode unchanged. Examples: both sources live while
the runtime reports no data source and a vendor controller profile is bound; an emulation profile with no hand data;
neither source tracked; a wrist without full tracking; no profile bound yet at startup.

The arbiter commits a new mode only when both sides propose the same one. Disagreement, ambiguity or optical loss
retain the current mode, so loss while `Optical` freezes poses rather than switching. The mode-change event fires
exactly once per committed change and never from individual tracker callbacks. Returning to `Controller` ends the
optical session and clears the wrist caches.

There is no dwell or debounce: the mode commits on the first tick on which both sides agree. Bilateral agreement
and retention on ambiguity are what prevent flicker. How long a switch takes is therefore set by the runtime, by
when it starts or stops reporting hand data and rebinds interaction profiles. The only delay the game adds is the
rate-limited profile poll.

The profile heuristic exists because some runtimes, notably WiVRn, never report the hand data source and keep the
controller tracker alive from the hands through an emulated simple-controller profile. Profile identity, not
tracker liveness, separates a held controller from bare hands there. Profiles change rarely, which is why they are
polled rather than read every tick.

### Optical Wrist

In `Optical` mode each side captures its wrist every tick only when the tracker has data and both its wrist and
palm joints have actively tracked position and orientation. The calibrated wrist composes the palm-following tracker
node, whose transform the engine has already adjusted for origin, reference frame, recentring and world scale, with
the live palm-to-wrist offset and a per-side authored optical calibration anchor. World scale applies to each
translation exactly once, and the final basis is orthonormalised so an authored anchor cannot add scale or shear.

Optical anchors are separate full transforms because controller grip, OpenXR palm and wrist, IK target and imported
skeleton frames all differ; the controller hand-position anchors stay untouched. In `Controller` mode the source
returns the live controller anchor.

A failed or non-finite capture leaves the last valid wrist frozen in world space, so it stays put while the player
moves. Before the first capture of a session the source has no wrist, so the hand provider refuses. The calibrated
wrist enters the hand-target pipeline only as the fallback provider's source intent and then flows through
contributors, actuation, grab override and IK unchanged (see
[Player Body](player-body.md#target-pipeline)). A frozen optical wrist is published there as `FrozenTracking`
hand authority, which stays visibly authoritative until ownership changes.

### Finger Retargeting

One custom skeleton modifier, present only on the player template, covers both hands. It owns exactly the 30
canonical humanoid finger bones, 15 per side: thumb metacarpal, proximal and distal, and proximal, intermediate and
distal of the four fingers. It writes only complete parent-local rotations: never hand, wrist or arm bones,
positions, scale or global poses. It runs last among the skeleton modifiers, after hand copy, forearm twist and view
compensation (see [Player Body](player-body.md#modifier-pipeline)). It writes only in `Optical` mode; its enable flag
remains the normal Godot switch.

#### Sources

Each destination reads the rotation of its source joint relative to its anatomical parent:

- finger proximals from metacarpal to proximal, never from the wrist; intermediates and distals from their own
  parent segment;
- thumb metacarpal from the wrist, then proximal and distal from their parent segment.

The four finger metacarpals are source-only parents and are never written. A joint is accepted when the tracker has
data and both it and its parent have a finite transform with orientation tracked or valid; positions are never
consumed, so inferred positions don't matter. The relative rotation is compared with a per-joint source neutral from
the calibration profile, giving a delta that is normalised and aligned with identity. A zero delta must reproduce the
destination's neutral exactly. The thumb metacarpal is the exception: it reads the live relation directly (see
[Thumb Mapping](#thumb-mapping)).

#### Finger Mapping

The avatar can represent only some of what the tracker reports, so mapping keeps the representable motion and
discards the rest instead of fitting a full rotation:

- **Intermediate and distal joints** take only the signed twist of the delta about the source hinge axis. It is
  applied about one shared per-hand destination hinge, expressed in each bone's own neutral frame. Off-hinge swing
  and roll about the finger are dropped.
- **Proximal joints** take flexion and spread as one roll-free swing. The delta turns the source long axis, and
  that direction's long, palmward and hinge components are rebuilt along the destination hand frame's matching
  axes. The proximal then takes the shortest arc from its long axis to the result, so source roll never enters.

The destination hand frame comes from the skeleton's global rest when it binds: the long axis along the middle
finger, the hinge across the knuckles from little to index, and its sign chosen so positive flexion curls towards
the palm, agreeing with the natural bend of the four fingers. Before that, each finger chain is swung as a whole so
its proximal points along the middle finger, which removes the rig's rest fan while keeping each chain's own bend,
roll and curvature. These swung rests are the finger neutrals. The source frame is the delivered joint convention
of the Quest 3 and WiVRn profile, the same for both hands with no side-specific inversion.

#### Thumb Mapping

The thumb follows two Blender-authored single-frame hand poses instead of rest geometry: `Reset`, the natural thumb
neutral, and a soft fist, `Grab-pipe-10`. Their paths are exported settings. Binding reads them directly as
resources, requiring exactly one enabled rotation track with one key at time zero per required bone, and never plays,
registers or modifies them.

- **Neutrals** are the `Reset` keys, so a zero delta lands on the authored thumb pose whatever the imported rest is.
- **Proximal and distal** each take the delta's signed twist about the source hinge axis, applied about their own
  authored axis: the axis of the rotation from the `Reset` key to the fist key. They never share an axis, and the
  gain is exactly one.
- **Metacarpal** takes a roll-free bend-and-splay swing. Its frame, in `Reset` metacarpal space, has the
  direction to the thumb proximal as its long axis. The authored metacarpal axis, made perpendicular to it, is the
  splay axis, and their cross product is the bend axis.
- **Metacarpal input.** A palm plane from the `Reset` pose (knuckle centroid, knuckle span and palm normal) pairs
  the source wrist axes with destination hand axes through measured per-side signs. The live wrist-to-metacarpal
  direction is carried through this pairing and turned by a per-side neutral anchor from the profile, which lands
  the calibrated neutral on the long axis. Because the source neutral never enters, drift in it cannot shift the
  thumb. The metacarpal then takes the shortest arc from its long axis to that direction.
- **Opposition gain.** The swing angle is scaled by a gain that rises smoothly from one to a per-side ceiling. It
  rises only when the swing turns mostly about the splay axis and has a palmward bend component, which is
  opposition across the palm. The ceiling and the envelope's thresholds are profile records.
- The metacarpal's own roll is discarded, which is why a fist may keep an open thumb web.

No thumb or finger tip is ever synthesised. Finger distals share their hand's hinge; thumb distals use their own
authored axis.

#### Binding

Binding derives every neutral, frame, axis and thumb reference for both hands in one all-or-nothing transaction.
Each derivation has numeric gates for degenerate geometry: a too-narrow knuckle span, too little natural bend,
curvature directions that disagree, an ill-defined palm normal, authored axes that are too small or fail the
left-right mirror check. Any failure on either hand publishes nothing, so retargeting stays off for that skeleton;
there is no fallback basis. Caches rebuild only when the skeleton rebinds, and the per-frame path neither traverses
rest data nor allocates.

#### Calibration Profile

The profile is a versioned resource for one headset, runtime and reference avatar. The shipped default is the Quest
3 with WiVRn profile in `game/assets/xr/calibration/fingers_calibration_quest3.tres`. It holds:

- **Source neutrals**: 15 per side, one for every destination. Each is the tracker's parent-relative joint rotation
  when the real hand is in the neutral pose, so a neutral hand reproduces the avatar's neutral. They depend on the
  headset and runtime's joint delivery.
- **Metacarpal records** per side: the neutral anchor and the gain ceiling, plus the shared envelope thresholds.
  They depend on both the headset and the avatar, because the anchor absorbs the offset between the rig's thumb
  neutral and the tracker's.
- **Metadata**: schema and profile version, reference rig, headset, runtime and a provenance description, all
  required. Per-record destination neutrals are provenance only, and the legacy per-record gain and basis values
  must be identity.

Resolution is all-or-nothing: one missing, duplicate or malformed record, invalid metadata or a bad metacarpal
record rejects the whole profile. The player rig refuses to install without a complete valid profile. If the
profile still fails when an optical session starts, every finger stays on its entry snapshot. Values resolve on
each optical-mode entry and stay fixed for the session.

A new avatar needs nothing from the profile for its fingers, whose neutrals and frames come from its rest. Its
thumb needs `Reset` and fist poses authored for it; the metacarpal records carry over unchanged. A new headset or
runtime needs new source neutrals and metacarpal records.

#### Freeze and Session

Entering optical mode snapshots the current authored finger rotations as the freeze cache; no mapping uses it. Each
written rotation is kept on the previous write's quaternion hemisphere and then cached. A destination without a
usable sample reapplies its cached rotation, following its direct source dependencies:

- finger chains: an invalid metacarpal freezes the proximal; an invalid proximal, the proximal and intermediate; an
  invalid intermediate, the intermediate and distal; an invalid distal, the distal;
- thumb: an invalid wrist or metacarpal freezes the metacarpal and proximal; an invalid proximal, the proximal and
  distal; an invalid distal, the distal.

Unrelated chains and the other hand stay live, and whole-hand loss freezes that hand. Leaving optical mode writes
nothing and clears the cache, so the authored pose regains control at once.

### Grab Presentation

The presentation arbiter holds one record per hand: live tracking, pending assistance or held, with the grab's
authored reference animation and an owner token of side, publishing hand-pose behaviour and grab generation. The
hand component of [Touch And Grabbing](touch-and-grabbing/grab-lifecycle.md#hand-component) is its only writer.
Publishing pending assistance replaces the side's record; promoting to held or clearing succeeds only for the current
owner, so stale or unrelated cleanup cannot revoke another publication. Only optical-originated grabs publish;
controller grabs keep their usual presentation.

The modifier reads the record before writing each hand and reacts to each change:

1. **Pending assistance.** It blends from the last written pose to the candidate's authored reference, then keeps
   writing the reference for the rest of the approach.
2. **Commit.** It keeps writing the reference until the authored pose controller reports, for the same owner and
   reference, the intended weight and an evaluated pose. Only then does it stop writing that hand. A minimum blend
   window matches the hand-pose controller's transition time.
3. **Held.** It performs no writes, and the authored animation owns the fingers.
4. **Release or cancel.** It blends from the current pose back to the live projected tracking. Destinations without
   a valid projection hold, and when the whole hand is lost the blend's clock stops until valid samples return.

Throughout, the raw joints keep being sampled for recognition, and presentation is never read back for it.

### Grab Recognition Support

Optical grab and release are recognised in the input layer, only in `Optical` mode, with routing, provenance and
pause handling defined in [Grab Input](touch-and-grabbing/grab-input.md) and the lifecycle in
[Grab Lifecycle](touch-and-grabbing/grab-lifecycle.md). The approach target, when the object starts following,
obstructed approaches, reach and choosing between several reachable grab points belong to
[Touch And Grabbing](touch-and-grabbing/index.md) as well. This area supplies what recognition measures:

- **Shared projection.** The raw joints of the hand pass through the same projection the modifier writes with, so
  recognition compares destination-local rotations. It is independent of wrist pose, world transform and approach
  direction. Raw OpenXR rotations are never compared with animation keys.
- **Power-grip profile.** Each eligible candidate's grip animation is sampled immutably for its side. Each finger
  destination's reference articulation from neutral gives an axis and angle. Destinations that barely move are
  dropped, and weights follow each finger's share of the total articulation.
- **Progress.** Live progress per destination is its signed twist about the reference axis over the reference angle:
  zero at neutral, one at the grip, above one when over-clenched and negative when opening away. Each finger's
  value is the weighted mean of its tracked destinations, and the hand's score is the weighted mean of the fingers.
  Over-clenching therefore never reads as opening, and one finger cannot dominate.
- **Partial tracking.** Untracked destinations and fingers drop out and the remaining weights renormalise, so the
  tracked fingers still decide. If less than half the featured finger weight is tracked, there is no decision that
  tick and the hold timer restarts.
- **Thresholds and hold time.** These feel-defining defaults are tunable, but the release threshold must stay
  below the grab threshold:
  - a hand not holding anything grabs once its score closes past 0.75;
  - a pending or held hand releases once its score opens below 0.55;
  - each decision must hold for 0.10 seconds, and grabbing also needs the same candidate selected throughout.

  Between the two thresholds nothing happens and the timer restarts, so a hand that is merely less tight never
  lets go.
- **Which grip is measured.** Before a grab, the score is measured against the currently selected candidate's
  grip. Once pending or held, it is measured against the active grab's own grip, and the live candidate is ignored.
- **Loss and recovery.** When recognition can't decide or can't run, there is no synthetic release. A pending
  grab is cancelled; a held grab stays held, and release needs a fresh hold interval once tracking returns. Any
  change in the hand's grab state also restarts the timer.
- **Strategies.** A candidate-keyed resolver picks the recognition strategy without branching on grab-point types.
  Only the power grip exists; a precision strategy must fit without structural change.

Recognition, assistance and playback all use the same validated candidate animation instance, never one found by
name, path or side. Profile caches are valid only for that instance, hand binding and configuration.

### Interfaces

- **`IXRRuntime` and the XR manager.** Origin, camera, controllers, recentring, the committed mode and its change
  event, per-side sources and the joint provider. The initialised signal and recorded state support late
  subscribers.
- **`IXRHandController`.** Controller action events and the calibrated hand-position marker, unchanged by mode.
- **`IXRHandPoseSource`.** The committed mode, latest observation, whether the wrist is frozen, and the calibrated
  world wrist; refuses until the session's first optical capture.
- **`IXRHandJointProvider`.** One gated sample per joint and tick, with tracker-local and world transforms, flags
  and a rejection reason. Raw samples remain available while a held grab suppresses that hand's presentation. A
  missing sample never implies an open hand or a fresh recognition.
- **`IOpticalGrabPresentationArbiter`.** The per-hand presentation record and its owner-checked transitions.
- **Shared projection.** Destination-local finger rotations per side with per-destination validity, plus the
  effective neutrals for profile derivation.

## Key Decisions

- **One bilateral mode.** Per-hand mixed sources would mismatch calibration and hand ownership; requiring both hands
  to agree, and retaining the mode on doubt, stops flip-flopping.
- **Freeze, don't fall back.** On optical loss the wrist and fingers hold their last valid pose rather than
  switching source, which would make the hand jump.
- **Tick evaluation in physics.** The target pipeline samples in physics, and the runtime lives under the global
  manager, so evaluating there gives IK one consistent bilateral sample each tick.
- **Constrained transfer, not a full fit.** Off-hinge and roll components the avatar cannot represent accumulate
  into visible twist and splay over repeated fists; dropping them keeps opening and closing repeatable.
- **Neutrals from the avatar, not the session.** Finger neutrals come from the bound rest and thumb neutrals from
  `Reset`; capturing them from the player's pose at mode entry would make results depend on how the hand was held.
- **Custom modifier.** Godot's built-in hand modifier writes the wrist bone and lacks source-relative filtering.
- **Authored thumb references.** The thumb's rest geometry gives no reliable axes; animator-authored neutral and
  fist poses define how the thumb should move.
- **Recognition shares the projection.** Comparing raw tracker rotations with animation keys mixes frames, and
  reading the rendered hand would see the assisted pose; one projection keeps writes and measurements consistent.
- **Owner-checked handoff.** Writes stop only after the authored pose is evaluated for the same reference and
  generation, so replacement and regrab never show a gap.

## Constraints

- Use only standard Godot OpenXR surfaces: the XR server, `XRHandTracker` and the left and right hand trackers. No
  Meta toolkit, vendor plugin or runtime hand meshes.
- The modifier writes only the 30 finger bones, rotation only, and runs last. Only the player template has it.
- Nothing in this area mutates authored animation resources. Only the hand-pose controller changes its own pose slot
  and blend parameters.
- Binding is transactional and fails closed; missing data freezes a destination and never falls back to an
  unnormalised direct copy.
- All mode, wrist and joint state comes from one evaluation per physics tick, on the main thread.
- Controller-mode play must keep working on runtimes without hand tracking, with no errors.
- Production keeps ordinary warnings only: no runtime traces, probes or fitting.

## External Dependencies

- **Godot OpenXR**: the XR interface, session and recentring events, controller trackers and interaction profiles,
  and the articulated hand trackers.
- **OpenXR runtime**: tested on Meta Quest 3 streamed through WiVRn; the calibration profile is specific to it.
- **Authored hand poses**: the `Reset` and `Grab-pipe-10` thumb references, and each grab point's grip animation
  (see [Grab Points](touch-and-grabbing/grab-points.md#candidates)).
- **Character skeleton**: the humanoid profile's finger bones on the player template (see
  [Humanoid Skeleton](characters.md#humanoid-skeleton)).

## Verification

- The mode follows the arbitration rules for every proposal pair, including retention on disagreement, ambiguity and
  optical loss, and the change event fires once per change.
- Mock runtime hooks drive mode changes and valid, invalid, lost and recovered joint and wrist samples without
  hardware, and recovery fabricates neither a grip nor a grab.
- The calibrated wrist applies origin, reference frame, recentring and world scale exactly once; a lost wrist stays
  fixed in world space and is published as frozen tracking.
- Zero deltas reproduce every finger and thumb neutral exactly on both hands, and thumb neutrals equal the `Reset`
  keys even on a rig whose rest differs.
- Hinge joints take signed flexion only; roll and off-hinge input change nothing; proximal swings carry flexion and
  spread and ignore roll; thumb axes match the authored references and mirror between hands.
- Every binding gate and malformed reference fails the whole binding with no finger writes, and any missing or
  malformed profile record rejects the whole profile.
- The freeze ladders hold joint by joint, with unrelated chains and the other hand live.
- The modifier writes nothing outside optical mode or on a held hand, and leaving optical mode restores the authored
  pose at once.
- Pending assistance, commit handoff, release blend and loss-frozen blends behave as described, and stale owners
  cannot revoke or promote another publication.
- Recognition is invariant to wrist and world pose, needs a candidate, resets on candidate change, ignores
  over-clench and single-finger variation, and treats spherical and cylindrical grab points alike.
- A manual hardware checklist covers what automated tests cannot see: natural poses, repeated fists and grabbing
  (`game/tests/xr/optical_hand_tracking_smoke_checklist.md`).
