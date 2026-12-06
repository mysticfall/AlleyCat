# Touch And Grabbing: Grab Lifecycle

This page belongs to [Touch And Grabbing](index.md). It covers how a hand component turns a candidate into a held
object and back: discovery, the approach, commit, holding, release and the hand-pose layer.

## Hand Component

Each character has one hand component per side under a hands holder, which resolves exactly one hand per side. A
hand is wired to its IK hand target, its hand bone attachment, a held collision target (normally the hand target), its
grab target provider and the character's physical rig. NPCs carry the same hands and providers as the player; only the
player has input driving them (see [Grab Input](grab-input.md)).

A hand is in one of three lifecycle states:

| State   | Meaning                                                                                  |
|---------|------------------------------------------------------------------------------------------|
| None    | Not grabbing.                                                                            |
| Pending | Approaching a selected candidate; the object is untouched.                               |
| Held    | Committed: a loose object is parented to the hand, or the hand is pinned to a fixed one. |

It also records the grab's input provenance, controller or optical, set when a grab begins and cleared when it ends.

## Discovery And Selection

Discovery queries every grabbable in the discovery group with the hand's side and its **source intent**: the player's
own hand pose sampled at this tick's pipeline epoch, before any grab override, assistance or collision (see
[Target Pipeline](../player-body.md#target-pipeline)). Without a source sample it falls back to the realised hand
target. Candidates whose grip content fails validation, or whose acquisition distance exceeds the discovery range,
are skipped; the closest remaining one wins, and a tie goes to the grabbable met first in the discovery group's scene
order. Selection is deterministic: the same hand pose gives the same result.

The same side-effect-free selection backs the current-best-candidate observation that optical recognition reads, so
the candidate a hand would grab is always the candidate recognition measures.

## Approach

Beginning a grab while one is already pending or held changes nothing. Otherwise the hand selects a candidate and, if
there is one, enters Pending:

- **Approach target.** The grab target provider takes over the hand's IK target and moves it smoothly towards an
  approach target. That target is computed so the hand bone attachment, not the IK target, lands where the candidate
  wants it: the selected grab-point frame times the inverse of the hand offset. The fixed relation between IK target
  and bone attachment is sampled when the approach starts.
- **Object untouched.** Nothing moves the object: no parenting, magnetism, proxy or tracked-finger contact during the
  approach. Tracked fingers never collide with it.
- **Approach protection.** For a loose physics body, the hand adds mutual collision exceptions between the candidate
  and its own side's hand target, hand, forearm and finger proxies, the same set it uses while holding, and marks the
  body approach-protected so the hand interaction channel neither impacts nor pushes it. The mark is reference-counted
  per body, so two hands approaching one body keep it protected until both finish. Protection follows the candidate
  when it changes, and fully reverts on abandonment, release and hand teardown. Bodies without live physics skip it.
- **Optical assistance.** An optical-originated approach publishes pending assistance to Hand Tracking, which shapes
  the fingers towards the grip pose (see [Grab Presentation](../hand-tracking.md#grab-presentation)). Controller
  approaches never receive assistance.

## Commit

Commit is evaluated every process frame while Pending, before the hand-pose layer advances.

### Fixed Objects

A fixed object refreshes its candidate from the current source intent, from the same grab point and without extra
tolerance. It commits when the realised hand target has arrived within a small distance of the original or refreshed
approach target. The grabbable's commit guard then takes ownership, the grip pose is applied and the provider override
**stays on** for the whole hold, pinning the hand to the grab point. The object is never parented.

### Loose Objects

A loose object must follow a hand that is still converging, so each frame:

1. **Same-source refresh.** The candidate is refreshed from the pose recorded when the approach command last changed,
   with a small movable-only tolerance. The refresh must come from the same grab point and grip reference; it never
   loosens initial acquisition or the grab point's own reach.
2. **Live eligibility.** A query from the current source intent abandons the grab when the best answer now comes from
   a different source or invalid content, or when nothing answers and the hand has moved beyond the discovery range
   plus tolerance from the contact.
3. **Following.** When the refreshed destination moves beyond the commit tolerance, the approach follows it, the
   settle count restarts and non-convergence accounting restarts.
4. **Bounded command.** A refreshed approach command that would move away from its destination by more than its
   initial offset plus a small allowance, or beyond the arm's rest length plus a margin from the live shoulder, is
   refused and the last command is held. This stops the command chasing its own solver residual and keeps grabs within
   anatomical reach whatever the player's posture.
5. **Settlement gate.** The hand bone attachment must match the destination within **8 mm and 5° on two consecutive
   process frames**, so the first qualifying frame never commits. No IK-target or generic settling gate applies to
   loose objects. The values stay tunable but these are the production defaults.

On commit the grabbable's guard takes ownership; if it refuses, the pending grab ends with nothing parented. Otherwise,
in one step: the object is parented to the hand bone attachment with its local transform aligned from the selected
frame and offset; held collision proxies are created; pending protection is reverted and the held exceptions applied
to the identical pairs, with no gap and no duplicate; the grip pose is applied; and the optical held state is
published for optical grabs.

### Leaving The Grab Override

At a loose commit the override ends at once, but the provider holds the last commanded approach for a short
held-carry window while the grip takes over. It then returns to the player's tracked hand by carrying the source's
world motion while decaying only the residual between them, ending in exact passthrough with no steady lag. An
instant switch would snap the hand by several centimetres at the commit boundary.

## Abandonment

A pending grab is abandoned through one path that releases the provider override, reverts protection, clears
provenance and presentation, and leaves the hand unheld with nothing parented. The hand records why:

- **Candidate loss**: the candidate, its source or its content is gone, or the hand moved out of reach.
- **Non-convergence**: the bone-to-destination residual has stopped shrinking for a bounded number of physics ticks,
  because the destination is unreachable or blocked.
- **Moving candidate**: the candidate body's speed has stayed above a small threshold for a bounded run of physics
  ticks, any slower tick restarting the run. A slowly rolling object that settles in reach is still caught.

Cancellation by input and mode-switch retirement use the same path. None of these relaxes the commit gate, item
offsets or recognition thresholds.

Abandonment gives no feedback of its own: no sound, vibration or highlight. The provider returns the hand to the
player's tracked hand through its smooth return, and an optical approach's fingers blend back to live tracking as
Hand Tracking clears the pending assistance. Whether the hand tries again is up to the input (see
[Re-arming After A Grab Ends](grab-input.md#re-arming-after-a-grab-ends)).

**Two hands, one object.** Both hands may approach the same free object, since occupancy is not a reservation. The
first to commit takes it. From then on the object answers no query, so the other hand's next refresh finds no
candidate and it abandons for candidate loss. Even if both reached commit in the same frame, the commit guard would
grant only one. The losing hand does not retry by itself.

## Holding

- **Loose objects** follow the hand bone by parenting; the hand follows the player's tracked source.
- **Held collision.** For each enabled collision shape of the held object, the hand adds a runtime shape owner on the
  held collision target with the same shape resource, fixed at its target-local transform captured at commit, and
  disables the original shape, recording its prior state. The hand target therefore carries the object's shapes, so a
  held stick still strikes the world and loose objects through the hand target's collision. Mutual collision
  exceptions keep the held body and the held collision target clear of the grabbing side's hand target, hand, forearm
  and finger proxies; the other hand and the world still collide.
- **Fixed objects** keep the hand pinned by the provider override, at the world transform of the approach target
  computed when the approach began. The pin is not updated during the hold, so if a fixed object is moved, the hand
  stays where the object was.
- **Release velocity.** While holding a loose object, the hand tracks a smoothed velocity of the object's position.

## Release

Release is idempotent and ends a pending or held grab. It removes the collision exceptions and runtime shape owners,
restores the shapes' prior disabled states, returns the object to its previous parent and sibling position (or the
current scene if that parent is gone), clears the grip pose, returns the provider to tracking smoothly, restores the
object's physics and, for a loose rigid body, sets its velocity to the estimated release velocity: zero below a
minimum speed, capped above a maximum. Fixed objects receive no velocity, and a loose plain node, having no physics,
stays where it was let go. Hand teardown clears the grab's provenance, presentation publication and protection even
without a release.

**Removal while held.** If a held object leaves the scene during a hold, the hand lets go cleanly: it releases the
grab override, clears the grip pose, provenance, presentation and collision state, and skips steps that need the
object (see [Current Gaps](index.md#current-gaps)).

## Hand-Pose Layer

The character's animation tree ends in a blend tree with a filtered blend per hand after the upstream state machine.
Each filter passes only that side's finger bones, never the wrist or hand bone, so a grip pose can't disturb the arm,
the IK or the other hand. The effective blend weight is the requested weight times the progress of a smooth
transition, 0.2 seconds by default; with no pose set, the blend passes upstream animation through unchanged. Poses
are validated animation resources.

On commit the hand sets the candidate's grip animation as that side's pose; on release it clears it. The same
animation instance is the grip reference for recognition and assistance. In optical mode, Hand Tracking decides when
the authored pose owns the fingers; the hand-pose layer reports readiness for its own reference and generation so the
handoff never shows a gap (see [Grab Presentation](../hand-tracking.md#grab-presentation)).
