# Touch And Grabbing

## Purpose

Taking hold of something, carrying it, throwing it or pressing a hand against someone is where the player's
presence in the world becomes physical ([Immersion](vision.md#goals)). Touch is also a form of expression: holding an
arm, patting a head or slapping a face has to land as a deliberate, solid act, between the player and characters and
between characters themselves ([Touch Carries Meaning](vision.md#touch-carries-meaning)).

This area lets hands grab, hold, carry, throw and let go of objects, lets every character sense how and where it is
touched, and gives authors the grab points, touch regions and props to build physical scenes with
([A Platform For Authors](vision.md#a-platform-for-authors)). The player and the characters share the same hands and
the same sense of touch ([The Player Is Just Another Character](vision.md#the-player-is-just-another-character)).

## Player Experience

### Reaching And Taking Hold

- Pressing a grab button, or closing a tracked hand, near something grabbable starts a reach. The object stays where
  it is while the hand moves onto it; nothing is pulled towards the hand and nothing snaps.
- The grab takes hold only once the hand has actually arrived in the grip, with no second press or gesture. The hand
  then shows the object's grip pose.
- The hand takes the nearest grab point it can reach, with its palm towards it. Something already held by the other
  hand is skipped, so a free object nearby can still be taken.
- A reach never knocks its own target away: the reaching hand cannot push or bump the object it is taking hold of.
  Other loose objects can still be pushed by the open hand.
- A slowly rolling ball within reach can still be caught. A reach that cannot arrive, because something is in the way,
  the object is out of the arm's reach or it keeps moving off, gives up instead of chasing it. The hand eases back to
  the player's own hand, with no other signal.
- When both hands reach for the same object, the first to take hold gets it and the other gives up its reach.
- Grabs take the hand only where the arm can really go, whether the player stands, sits, kneels or crouches.
- Grabbing a ball keeps the angle the hand came in at: it doesn't twist into a fixed orientation. Grabbing a stick or
  pipe takes it where the hand closed on it, along its length, with the hand's own twist around it, and rolling the
  stick in the hand never contorts the hand.

### Holding, Carrying And Letting Go

- A held loose object follows the hand everywhere, and the hand stays free to move. Taking hold never makes the hand
  or the object jump.
- A held object still hits other things: a held stick can strike objects in the world. It never collides with the
  hand and arm holding it.
- Holding a fixed object, such as a bar or a handle, keeps the hand on it: the hand cannot wander off while holding,
  and the object doesn't move.
- Letting go drops the object and returns the hand to the player's own movement smoothly. A loose object thrown while
  the hand moves flies on in the direction and roughly at the speed of the throw. Letting go with a still hand just
  drops it. Letting go of a fixed object throws nothing.
- Each hand grabs, holds and lets go independently.
- If a held object disappears from the world, the hand lets go cleanly (see [Current Gaps](#current-gaps)).

### Grab Buttons And Real Hands

- The controller grab button works in every situation. Releasing it lets go of whatever that hand holds, or cancels
  its reach. Pressing it again while already reaching or holding changes nothing.
- With tracked hands, closing and opening a real hand grabs and lets go in the same way (see
  [Grabbing With Real Hands](hand-tracking.md#grabbing-with-real-hands)). Every grab point works with both.
- After a reach gives up, grabbing again takes a fresh action: a new button press, or opening the tracked hand and
  closing it again (see [Current Gaps](#current-gaps)).
- Switching between controllers and tracked hands lets go of, or cancels the reach of, a grab made with the input
  just put down. A grab never passes from one input to the other.
- While the game menu is open, nothing is grabbed or let go. On resume, a hand whose grip was opened during the pause
  lets go once, a grip still closed keeps its hold, and a press and release made entirely during the pause grabs
  nothing (see [Game Menu](game-shell.md#game-menu)).

### Sensing Touch

- Every character, the player included, senses contact on its body in the same way: what touched it, where, how,
  how hard, from which direction and for how long.
- Contact reads as one of five kinds: a hit, a touch, a press, a caress or a rest. A strike reads as a hit from the
  moment it lands; a touch that starts sliding becomes a caress; weight left leaning on someone becomes a rest.
- Contact is located down to authored regions, such as the right cheek rather than the head. Contact outside any
  region still names the body part.
- Contact is credited to whoever caused it: whose hand, whose foot or which object. A character touching itself is
  sensed the same way. Today only hands sense their touches (see [Current Gaps](#current-gaps)).
- Surfaces such as a floor can opt in to sensing, so footsteps on them are felt as contact from that foot (see
  [Current Gaps](#current-gaps)).

### Loose Objects And Chains

- A hand pushing or striking a loose prop moves it with a capped impulse (see
  [Arms and Hands](player-body.md#arms-and-hands)).
- A chain swings and drapes as a whole when any part of it is moved. Its links never come apart, pass through one
  another, jitter or visibly stretch, even with a weight hanging from one end.
- Each chain end holds an attached object firmly while the chain moves. Chains can be any reasonable length.

### For Authors

- An author makes an object grabbable by adding grab points to it: a ball-like point grabbed from any direction, or a
  stick-like segment grabbed anywhere along its length. Each point sets its reach, how squarely the palm must face it,
  and the grip pose the hand takes.
- A grab point can shift how the object sits in the hand, for a given grip pose, found by posing the object in a
  character's hand in the editor. A stick-like point can also take hold from a little further off to its side.
- Selecting a grab point in the editor shows its reach, its palm direction or length, and how the object will sit in
  the hand.
- An object can be loose, carried and thrown, or fixed in place. A loose object without physics stays wherever it is
  let go, without falling.
- Authors can mark named touch regions on a character body, and opt world surfaces in to sensing touch.

## Limits

- Nothing reacts to touch yet. Characters sense contact, but they don't flinch or stagger, nothing makes a sound or
  vibrates, and being touched doesn't change what characters say or do.
- Characters other than the player have the same hands, but nothing directs them to grab yet.
- One object can't be held with two hands, and two characters can't hold the same object.
- There is no pinch or fingertip grip, and no highlight, sound or vibration when a grab is possible or taken.
- Grabbing needs XR controllers or tracked hands: there is no keyboard or gamepad grab.

### Current Gaps

- A held object can strike things but doesn't yet sense the contact itself, and characters' feet don't sense the
  floor: no shipped prop or character carries those sensors yet.
- If a held object disappears from the world, the hand goes on acting as if it held it, and a hand holding a fixed
  object stays pinned, until the player lets go.
- After a reach with a tracked hand gives up, a hand kept closed grabs again by itself, the same object or another
  one in reach, instead of waiting for the player to open it first.

## Design

See the [Touch And Grabbing engineering pages](../engineering/touch-and-grabbing/index.md).
