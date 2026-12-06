# Player Body

## Overview

Player body turns tracked head and hand targets into a full-body pose on a humanoid skeleton, and gives that body
collision. A reusable character IK layer resolves per-limb target intent and drives Godot skeleton modifiers for the
neck and spine, arms and legs; it serves non-player characters as well as the player. The player layer adds XR
input, world-scale calibration and view compensation, and a pose-state machine that infers standing, kneeling and
crawling and reconciles the hips. Deform-only forearm-twist helpers and a generated physical proxy rig complete the
body. The experience it must deliver is on the [Player Body game page](../game/player-body.md).

## Design

### Parts

| Part                       | Role                                                                                 |
|----------------------------|--------------------------------------------------------------------------------------|
| Character IK               | Per-limb provider resolution, influence gating, target actuation and stage ordering. |
| `IKTargetIntentProvider`   | Supplies one limb's world target and desired influence.                              |
| Target pipeline            | Source, contributors, physical actuation and feedback for the head and each hand.    |
| Player VR integration      | XR binding, world-scale calibration, tracking frame, head limits, view compensation. |
| Neck-spine chain           | A constrained CCDIK chain from spine to head, authored per base template.            |
| Arm controllers            | Shoulder correction and elbow-pole prediction ahead of each arm's two-bone solve.    |
| Leg controllers            | Foot-target synchronisation and knee-pole prediction ahead of each leg's solve.      |
| Pose-state machine         | Infers the player's pose, drives its animation and supplies hip reconciliation.      |
| Hip reconciliation         | Moves the player's hips towards a pose-specific target within limits.                |
| Forearm twist              | Distributes wrist roll onto a deform-only helper bone in each forearm.               |
| Physical rig               | Generates collision proxies on the skeleton from a body collider profile.            |
| Hand interaction channel   | Applies capped impulses and forces from hands to loose rigid bodies.                 |

### Character IK

Character IK is input-agnostic: the player's XR layer is one provider set among others, not part of it.

- **Limbs.** Head, left and right hand, and left and right foot each have a target node, an explicit provider slot,
  a fallback provider slot and a modifier group: the limb's solver plus every side-effect modifier for that side,
  such as shoulder correction or a copy-rotation stage.
- **Resolution.** The explicit provider wins over the fallback. A foot provider may refuse, letting the next one
  resolve; an ordered composite provider asks its children in authored order and takes the first applicable, finite
  result, with no numeric priorities. Without any provider the limb is idle and animation owns it.
- **Influence.** The resolved influence is applied to the whole modifier group, and zero deactivates every modifier
  in it, so no side effect runs for a limb that is not driven. A provider never writes targets, modifiers, hips or
  the skeleton; character IK is the sole actuator, and one side's result never touches the other.
- **No self-follow.** A target never uses itself as its follow source; the fallback is the final source.
- **Setup.** Runtime setup (target gates, actuators and stage modifiers) completes on the first physics tick after
  bindings resolve, whenever a subclass binds external services, and can be re-armed.

#### Modifier Pipeline

Godot runs skeleton modifiers in child order, and only direct children of the skeleton run. Character IK inserts its
own stage modifiers and repairs order idempotently on setup or retry. One pass runs, in order:

1. a base-pose presenter, such as a native idle (see
   [Character Movement](character-movement.md#idle-playback-and-transitions)), ahead of the pipeline;
2. foot-target synchronisation, which sets both foot targets to the current animated foot poses;
3. the begin stage: head provider evaluation, the head target pipeline and, for the player, the pose-state tick;
4. the foot-provider stage, which resolves and applies foot targets from this tick's animated pose;
5. hip reconciliation, when present;
6. the authored neck, arm and hand-copy modifiers;
7. hand-authority publication, immediately before forearm twist;
8. forearm twist;
9. lower-leg consumers;
10. the end stage (player view compensation), immediately before optical finger retargeting, which runs last (see
    [Hand Tracking](hand-tracking.md#finger-retargeting)).

The skeleton's modifier callback runs in physics mode, after the animation source has applied the current tick and
after that tick's actor movement. When a tick evaluates animation more than once, only the final evaluation resolves
providers. Post-modifier poses are observable only inside the skeleton's update notification, because the engine
restores canonical bone poses afterwards; diagnostics and tests capture there.

### Target Pipeline

The head and each hand run a pipeline once per physics tick: source intent, then target contributors, then the
constrained request, then physical actuation, then feedback.

- **Contributors.** One `IIKTargetContributor` interface serves both modifying and constraining contributions; each
  receives the source and the previous output. With none, or only a no-op, output equals the plain actuator path.
  The head has no contributors yet.
- **Actuators.** Hand targets are kinematic bodies moved with collision testing, so they stop against obstacles and
  push dynamic bodies only through the interaction channel; the head target is a character body. Actuators are pure:
  they apply the request and report, with no source of their own.
- **Results.** Each pipeline publishes source, requested and realised targets and feedback (limit reasons, errors
  and the requested-to-realised delta). The realised target is actuator state, not where the skeletal hand ended up;
  their residual is never fed back to recalibrate or chase a grab target. Bounded non-convergence reports why and
  keeps withdrawal and release possible (see
  [Abandonment](touch-and-grabbing/grab-lifecycle.md#abandonment)).
- **Epoch.** One authoritative tick has one sample epoch. Simulation-driven providers advance once per tick, before
  sampling; observational reads never advance state.
- **Hand authority.** Each hand side publishes an atomic sample: its canonical pose, readiness, authority kind
  (`Animation`, `IKProvider`, `Grab` or `FrozenTracking`), a stable source identity, an epoch that advances only when
  ownership changes, and a same-pass stamp. Animation authority is published whenever no provider owns the side, so
  zero influence never suppresses it.

### Player VR Integration

The player's character IK binds to the XR origin and camera only after XR initialisation succeeds, and copes with
either startup order (see [Hand Tracking](hand-tracking.md#xr-runtime-boundary)). Without XR, it stays unbound.

- **Providers.** Head and hand fallback providers read the XR camera and each side's committed hand-pose source,
  resolving their own XR services and side. Hand tracking owns which source is committed, its calibration and the
  fallback between controller and optical wrist (see
  [Hand Tracking](hand-tracking.md)).
- **Calibration.** Once on binding, world scale is set to the ratio of the avatar's rest eye height to the
  headset's height. Near-zero heights skip calibration and keep the current scale.
- **Tracking frame.** Each tick restores an independent physical tracking frame that follows the actor's translation
  but not later body yaw, so ordinary body turning never rotates the view.
- **Head limits.** The head target is limited by hip reconciliation's residual, then by a body-relative yaw allowance
  of 100 degrees per side. The allowance is relaxed because physical hip turning is not reproduced (see
  [Player Movement](player-movement.md)).
- **View compensation.** After the solve, if the head was limited or out of reach, the XR origin moves so the camera
  sits at the solved head. A limited head also takes the constrained orientation; reach-only compensation keeps the
  physical view orientation. Rendered compensation never becomes the next tick's physical input.

### Neck and Spine

Each base character template authors its own CCDIK chain of five joints from the spine to the head, bound to its own
skeleton's bone indices and head-solve target; templates never share a chain definition, because indices differ.

- **Shared limits.** Every template authors the identical constraint set (axes, cone apertures and limitation
  frames), so constrained looking reads the same on every character. The lower spine joints hinge; the upper chest
  and neck swing; the head joint is unconstrained because the chain does not extend it. A cone's aperture is the
  full angle, so its deviation cap is half.
- **Distributed stoop.** The cones bound the solver and also the stoop the NPC head controller predicts, which
  spreads a downward look across neck and upper spine (see
  [Aimed Origin and Stoop](attention-and-gaze.md#aimed-origin-and-stoop)). Retuning them changes that domain.
- **Neck pivot.** Each base template authors a neck pivot marker under the neck bone, as the viewpoint marker hangs
  under the head; the head controller orbits about it. A head provider may capture upstream poses at the begin stage
  through an optional begin-evaluation capability, without IK depending on the mind.

### Arms and Shoulders

Each arm is a two-bone solve from upper arm to hand. A controller per side runs before both solvers and does two
things.

- **Body frame.** All pose-independent calculations use a body basis rebuilt each frame from the skeleton: up from
  hips to neck, right between the shoulders orthogonalised against up, forward from their cross product. No
  calculation branches on whether the body is upright, stooping or lying down.
- **Shoulder correction.** Before the solve, the shoulder rotates by components decomposed in the body frame:
  elevation and protraction from anatomical neutral, not from rest. The right side mirrors the signs. Forward
  elevation is damped so forward reaches are not over-corrected, and an overhead boost lifts beyond the T-pose,
  which stays neutral. The maths is a pure, scene-free helper.
- **Baseline pole.** The elbow pole direction is a continuous function of the hand's direction from the head over
  the whole sphere, interpolated between six key poses: arms lowered, forward, overhead, to the sides, behind the
  head and covering the chest. It has no hard thresholds and no absolute-value mirroring across the midline, and
  biases smoothly away from directions near-parallel to the arm.
- **Hand rotation.** The pole then rotates about the shoulder-to-hand axis by the signed difference between the
  actual hand roll and a reference roll interpolated from the key poses by inverse-distance weighting, scaled by a
  per-instance weight (default 1, 0 disables). It pivots at the closest point on the axis, so the bend angle is
  unchanged, and fades out as the hand nears the shoulder.
- **Compression safeguard.** The pole offset scales with arm length, with a floor enforced when the arm is
  compressed and folded. It changes only the pole distance, never targets, corrections or the chain.
- **Anchors.** Key-pose anchors are data: an `ArmPoleAnchorSetResource` baked in the editor from markers under one
  authoring root, which names both the input poses and the output file. The same resource on both arms gives
  symmetric results; there is no runtime mirroring.

### Legs and Feet

Each leg is a two-bone solve from upper leg to foot, preceded by a knee-pole stage. Lower-limb IK never moves or
steers the actor, and no movement path depends on it.

- **Targets.** By default each foot target follows its own animated foot (the player's fallback providers do this),
  so legs follow animation. A provider may take over a foot; a refusal or bad result leaves the other foot alone.
- **Knee pole.** The pole comes from the animated knee's bend off the hip-to-foot line, resolved perpendicular to the
  target axis. A weak or misaligned bend blends continuously towards a reference: in an ordinary downward leg, the
  foot target's projected forward, weighted by how upright the foot is, with the avatar's forward when the foot is
  unusable. Away from straight down, the reference blends into an anatomical knee plane independent of foot yaw: a
  raised, folded knee opens to its own side; a leg reaching forward bends upwards. At straight up the last valid pole
  holds. Cues behind the reference are rejected in the downward region. Adjustment is rate-limited by elapsed time,
  and stays continuous when generated motion hands over to tracked idle. A minimum offset from the rest leg applies.
- **Purity.** The solver never writes its target. Geometry uses composed transforms in one world frame without
  double scaling. There is no terrain probe, pelvis adjustment or downstream target overwrite.

### Pose States

The player's pose-state machine runs in the begin stage, once per tick, from an immutable context snapshot: head and
hand targets after provider processing, the rest head target, rest-pose body measures, world scale, the skeleton and
its bone indices, the animation tree, the tick delta and an extensible auxiliary-signals lookup. Classification uses
only these; no button, collision or locomotion signal.

- **Extension.** States (`PoseState`) and transitions (`PoseTransition`) are resources with lifecycle callbacks,
  authored per state pair with string identifiers. A state owns its animation control and its hip profile together;
  a transition may drive the animation tree into authored transition states. The machine raises a state-changed
  observation.
- **Ratios.** Every offset is divided by the rest head height: the rest eye position's height above the skeleton
  origin. Thresholds are therefore body-relative ratios, never metres.
- **Standing.** One state covers the standing-to-crouching continuum. Its crouch blend is the head's drop in world
  height below the rest eye position, over a full-crouch depth, clamped to 0–1; it seeks a crouch clip continuously.
  The pose tree has no idle state; catalogue idles never play on the player.
- **Kneeling and all fours.** Kneeling plays authored clips with auto-advance; all fours has a transitioning and a
  crawling phase. Their gestures follow.

#### Gesture Geometry

Two frames measure the head target's position; both are carried by the skeleton's current transform.

- **Rest head frame (kneeling).** Origin at the rest eye position (the head bone's rest pose with the viewpoint
  marker), up along that marker's up axis and forward along its look direction. Forward offset is the head's
  displacement along forward, positive ahead of the body. Crouch depth is its displacement down the up axis.
- **Skeleton frame (all fours).** Origin at the skeleton origin, on the floor beneath the body. Forward offset is the
  head's skeleton-local position along avatar forward, positive ahead; vertical offset is along skeleton up. At
  rest, standing, forward offset is about zero.
- **Crouch versus lean.** Depth and forward travel are separate components of the same head displacement. The
  standing blend and the kneeling depth gate read only the drop; arming reads only forward travel. Leaning forward
  without dropping therefore neither crouches the body nor makes kneeling reachable.
- **Kneeling gesture.** Forward travel is measured from a full-crouch baseline: the forward offset a head normally
  has at full crouch, slightly behind rest, as a configured ratio. A transition arms once travel from the baseline
  reaches an arming distance, then tracks the peak travel. It fires when the head has retreated from that peak by a
  retreat distance. Standing-to-kneeling also requires the depth gate on every tick: a head drop at the standing
  blend's full crouch (see [Current Gaps](#current-gaps)). Falling short disarms it. Kneeling-to-standing has no gate.
- **Kneeling lockout.** When any transition fires, both kneeling transitions disarm and lock. They unlock only once
  forward travel is back within a small band either side of the full-crouch baseline.
- **All-fours entry.** Arms when forward offset reaches the entry threshold, recording that offset, and fires once it
  exceeds the recorded value by a margin. Dropping below the threshold disarms.
- **Scrubbing.** While transitioning, the entry clip's seek position follows forward offset linearly from the entry
  threshold to the crawl threshold, clamped. Passing the crawl threshold starts crawling and records the head's
  vertical offset as the crawl baseline.
- **Rising and standing.** While crawling, a rise above the crawl baseline beyond a threshold returns to
  transitioning; crawling resumes only after the head is back down at or below the baseline and forward offset
  again passes the crawl threshold. Raising the head alone never stands the player: standing fires only while
  transitioning, when forward offset falls below the entry threshold less a margin. The transition goes straight
  to the standing continuum, which then poses by head height.

#### Movement Permissions

The machine is a locomotion permission source that delegates to the active state; rotation-only permits turning only
through a compatible clip, never direct body yaw. The intended rule (see [Current Gaps](#current-gaps)):

- standing allows movement only below a configurable crouch blend, nearly upright;
- crawling allows movement and names a forward crawl locomotion animation target;
- every other state and phase allows rotation only.

### Hip Reconciliation

Hip reconciliation translates the player's hips only, and never overrides animated feet.

- **Profiles.** Each state supplies a profile that returns an absolute skeleton-local hip target, or nothing to
  leave the animated hips alone. A profile reads only the head, rest geometry and its own heuristics, never the
  animated hip pose, and suppresses micro-movements.
- **Standing profile.** Combines the head's positional offset, separate weights for vertical, lateral and forward
  axes (vertical full, horizontal reduced), extra vertical damping as the head-to-hip direction leaves vertical, and
  an opposing offset from head rotation that spares the neck. The hips drop in a crouch but do not chase a leaning
  head.
- **Limits.** Optional directional maxima (`OffsetLimits3D`, any side may be unbounded) clamp the final offset from
  the state's reference. Standing interpolates reference and limits along the crouch continuum.
- **Residual.** Clamped residual limits the head target before the solve; view compensation absorbs the rest.
- **Authority.** The active state resolves per-axis authority (lateral, vertical, forward, each 0 to 1), defaulting
  to full. The modifier samples the animated hips on entry and blends each axis towards the target by it. Standing
  keeps horizontal authority low so walk-clip hip motion survives, independent of any locomotion signal.

### Forearm Twist

Each lower arm has exactly one deform-only twist helper between it and the hand. Helpers stay outside the humanoid
profile, retargeting, IK chains, physical rigs and hand targets (see
[Humanoid Skeleton](characters.md#humanoid-skeleton)); the
[Character Generator](developer-tools/character-generator.md) produces them and their smooth weights.

- **Writer.** One modifier is the only runtime writer for both helpers. Per side it extracts the signed axial twist
  of the hand relative to the lower arm's rest axis, applies a weighted share to the helper, and re-asserts the
  hand's authoritative global pose in the same pass. It never drives wrist bend; the hand chain owns bending.
- **Authority.** It consumes the hand-authority sample without depending on IK types. A side whose sample is
  unready, stale or invalid, or whose calculation fails, rests its helper while keeping the hand's pose; an epoch
  change resets only that side. Templates whose helper topology is invalid are refused at installation.
- **Weight.** The current default twist weight is 0.50; it may change after visual tuning.

### Physical Body

- **Collider profile.** A `BodyColliderProfile` resource points to a source scene of authored collision shapes and
  exposes descriptors by bone, reusing the original shapes. Consumers query it without touching rig runtime nodes.
  Characters select a profile matching their shape on the root installer; it wins over the child installer's default,
  which wins over the template's.
- **Proxy rig.** The rig generates one collision body per authored shape on the bone named by its nearest
  bone-attachment ancestor, keeping the authored offset and rotation. Bodies follow animation by ordinary attachment
  inheritance. A missing ancestor fails setup; an unknown bone is skipped with one warning. Generation is
  deterministic and rebuilds on each initialisation.
- **Fingers and exceptions.** Each finger bone gets one capsule from skeleton rest data, replacing any authored
  shape. Adjacent bones, and a hand with its own fingers, ignore each other through same-rig exceptions, not masks.
- **Hand self-contact (player only).** Each hand target ignores its own side's hand, forearm and finger proxies and
  the player's character body. All other proxies block it (torso, head, legs, upper arms, the other arm and hand),
  as do the world and other characters. Hand targets never collide with each other.
- **Hand shapes.** Target nodes carry no authored shapes. When a hand target has none, it gains the profile's hand
  descriptors at setup, fixed at their attachment-local transforms, which relies on the target's frame matching the
  hand bone's. Before each actuation it also mirrors its own finger proxies at their current posed transforms
  relative to the target, so curled fingers collide as posed. Character IK names its rig explicitly and resolves
  the skeleton through it.
- **Hand actuation.** Translation moves with collision and slides along contact normals; it snaps to the target only
  when close and unobstructed. By design, rotation then turns freely, unchecked against the player's own body.
- **Interaction.** Hands move loose bodies only through explicit, capped channels: an impulse when contact starts at
  speed, and a force while the hand keeps pressing. Only bodies in the contact-receiver group are eligible (see
  [Contact Sources](touch-and-grabbing/contact-and-physics.md#contact-sources)).

### Interfaces

- **`IKTargetIntentProvider`.** A node assigned per limb: returns a world target and desired influence, or refuses.
  Value-only; zero influence deactivates the limb's whole modifier group.
- **`IIKTargetContributor`.** Adjusts or constrains a hand's target between source and actuation.
- **Pipeline results.** Source, requested and realised targets and feedback per head and hand.
- **Hand-authority sample.** Atomic per-side pose, readiness, kind, identity, epoch and stamp, published before
  forearm twist each pass.
- **`ILocomotionPermissionSource`.** Movement and rotation permission from the active pose; consumers combine
  sources with logical AND. A locomotion animation target accompanies it.
- **`BodyColliderProfile`.** Shape descriptors per bone; the rig exposes generated proxies and finger proxies.

### Current Gaps

- **Pose permissions unused.** The intended movement rule in [Movement Permissions](#movement-permissions) is not
  applied: player locomotion consults neither the permission source nor the crawl animation target. Today the player
  walks normally in every pose, including kneeling, and crawling has no crawl movement.
- **Kneel depth gate.** The gate uses its own, deeper full-crouch depth, not the standing blend's, so there is a band
  where the player looks fully crouched but cannot kneel.
- **Wrist bend deformation.** The wrist still collapses visibly under strong bending. Twist is the only helper
  mechanism; a future remedy is expected to use corrective blendshapes.
- **Settling snap.** The body can still snap when walking settles into tracked idle.

## Key Decisions

- **IK never moves the actor.** Locomotion owns movement and its realised pose; a foot-IK rescue would hide motion
  faults and couple systems (see [Character Movement](character-movement.md#key-decisions)).
- **Providers resolve, character IK actuates.** One actuator per limb keeps influence gating, ordering and
  side isolation in one place; providers stay swappable and testable.
- **Influence gates the whole side.** Leaving a shoulder correction or copy stage running for an undriven arm
  deforms it; gating the group keeps animation clean at zero influence.
- **Continuous pole functions.** Thresholds and midline mirroring make elbows and knees flip on small motions;
  interpolating anchors and blending references keeps them continuous.
- **Body-frame maths.** Deriving the frame from the skeleton each tick makes arms behave alike upright or lying down
  without pose branches.
- **Inferred poses.** Classifying from head and hands keeps the player's hands free and the body expressive; the
  armed-then-retreat gesture and lockout stop accidental poses.
- **Profiles ignore the animated hips.** Reading them would feed the result back into itself; only the modifier's
  authority blend samples them.
- **Rendered compensation is not input.** Feeding the compensated view back as tracking would drift the body.
- **One twist helper, axial only.** A second helper for wrist swing was tried and removed; bending stays on the hand
  chain.
- **Generated proxies.** One profile keeps shape data in one place for physics, IK and interaction.

## Constraints

- **Order.** The modifier pipeline above, repaired idempotently, with the skeleton in physics callback mode.
- **Same tick.** Providers resolve from the current tick's final animated pose; no earlier-tick target is applied.
- **Dependency direction.** IK may depend on rigging physics; rigging (proxy rig, forearm twist) never depends on IK.
- **Per-template authoring.** Neck-spine chains and neck pivots are authored in every base template, with identical
  constraints.
- **Configuration surfaces.**
  - Character IK: per-limb targets, provider and fallback slots, modifier groups, the physical rig, hand and head
    actuator speeds, and hand interaction thresholds, gains and caps.
  - Player IK: head yaw allowances, default 100 degrees per side.
  - Arm controllers: side, shoulder correction weights, damping and boost, hand-rotation weight, pole offset ratio,
    minimum, compression threshold and margin, and the anchor resource.
  - Pose states and transitions: thresholds and margins as body-measure ratios, the standing movement threshold, hip
    profile weights, `OffsetLimits3D` envelopes and hip authority.
  - Forearm twist: twist weight, 0 to 1, default 0.50.
  - `BodyColliderProfile`: the source collider scene, selected per character.

## External Dependencies

- **Godot skeleton modifiers**: `TwoBoneIK3D` and `CCDIK3D` solvers, copy-transform modifiers, and the modifier
  callback order.
- **XR runtime**: headset and controller poses, and optical hand poses (see
  [Hand Tracking](hand-tracking.md#xr-runtime-boundary) and
  [Hand Tracking](hand-tracking.md)).
- **Character skeleton and generator**: the canonical humanoid skeleton, base templates and twist helpers with their
  weights (see [Characters](characters.md) and
  [Character Generator](developer-tools/character-generator.md)).
- **Godot physics**: kinematic hand and head bodies, collision exceptions and rigid-body impulses.
- **Animation**: the player's pose tree and clips, and the shared motion runtime (see
  [Player Movement](player-movement.md#shared-motion-runtime)).

## Verification

Tests must prove the rules in Design hold, especially these, which are easy to break:

- **Character IK.** Explicit-before-fallback resolution, refusal fallback, first-applicable composite selection,
  side isolation, value-only providers, whole-group zero-influence gating, no self-follow, idempotent order repair,
  and setup whether XR binds before or after the first physics tick.
- **Timing.** On a real character: physics callback mode, animation before modifiers, same-tick provider input, and
  post-IK capture inside the skeleton update.
- **Pipeline.** Equal output with no or no-op contributors; preserved hand collision; distinct source, requested and
  realised values in one tick; bounded non-convergence; authority kinds, identities, epoch advancing only on
  ownership change, stale stamps failing closed, and animation authority at zero influence.
- **Player.** Calibration and its near-zero skip; view compensation only when limited or out of reach, never fed
  back; yaw allowance per side.
- **Neck and spine.** Per-template chains resolving their own bones; identical constraints across templates; joint
  order pinned by bone name; neck pivots present.
- **Arms.** Natural elbows at the six key poses, upright and lying; continuity across the sphere; hand-rotation
  swinging the pole without changing the bend; the compression floor in a folded arm; symmetric anchors; shoulder
  maths against known values.
- **Legs.** Solve and pole per side on both reference rigs, including degenerate poles, foot-yaw influence and its
  loss with tilt, the forward-extension and folded-knee references, straight-up hold, time-scaled rate limiting, and
  no snap from release through settling; the solver never writes its target.
- **Poses.** Each gesture arms, fires and locks out as designed; a lean without a drop never arms kneeling; raising
  the head alone never stands; scrubbing follows forward offset; permissions per state; profiles never read the
  animated hips; limits clamp the final offset and pass residual to the head; authority blends per axis.
- **Forearm twist.** Single-helper chain and exclusions; axial-only writes with the hand's global pose unchanged;
  rest with the hand preserved on unready, stale or invalid samples, per side; no transient deformation at start-up
  or on authority changes; animation intact at zero influence; bad topology refused. The user judges visual quality
  across matched twist poses, not metrics.
- **Physical body.** Descriptors reuse shapes; precedence; authored rotation kept; skipped and fatal setups; finger
  capsules without duplicates; same-rig-only exceptions; which own proxies block a hand; runtime hand shapes and
  finger mirroring before actuation; capped channels and receiver eligibility; no rig-to-IK reference.
- **In play.** Headset playtests of reaches, crouch, kneel, crawl and settling, judged by the user.
