# Touch And Grabbing

## Overview

Touch and grabbing lets character hands take hold of objects and lets every body sense contact. Grabbable objects
own grab points that answer one question: given this hand, where would it take hold, and with which grip pose? A
hand component turns the best answer into a two-phase grab: the hand approaches while the object stays still, then
commits once its bone has actually arrived, parents a loose object or stays pinned to a fixed one, and restores
everything on release. An input layer routes controller grab buttons and optical grip recognition into that one
lifecycle, with per-hand provenance, mode-switch retirement and pause reconciliation. Separately, a receiver-framed
contact system senses and classifies touch on character bodies and opted-in surfaces, a small source and receiver API
carries hand impacts to props and body parts, and a physics chain provides a stable articulated prop. The experience
it must deliver is on the [Touch And Grabbing game page](../../game/touch-and-grabbing.md).

## Design

### Parts

| Part                     | Role                                                                                  |
|--------------------------|---------------------------------------------------------------------------------------|
| `IGrabbable`             | A component holder that offers grab candidates and guards ownership at commit.        |
| `IGrabPoint`             | A grab-point component: evaluates reach and palm facing, returns a candidate or none. |
| `GrabPointCandidate`     | Immutable answer: hand target, grab-point frame, offsets, distance, grip pose.        |
| Grab-point shapes        | Spherical and cylindrical grab points, with editor gizmos.                            |
| Grabbable holders        | A rigid-body holder that suspends physics while held, and a plain node holder.        |
| Hand component           | One per hand: discovery, approach, commit, hold, release and the hand-pose layer.     |
| Grab target provider     | The hand's IK provider that drives the approach and returns to tracking afterwards.   |
| Controller grab bridge   | Turns controller grip edges into grabs and releases; reconciles them after pause.     |
| Optical grab coordinator | Turns optical grip recognition into grabs and releases; retires grabs on mode change. |
| Physical interaction API | Tagged sources and receivers that turn contact into an interaction; impact only.      |
| `ContactSource`          | Sweeper: moves query shapes, reports raw contacts to the bodies it touches.           |
| `ContactMonitor`         | Per-character hub: raw contact lifecycle, classification, `ContactEvent` emission.    |
| Contact regions          | Named annotation volumes on bones that refine where contact landed.                   |
| Physics chain            | A generated chain of linked rigid bodies with limited joints and end attachments.     |

The grab and contact halves are independent: grabbing is intentional and never inferred from contact, and contact
sensing never depends on grabbing.

### Pages

- [Grab Points](grab-points.md): the grabbable and grab-point contract, candidates, ranking, occupancy, commit-time
  freshness, the spherical and cylindrical points, offsets and authoring.
- [Grab Lifecycle](grab-lifecycle.md): discovery, the approach, commit gates, bounded abandonment, holding loose and
  fixed objects, held collision, throwing, release and the hand-pose layer.
- [Grab Input](grab-input.md): controller and optical routing, provenance, mode-switch retirement and pause
  reconciliation.
- [Contact And Physics](contact-and-physics.md): the physical interaction API, contact sensing and classification,
  regions, the direction for physical response, and the physics chain.

### Interfaces

- **`IGrabbable` and `IGrabPoint`.** The author and extension surface for grabbable content. New grab-point shapes
  and holder kinds plug in here without changes to hands or input.
- **`GrabPointCandidate`.** Carries the validated, side-specific grip reference that Hand Tracking samples for
  optical recognition and assistance, and the name of the recognition strategy to use (see
  [Grab Recognition Support](../hand-tracking.md#grab-recognition-support)). The same instance serves recognition,
  assistance and playback.
- **`IHand` and `IHasHands`.** The public hand contract: side, the held object, grab and release, and resolution of
  exactly one hand per side.
- **`IHandGrabLifecycle`.** The narrow seam input layers use: lifecycle state (none, pending or held), the grab's
  input provenance, the active grip reference and strategy, the last abandonment reason, a side-effect-free
  observation of the current best candidate, beginning a grab with a provenance and cancelling a pending one.
- **Optical presentation publication.** For optical-originated grabs only, the hand publishes pending and held states
  to Hand Tracking's presentation arbiter under an owner token of side, hand instance and generation, and only that
  owner can promote or clear them (see [Grab Presentation](../hand-tracking.md#grab-presentation)).
- **Grab override.** While a grab owns the hand target, the hand-authority sample reports `Grab` authority (see
  [Target Pipeline](../player-body.md#target-pipeline)).
- **Approach protection.** A body under a pending approach is marked so the hand interaction channel neither impacts
  nor pushes it (see [Physical Body](../player-body.md#physical-body)).
- **Physical interaction.** `IPhysicalInteractionSource`, `IImpactPhysicalInteractionSource` and
  `IPhysicalInteractionReceiver`; generated body parts are receivers and their rig forwards each receipt with the bone
  and tag snapshot.
- **Contact events.** Each `ContactMonitor` raises immutable, self-describing `ContactEvent`s on classification
  transitions only, ready for future reaction, audio, haptic and perception consumers.

### Current Gaps

- **Held-object and foot sensing not shipped.** Contact sources work on held objects and feet, but no shipped prop or
  character carries one: only hands sense contact today (see
  [Contact Sources](contact-and-physics.md#contact-sources)).
- **Removal while held goes unnoticed.** A hand should let go cleanly when its held object leaves the scene (see
  [Release](grab-lifecycle.md#release)). Today nothing detects the removal: the hand stays held, and a fixed object's
  pin stays on, until the player lets go. Releasing a freed rigid-body holder then fails partway, because restoring
  its physics and velocity touches the freed body, which Godot's C# binding rejects. The hand's own state is already
  cleared by that point, so the error is raised after the hand has let go.
- **Closed hand re-grabs.** After a reach ends without a hold, the optical coordinator re-arms at once. A hand that
  stays closed over an eligible candidate grabs again after the ordinary hold interval, without opening first (see
  [Re-arming After A Grab Ends](grab-input.md#re-arming-after-a-grab-ends)).

## Key Decisions

- **Two phases, object still.** Moving the object to the hand, or letting tracked fingers touch it during the
  approach, knocks it about and breaks immersion. The hand comes to the object and the grab commits only on arrival.
- **Commit on the solved bone, not the IK target.** The IK target can sit at the goal while the arm falls short. Only
  the hand bone attachment shows where the hand really is, so a loose object commits only when that bone matches.
- **Bound the chase.** A command that keeps re-deriving its own compensation drifts beyond the arm; holding the last
  bounded command and abandoning with a reason keeps the hand safe and lets the player withdraw.
- **Query from source intent.** Eligibility and recognition read the player's own hand intent for this tick, never the
  assisted, realised or solved hand, so assistance can never manufacture a grab.
- **Occupancy is eligibility; commit is the guard.** Filtering held objects out before ranking stops them hiding a
  free one; the atomic ownership check at commit handles the race without reservations.
- **One candidate contract for both inputs.** Grab points know nothing of controllers or optical recognition, so every
  grab point works with both, and grip content is validated once at selection for both.
- **Provenance per hand, retirement on committed mode change.** A grab never transfers between inputs, and ambiguous
  tracking loss is not a mode change.
- **Grab is not a contact class.** Grabs are intentional acts through this area's grab system; inferring them from
  physics heuristics would misread a press or rest as a grab.
- **Receivers interpret, sensors sense.** Sources and sweepers carry no reaction logic, so new interaction kinds and
  consumers add no coupling to detection.

## Constraints

- **No grab mechanics in input.** Input layers translate intent into begin, cancel and release calls; they never
  monitor settling, discover candidates, parent, or restore state.
- **Single writers.** The hand component is the only writer of its grab state and its optical presentation
  publication; the grab target provider is the only writer of the hand's grab override.
- **Same-frame commit.** Commit runs before the hand-pose layer advances in the same frame, so the grip transition,
  the held publication and Hand Tracking's handoff window start together.
- **Main thread.** Grab, input and contact processing run on the main thread: optical recognition and contact sweeps
  on the physics tick, commit on the process frame.
- **Nothing in this area mutates authored animation resources.**
- **Configuration surfaces.**
  - Grab points: reach, palm direction and minimum facing, grip pose animation, position and rotation offsets; for
    cylindrical points, length and snap distance.
  - Grabbable holders: mobility.
  - Hand component: grabbable group, discovery range, commit gate, movable tolerance, non-convergence and
    moving-candidate intervals, approach bounds, throw speed limits and smoothing, pose transition time, held
    collision target and physical rig.
  - Grab target provider: approach and return responsiveness, held-carry window and speed limits, grab influence.
  - Controller bridge: grip action names and analogue thresholds.
  - Optical coordinator: the recognition strategy resolver.
  - `ContactMonitor`: classification thresholds and windows; `ContactRegionProfile` per character.
  - Physics chain: link count, link physics, joint types, pairing and limits, end attachments.

## External Dependencies

- **Godot physics (Jolt)**: rigid bodies, collision exceptions, runtime shape owners, shape casts and joints. Jolt
  ignores some joint soft-limit settings, which shapes the chain's design.
- **Godot animation**: the character animation tree that hosts the per-hand pose blends.
- **Player Body**: hand targets, the target pipeline, the generated physical rig and finger proxies, and the hand
  interaction channel (see [Player Body](../player-body.md)).
- **Hand Tracking**: the committed hand-pose mode, optical grip recognition measurements and grab presentation (see
  [Hand Tracking](../hand-tracking.md)).
- **Game Shell**: the scene-tree pause (see [Pausing Gameplay](../game-shell.md#pausing-gameplay)).
- **Component system**: holders and components (see
  [Components](../runtime-foundations/index.md#components)).

## Verification

Tests must prove the rules on the subpages hold, especially these, which are easy to break:

- **Candidates.** Closest acquisition distance wins with holder order breaking ties, never the hand target's origin;
  occupied holders are skipped; commit rejects stale, foreign or already-owned candidates; invalid grip content is
  unavailable to both inputs.
- **Grab-point geometry.** Spherical points keep the approach rotation; cylindrical points keep the selected point,
  ignore item roll, keep hand twist and never add a half-turn roll; snap acts only perpendicular to the axis and
  never moves the held pose.
- **Approach.** The object never moves and is never pushed by its own approach; protection follows candidate switches
  and fully reverts on every exit; other objects stay pushable.
- **Commit gates.** A loose object commits only after two consecutive frames with the hand bone within 8 mm and 5° of
  its destination, never on the first, and a fixed one on arrival; commit hands over from pending protection to held
  exceptions with no gap or duplicate and no visible jump.
- **Abandonment.** Candidate loss, non-convergence and a persistently moving candidate each abandon with their own
  reason, without relaxing the commit gate.
- **Holding and release.** Loose objects follow a free hand; fixed objects pin it; held objects keep world collision
  but ignore their own hand and arm; release is idempotent, restores parent, collision, pose, override and physics,
  throws at estimated speed and drops from a still hand.
- **Input.** Controller edges act in every mode; optical edges only in optical mode; a committed mode change retires
  the old input's grabs only; pause suppresses all edges and resume reconciles each hand once without replaying
  presses.
- **Contention.** Two hands approaching one object end with one holder and the other abandoned for candidate loss.
- **Contact.** Identity kept across shape changes and renewed across receivers or a missed tick; lifecycle order;
  the class precedence and absorbing states; every class, hit at begin and a single touch-to-caress revision;
  no events for steady contact; region refinement; player and NPC parity; self-contact; ground contact with foot
  attribution; props keep their impact behaviour; no reaction or perception wiring.
- **Chain.** Force propagates without separation; links stay connected over sustained motion; under a 5 kg end weight
  the endpoint span grows less than 15% of rest length; attached bodies stay attached.
- **In play.** Headset playtests of grabbing, carrying, throwing and chains, using the
  [optical hand tracking checklist](../../../game/tests/xr/optical_hand_tracking_smoke_checklist.md) for real-hand
  grabs.
