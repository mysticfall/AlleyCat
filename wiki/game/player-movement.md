# Player Movement

## Purpose

In VR the player walks with a body. If that body glides, spins in place or ignores the stick, it stops feeling like
theirs ([Immersion](vision.md#goals)). The player is also
[just another character](vision.md#the-player-is-just-another-character): they walk with the same gaits and the same
motion generation as everyone else, so their body reads as a person's to the characters around them. Getting close
enough to touch someone, then adjusting by a step, is part of making
[touch carry meaning](vision.md#touch-carries-meaning).

This area moves the player's body with the controller sticks: walking, steering, sidestepping and turning on the
spot, and settling back into the player's own tracked posture when they stop. Responses start as soon as the player
lets go or changes their mind, because every delay between action and reaction weakens presence
([Response Latency](vision.md#the-main-threats-to-believability)).

## Player Experience

### Walking

- Pushing the left stick walks the body in that direction, relative to where the body faced when the walk began.
  Pushing it further asks for a faster walk; the actual speed depends on the gait.
- Pushing forward or back walks forward or backward. Pushing straight sideways takes small sidesteps without crossing
  the feet, which can be repeated to line up with someone. Pushing diagonally travels sideways with crossing steps.
- The left stick never turns the body, whichever way it is pushed.
- Walking backward is slower than walking forward with the same push, three-quarters as fast by default.
- While walking, the right stick steers: the course and the body curve together, faster the further it is pushed.
  Letting go of the right stick keeps walking on the new course.
- The body faces where steering points. The natural sway of the walking hips shows in the body but never turns it,
  so walking straight stays straight (see [Current Gaps](#current-gaps)).
- Small wobbles of the stick don't interrupt the walk. A sharp change of direction takes effect promptly.
- The player walks in their character's gait, chosen like any character's (see
  [Character Movement](character-movement.md#stance-and-gait)).
- Walls and other characters stop the body; it is never pushed through or jumped past them. Walking into an
  obstacle stops the walk and settles the body, as letting go would (see [Current Gaps](#current-gaps)).
- [Player Body](player-body.md#crouching-kneeling-and-crawling) intends walking only when standing nearly upright,
  crawling only on all fours, and no walking in other poses. Today the player walks in every pose (see
  [Current Gaps](#current-gaps)).

### Turning On the Spot

- With the left stick at rest, the right stick turns the body on the spot with stepping feet, for as long as it is
  held. A full push turns about 120 degrees per step cycle at a natural pace; a partial push takes smaller turns at
  the same pace.
- Turning about 180 degrees and letting go reads as one large turn followed by a smaller one, not a string of small
  turns. The body never spins against the turn.
- Changing how far the stick is pushed, in the same direction, never restarts the turn; the new strength applies
  from the next cycle. Letting go or reversing stops the current turn at once.
- When both sticks are held, the left stick wins: the right stick steers the walk instead of turning on the spot.

### Stopping

- Letting go starts settling at once, without first finishing the planned motion.
- The body settles into the player's live tracked posture, standing or crouched, following it if the player
  crouches or rises meanwhile, without sliding along the ground (see [Current Gaps](#current-gaps)). Head and hands
  keep following tracking while it settles. After a turn on the spot, the body does not snap to a new facing.
- Pushing a stick again while settling carries on from wherever the body is.
- Once both sticks are at rest and the body has settled, it follows tracking alone again. While either stick is held,
  or a new movement is starting, it stays in motion.
- Pausing the game, or losing a controller, counts as letting go of both sticks (see [Current Gaps](#current-gaps)).
  A stick held through the pause does not move the player until it is moved again (see [Game Shell](game-shell.md)).

### Body and View

- Head tracking stays live throughout. Turning the body with the stick doesn't turn the view; how far the head can
  turn from the body is set by [Player Body](player-body.md#your-body-follows-you).
- Walking never takes over the fingers: controller hand poses or tracked fingers keep them, while the wrist moves
  with the body (see [Hand Tracking](hand-tracking.md)).
- Standing still, the body shows the player's tracked posture, not an idle animation.

### When Movement Is Unavailable

- If movement cannot be generated, the body returns to following the player's tracking, and a later stick press
  tries again (see [Current Gaps](#current-gaps)). A missing motion model shows up the first time the player tries to
  move. Head and hands keep tracking and the rest of the game carries on.

## Limits

- There are no snap turns, and no turning on the spot while walking: the right stick steers instead.
- Movement uses the controller sticks only, and there is no keyboard or desktop movement.
- While hands are tracked instead of controllers, the player cannot move at all, because there are no sticks. This
  is a known, notable limitation still to be solved.
- Feet don't adapt to stairs, slopes or uneven ground, and the head doesn't collide with the world (see
  [Player Body](player-body.md#limits)).
- Generated movement needs an NVIDIA graphics card.

### Current Gaps

- While walking, the body turns with the sway of the generated hips instead of holding the steering direction. This
  is likely why walking straight has felt hard.
- Walking into an obstacle does not stop the walk: holding the stick keeps the body walking into it.
- The settle aims at the posture the player had when letting go, not their live posture.
- If movement cannot be generated, the body stays frozen in its last generated pose, or keeps following tracking if
  it was standing, and the sticks do nothing for the rest of the scene; nothing retries.
- Losing a controller is not treated as letting go, so a held stick may keep the player moving. Not yet checked in
  the headset.
- The player is meant to walk only when standing nearly upright and crawl only on all fours, but today walks
  normally in every pose, including kneeling and on all fours, with no crawling movement (see
  [Player Body](player-body.md#current-gaps)).
- The body can still snap when walking settles into standing (see [Player Body](player-body.md#current-gaps)).

## Design

See the [Player Movement engineering page](../engineering/player-movement.md).
