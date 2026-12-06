# Touch And Grabbing: Grab Points

This page belongs to [Touch And Grabbing](index.md). It covers what makes an object grabbable: the grabbable and
grab-point contract, candidates, the two shipped grab-point shapes and how authors tune them.

## Grabbables And Grab Points

A grabbable is a component holder (see [Components](../runtime-foundations/index.md#components)); its grab
points are components it owns. Two holder kinds ship: a rigid-body holder for physics props and a plain node holder.
Both join the grabbable discovery group, default to `Movable` and can be set to `Immovable`:

- **`Movable`**: carried by the hand and released with a throw.
- **`Immovable`**: fixed in place; the hand stays pinned to it while holding.

While held, the rigid-body holder freezes its body as static with zero velocity, keeping its node type, and restores
the recorded physics state on release. The plain node holder has no physics to suspend or restore: when released it
stays wherever the hand left it, with no throw and no fall.

## Candidates

A grabbable answers a query with a hand side and a hand transform, plus an optional extra acquisition tolerance that
only pending grabs use. It asks every owned grab point and returns the closest eligible candidate by acquisition
distance. Grab points are asked in the holder's child order, and an equal distance never replaces the current best,
so the earliest grab point wins a tie. A grab point is the only judge of its own eligibility.

A candidate is immutable and carries:

- its source grab point, so commit can verify ownership;
- the hand target: where the hand's IK frame should settle, which may differ from the contact point when offsets are
  authored;
- the selected grab-point frame and the hand-relative offset composed from the authored position and rotation;
- the acquisition distance: from the querying hand to the selected point on the grab point, used for ranking and
  reach, never the hand target's origin;
- the grip pose animation, which is both the committed hand pose and the grip reference for optical recognition;
- the query's hand side, hand transform and tolerance, for freshness checks at commit;
- the recognition strategy name, power grip by default.

**Grip content.** The candidate validates its animation into a side-specific grip reference: the required finger
tracks, track types, key counts and times, and valid rotations. A candidate whose animation fails is unavailable,
to controller and optical grabs alike, so shipped content can never become controller-only by accident. The reference
is cached against that animation instance and side, never found by name or path, so pathless animations work. A grab
point implements no recognition itself; Hand Tracking derives the grip profile from the reference (see
[Grab Recognition Support](../hand-tracking.md#grab-recognition-support)).

**Occupancy.** A held grabbable answers no query, so a held object never hides a free one behind it. This is
eligibility, not a reservation: two hands may both approach one free object.

**Commit guard.** Committing a candidate is atomic. The holder rejects it if it is already held, no longer owns the
candidate's source, or a fresh query with the candidate's own hand transform no longer gives the same selected frame,
grip animation and hand target within a millimetre. A rejected commit grants no ownership and leaves the hand unheld.

## Spherical Grab Point

A point approachable from any direction, for balls and similar props.

- **Centre.** The node's origin is the grab centre.
- **Eligibility.** The hand must be within the reach distance, checked first, and its palm direction must face the
  centre at least as squarely as the minimum facing, checked second. The first failure rejects. Missing animation,
  non-positive reach, a zero palm direction or a hand exactly at the centre also reject.
- **Approach rotation kept.** The hand target keeps the querying hand's own rotation, so a grabbed ball never snaps to
  a canonical orientation. The authored position offset places the hand so the grab point lands at the centre; the
  authored rotation offset only changes how the held object is composed in the hand, never the hand target's
  rotation.

## Cylindrical Grab Point

A segment along the node's local Y axis, centred on its origin, for sticks, pipes and bars.

- **Two acquisition references.** Reach is measured from the raw hand origin and from the authored grip reference:
  the hand origin plus the authored position offset in the hand's frame. Each finds its closest point on the
  segment. The raw hand origin is preferred when both are in reach, because it best represents where the player's hand
  really is; otherwise the grip reference may acquire alone.
- **Palm facing.** The palm must face the selected point from the accepted reference only, never the other. A
  reference lying exactly on its point skips the facing check, since there is no direction to test.
- **Snap distance.** Optional and zero by default. When positive, a reference whose projection falls inside the
  segment and lies within the snap distance of the axis counts as in reach even beyond the reach distance. It never
  extends reach along the axis or past the ends, and never moves the selected point or the held pose: it only makes
  the grab start earlier.
- **Selected frame.** The origin is the selected point on the segment, so the object is held where the hand closed
  and never slides to the centre or an end. Y is the cylinder axis, its sign flipped where needed to agree with the
  hand's grab frame, so an inverted prop never rolls the hand by half a turn. X and Z come from the hand's grab frame
  (the hand's rotation composed with the authored rotation offset) projected onto the plane across the axis, so the
  hand's twist around the stick is kept and the prop's own roll is ignored. When the projection degenerates, a
  deterministic fallback that ignores the prop's roll is used.
- **Hand target.** The selected frame composed with the inverse of the authored offset. The offset is returned
  exactly as authored, including any component along the axis.
- **Freshness.** Compares the refreshed selected frame with the original selected frame, never with the node's centre.
- **Rejections.** Missing animation, non-positive length or reach, negative snap, a zero palm direction, no usable
  facing direction for a contact that isn't exactly centred, or palm facing below the minimum.

## Offsets And Authoring

Each grab point has a position offset and a rotation offset, in Euler angles, from the hand attachment to the grab
point while held. They are separate vectors so values can be copied to and from the editor. Both default to zero, in
which case the grab point's frame becomes the held object's frame directly. For a cylindrical point the offset is to
the selected contact point, not to the item's root or centre.

The authoring workflow:

1. Pose a character's hand in the grip.
2. Place the item in the hand so it looks right.
3. Read the contact point's position and rotation relative to the hand bone. If the editor reports the item's root,
   compose the root-to-contact transform first.
4. Enter them as the grab point's offsets.

The palm direction is hand-local and defaults to local negative Y. A prop may relax minimum facing while hand and
controller palm axes are uncalibrated; the shipped test ball and stick do.

## Editor Gizmos

Each grab-point shape has an editor-only gizmo, drawn for the selected node and unobtrusive or absent otherwise.
Gizmos never change transforms, add runtime nodes, persist into scenes or affect physics or eligibility.

- **Spherical**: the centre, the reach sphere, a palm-direction hint and the authored offset frame.
- **Cylindrical**: the segment with its positive direction marked, the reach tube, a distinct snap band without
  rounded end caps (so it never suggests snapping past the ends) and the authored offset frame.

A new grab-point shape should ship a gizmo showing its acquisition shape, its eligibility gates and the authored
offset.
