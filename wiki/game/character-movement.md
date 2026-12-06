# Character Movement

## Purpose

A character who glides, snaps between poses or walks in circles stops reading as a person
([Characters Are People](vision.md#characters-are-people)) and breaks the sense of sharing a place with them
([Immersion](vision.md#goals)). Getting to a suitable place before talking to someone is part of the
[awareness of space](vision.md#the-main-threats-to-believability) that believability depends on.

This area makes non-player characters walk, turn, stand and change how they carry themselves the way people do. It
moves them along sensible routes, keeps their body continuous from one motion to the next, and lets each character
choose a stance and a way of walking in character ([Emergence](vision.md#goals)). Authors add new stances and gaits
without code ([A Platform For Authors](vision.md#a-platform-for-authors)).

## Player Experience

### Walking and Arriving

- A standing character sets off, follows a route around obstacles, arrives, and settles into their stance facing
  the requested direction.
- For a short repositioning, a character steps sideways, back or forward rather than walking a loop. For a longer
  trip, they turn towards the way they are going and walk forward, turning as they step rather than first turning on
  the spot.
- A large turn on the spot reads as one large turn followed by a smaller one, with the feet stepping in order. The
  body never spins against the turn.
- Given a new destination while walking, a character heads for it from where they are, without stopping first.
- Each walk has its own pace, slower or faster. Pace is relative to the gait, so a slow gait stays slow.
- Arrival is close, not exact: how near the spot and how close to the requested facing a character ends depends on
  the generated motion. Once the arrival has played, they stay where they settled rather than correcting
  themselves.
- A destination that cannot be reached is refused at once, and nothing changes: a walk already under way carries on.
- A character who bumps into something on the way, or whose destination becomes unreachable mid-walk, stops where
  they are and settles into their stance in one smooth movement. They never shuffle on the spot or try again by
  themselves. A character stopped by an obstacle learns that the way was blocked (see
  [Current Gaps](#current-gaps)).
- If movement cannot be generated at all, the character freezes in their last pose, or keeps standing in their
  stance, rather than moving wrongly. Later walks fail the same way.
- In every case the character learns the result: whether they arrived or failed and why, and where they now stand
  and face (see [Awareness Of Space](awareness-of-space.md#moving-around)).

### Stance and Gait

- Every character starts in a sensible stance and gait set by their author.
- A character can choose another stance or gait in character, and keeps it until they choose again. A new stance
  takes effect at once while standing, or when they next stop; a new gait applies to the current or next walk.
- A character knows which stances and gaits they can adopt and which they currently have. Asking for one they
  cannot adopt is refused in character.
- Changing stance, starting and stopping never snap, freeze or jerk the body. Changing course mid-change flows on
  from wherever the body is.
- Other characters notice a character's stance and gait, and changes to them, as described in
  [Attention And Gaze](attention-and-gaze.md#what-characters-notice).

### For Authors

- An author creates stances and gaits in the animation authoring tool in Blender: generating motion from a
  prompt, previewing it on both reference bodies, approving it, and giving it tags and a visible account of the
  motion. A content pack keeps its own. A validator checks them. No code or Godot editor work is needed. The
  [Animation Variants guide](../../game/assets/animations/README.md) explains how to select them.
- One stance or gait can carry separate motion for female and male bodies, or one motion for both; each character
  uses the motion for their own body.
- A character template chooses its stances and gaits explicitly, adding to, removing or replacing what it inherits,
  and sets its default stance and gait. Installing a content pack does not by itself give its stances or gaits to
  any character.
- A stance or gait without motion for a character's body is left out for that character.
- Both shipped reference characters stand and walk in the `default` stance and gait, each with motion for their own
  body.

## Limits

- Only non-player characters walk this way. The player's own movement is a separate feature (see
  [Player Movement](player-movement.md)).
- Stances and gaits are whole-body ways of standing and moving. There are no gestures, actions or layered
  animations.
- Feet do not adapt to stairs, slopes or uneven ground.
- Characters do not foresee obstacles that are not on the navigation map. Such an obstacle ends the walk, and
  there is no automatic way round it.
- Generated movement needs an NVIDIA graphics card.

### Current Gaps

- A character stopped by an obstacle is told that the walk failed, not that the way was blocked.

## Design

See the [Character Movement engineering page](../engineering/character-movement.md).
