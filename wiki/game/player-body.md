# Player Body

## Purpose

In VR the player looks down and sees a body. If that body ignores their movements, folds unnaturally or lets their
hands pass through it, the sense of being present is gone ([Immersion](vision.md#goals)). The body also carries
[touch](vision.md#touch-carries-meaning): a hand that pushes, holds or pats has to be a solid hand on an arm that
reaches naturally.

This area turns the headset and controllers into a believable full body that crouches, kneels and crawls when the
player does. The same body foundations serve non-player characters, so their heads, hands and forearms move by the
same rules ([The Player Is Just Another Character](vision.md#the-player-is-just-another-character)).

## Player Experience

### Your Body Follows You

- The avatar's head and hands follow the headset and controllers, or the tracked hands when hand tracking is on.
  The rest of the body follows coherently. Hand tracking decides when tracked hands take over, how they are
  calibrated and when control falls back to the controllers (see
  [Hand Tracking](hand-tracking.md)).
- On start, the world is scaled once so that the avatar's eye height matches the player's real eye height.
- Looking down bends the neck and upper back together, as a person stoops, rather than folding at the skull. All
  characters share the same neck and spine limits, so looking reads the same on every body.
- The view stays attached to the avatar's head. Leaning or reaching further than the body can go, or turning the
  head more than about 100 degrees either way from the body, holds the view at the body's limit rather than letting
  it leave the head or twist the neck further.

### Arms and Hands

- Elbows bend in natural directions across all reaches: arms lowered, reaching forward, overhead, out to the sides,
  behind the head and across the chest. Small hand movements never make an elbow flip or jump.
- Rolling a controller or tracked wrist about its own axis swings the elbow, without changing how far it bends.
- Shoulders lift and reach with the arm, higher still when the arm is raised overhead, without deforming. A forward
  reach does not hunch the shoulder.
- Rolling the wrist twists the forearm smoothly along its length instead of pinching at the wrist.
- Hands cannot pass through the avatar's own body, including the other arm and hand, and they stop against solid
  objects in the world. A hand's own forearm and fingers never block it.
- Pushing or striking a loose object moves it smoothly with limited force: objects don't fly off or jitter.
- Arms behave the same whatever the body's orientation.
- Arms and wrists never jump or deform when the game starts, when a hand grabs or lets go, or when control switches
  between controllers, tracked hands and animation. An arm the player isn't driving shows its animation unchanged.

### Crouching, Kneeling and Crawling

- Lowering the head crouches the avatar continuously, from upright to a full crouch.
- From a full crouch, leaning forward and then back again kneels; kneeling is possible as soon as the avatar looks
  fully crouched (see [Current Gaps](#current-gaps)). The same gesture while kneeling stands back up.
  Neither fires again until the player returns near the starting position, so poses never bounce back and forth.
- Leaning far forward from standing or kneeling lowers the avatar onto all fours. The movement follows how far the
  player leans; leaning further settles into a crawling pose. Raising the head while crawling starts to rise.
  Raising the head alone does not stand the avatar up: the player must also lean back, which returns to standing.
- Crouch depth and lean are told apart: lowering the head crouches, while leaning forward without lowering it
  neither crouches nor makes kneeling possible.
- No button is needed for any pose: the body infers it from where the player's head and hands are.
- The hips drop when crouching, but stay upright when the player only leans or stoops, so leaning reads as leaning.
  The hips never stretch the body out of proportion; past their limit, the head stops instead.
- Intended rule: the player can walk only when standing nearly upright, and crawl only once on all fours. In every
  other pose they cannot move, and can turn only where the pose has a turning animation (see
  [Current Gaps](#current-gaps)).
- Feet follow the body's animation, and knees never flip or snap as poses change.

### Other Characters

- Non-player characters' heads turn and stoop by the same neck and spine rules (see
  [Attention And Gaze](attention-and-gaze.md)), and their forearms twist the same way when they move their hands.

## Limits

- Only the head and hands are tracked. Hips, legs and feet are inferred from them and from animation; full-body
  tracking is not supported.
- Turning the hips in the real world is not reproduced on the avatar; only the head-to-body limit allows for it.
- The head does not collide with the world, and arms do not catch on obstacles: only hands collide.
- Feet do not adapt to stairs, slopes or uneven ground.
- There is no sitting pose or dedicated stoop state yet.

### Current Gaps

- The intended movement rule is not applied: the player walks normally in every pose, including crouched, kneeling
  and on all fours, and crawling has no crawling movement.
- Kneeling needs a deeper crouch than the avatar shows: there is a band where the avatar looks fully crouched but
  the player cannot kneel yet.
- The wrist still collapses visibly when the hand bends strongly up or down.
- The body can still snap when the player stops walking and settles into standing.

## Design

See the [Player Body engineering page](../engineering/player-body.md).
