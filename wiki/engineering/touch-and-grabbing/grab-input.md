# Touch And Grabbing: Grab Input

This page belongs to [Touch And Grabbing](index.md). It covers how player input becomes grabs and releases:
controller and optical routing, provenance, mode switches and the game-menu pause.

## Routing

Two independent input layers drive the same hand lifecycle (see [Grab Lifecycle](grab-lifecycle.md)):

| Source                  | Active                 | Grab                         | Release                            |
|-------------------------|------------------------|------------------------------|------------------------------------|
| Controller grab buttons | In every mode          | Press begins a grab          | Release lets go or cancels         |
| Optical grip            | Only in `Optical` mode | Stable closure begins a grab | Stable opening cancels or releases |

Both resolve the hand for their side through the hands holder and ignore input for a side with no hand. Neither
implements grab mechanics: they never discover candidates, monitor settling, parent or restore. A begin that finds no
candidate does nothing and gives no feedback.

Controller buttons work in every mode. The headset doesn't run controllers and tracked hands together: enabling one
disables the other, so the two inputs don't compete in practice.

## Controller Grab Buttons

The player controller bridges each side's controller actions: a digital grip click and an analogue grip value with
press and release hysteresis.

- **Press** begins a grab with controller provenance. A press while the hand is pending or held changes nothing,
  including its provenance.
- **Release** releases the hand, whatever input began the grab: a held object is let go and a pending grab abandoned.
  With nothing in hand it is a no-op.
- **Mode change.** The bridge resets its analogue press latches when the committed mode changes, so no stale edge
  leaks across the switch.

## Optical Grip

An optical grab coordinator runs on the physics tick, where optical joints are produced, so its begin, cancel and
release calls act before the same frame's commit processing. It does nothing outside `Optical` mode. Per side, each
tick:

1. **Reconcile** its grab latch with the hand's lifecycle, so grabs ended elsewhere (release, abandonment,
   retirement) never leave stale recognition state.
2. **Choose the reference.** While pending or held, the active grab's own grip reference; otherwise the hand's
   current best candidate. With no candidate there is no recognition, however closed the hand is.
3. **Resolve the strategy and profile** through a candidate-keyed resolver, never by grab-point type. Only power grip
   ships; a precision grip must fit without structural change. A profile that can't be derived disables recognition
   for that tick.
4. **Measure** the raw joints through Hand Tracking's shared projection and evaluate the grip.
5. **Run the hysteresis machine** and translate an edge: a grab edge begins an optical grab; a release edge cancels a
   pending grab or releases a held one.

Hand Tracking owns the projection, the power-grip profile, the grab and release thresholds and their hold time, the
requirement that the same candidate stays selected and the partial-tracking rules (see
[Grab Recognition Support](../hand-tracking.md#grab-recognition-support)). This layer owns what follows from them:

- **Loss.** When articulation is invalid or too little of the hand is tracked, the coordinator emits no edge: an
  optical pending grab is cancelled, a held grab is kept, measurements and stability are invalidated, and release
  after recovery needs a fresh stable opening.
- **Dependency loss.** When the hands holder, the XR runtime or the finger modifier can't be resolved, the same policy
  still runs every tick: optical pending grabs cancel, so none can commit without a working loss detector, and held
  grabs stay.
- **Diagnostics.** Each evaluation raises a neutral trace and keeps a measurement snapshot, including when a pending
  grab was abandoned for non-convergence or a moving candidate. Neither changes behaviour.

## Re-arming After A Grab Ends

When a pending grab is abandoned, or a commit is refused, the hand returns to None and the inputs re-arm differently:

- **Controller.** A new grab needs a new press. Keeping the button down after an abandonment does nothing until it is
  released and pressed again.
- **Optical.** A hand that is still closed must first open past the release threshold before it can grab again. After
  that, a fresh stable closure over an eligible candidate grabs as usual. This stops a closed hand from re-grabbing by
  itself, whether the same object, a different one nearby, or an unreachable target in a give-up-and-retry loop (see
  [Current Gaps](index.md#current-gaps)).

## Provenance And Mode Switches

Each hand records which input began its current grab. A grab never transfers between inputs, and there is no
per-hand mixed mode: the hand-pose mode is global (see [Hand-Pose Mode](../hand-tracking.md#hand-pose-mode)).

On a committed mode change, the optical coordinator retires grabs whose provenance is the input just left: a pending
grab is cancelled and a held one released, and every recognition latch is reset. Grabs from the other input are left
alone. Ambiguous tracking loss is not a mode change and retires nothing. Besides the change notification, the
coordinator compares the runtime's committed mode with the last mode it saw every tick, so a change that arrived
while its dependencies were unavailable is still retired once they return.

## Game-Menu Pause

The pause is the scene-tree pause (see [Pausing Gameplay](../game-shell.md#pausing-gameplay)). Grabs held at the
pause are kept, and each layer reconciles its own input:

- **Controller.** Controller events keep arriving during the pause, so the bridge ignores them for grabbing but
  records each side's latest *valid* grip state, open or held, through the same hysteresis. Absent, invalid or
  unobserved state is never treated as open. On resume, deferred to the first idle frame of the unpaused tree because
  reparenting inside the pause notification half-applies, each side reconciles once: a known-open grip cancels a
  pending grab or releases a held one; a known-held grip keeps it; an unobserved grip does nothing. Paused presses are
  never replayed, so a press and release made entirely during the pause grabs nothing. Reconciliation never changes
  the global mode.
- **Optical.** Physics processing stops while paused, so no optical edges occur. At the pause the coordinator resets
  its edge accumulation, keeping a recognised grab, so no burst of edges fires on resume.
