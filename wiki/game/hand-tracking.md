# Hand Tracking

## Purpose

Controllers sit between the player and the world. Seeing their own hands and fingers, and taking hold of something
just by closing a real hand around it, makes the player feel present rather than operating a device
([Immersion](vision.md#goals)). Real hands also carry [touch](vision.md#touch-carries-meaning) more directly than
a button: how the player reaches, holds and lets go is their own gesture.

This area lets the player put the controllers down and use their real hands, with fingers that look natural on the
avatar. It must never take anything away from controller play: the game works fully with controllers, and hand
tracking switches in and out without a setting.

## Player Experience

### Hands or Controllers

- Hand tracking turns itself on when the headset supports it. There is no setting or menu for it.
- Putting both controllers down and showing both hands to the headset switches the avatar's hands to the tracked
  hands. Picking both controllers up again switches back. The game switches as soon as the headset reports the
  change for both hands and adds no delay of its own, so how quickly it happens depends on the headset.
- The switch happens only when both hands agree. With one hand on a controller and the other bare, or while
  tracking is uncertain, the hands stay with their current source, so they never flicker between the two.
- Moving, the game menu and talking work the same whichever input is active.

### Tracked Hands and Fingers

- The avatar's wrists follow the real hands' position and rotation, and each finger follows its real finger.
- Straight, closed-together fingers keep the avatar's slight natural bend, with no exaggerated fan.
- Curling into a fist and opening again, over and over, leaves no twist in the finger segments and no bunched or
  crossed fingertips. Opening always returns to the same straight neutral.
- Spreading the fingers shows clearly, in the right direction, on both hands. Partly curled fingers keep bending
  along their natural line while spread.
- A relaxed thumb rests in the avatar's natural thumb pose, and moving the thumb across the palm moves it palmward.
- The player doesn't have to hold their hands in any particular pose when tracking starts.

### Losing Tracking

- If one hand drops out of view, that hand freezes in place in the world, even if the player walks on, while the
  other hand keeps tracking. When it comes back, it resumes tracking with no change of mode.
- A single finger that the headset loses freezes on its own; the rest of the hand keeps moving.
- Starting up, losing a hand and regaining it never make either forearm jump or deform.

### Grabbing With Real Hands

- With tracked hands, closing a hand around a grab point starts the same grab the grab button starts: the hand
  approaches while the object stays still, then the object is held. Closing a hand with nothing to grab in reach
  does nothing.
- While approaching, the hand shapes itself into the object's grip pose. Once held, it keeps that grip pose fixed,
  while the other hand stays live.
- Opening the hand cancels an approach or lets go of a held object, and the fingers blend back to the tracked hand.
  The hand has to be clearly open, well past merely loosening the grip, for about a tenth of a second. Squeezing
  harder, relaxing slightly or one finger moving on its own never lets go. Closing to grab likewise takes a firm
  close held for the same moment.
- Opening is judged against the grip of the object in hand, so a hand around a pipe and a hand around a ball each
  let go when opened from their own grip.
- If a few fingers drop out of tracking, the rest still decide. Losing most of the hand, or the whole hand, cancels
  an approach, but a held object stays held. Once the hand is seen again, opening it lets go as usual.
- Changing the grip pose or grabbing again never makes the hand flicker.
- Every grab point in the game can be grabbed both with the button and with a real hand.
- While the game menu is open, closing or opening a hand grabs and releases nothing, just as the buttons don't.
- When the hands switch between controllers and tracking, a grab made with the other input is let go, or its approach
  cancelled.
- How the hand reaches a grab point, when the object starts to follow, what happens when something is in the way,
  how far a hand can reach and which of several grab points it takes are the same for both kinds of grab. They
  belong to [Touch And Grabbing](touch-and-grabbing.md#reaching-and-taking-hold).

## Limits

- A fist may keep an open gap between thumb and index finger: the thumb's own roll is not reproduced.
- Real hands grab only with a whole-hand grip. There is no pinch or fingertip grip.
- Tracked fingers aren't stopped by objects on their own: they keep following the real fingers, and only the hand as
  a whole stops against things.
- There is no per-player calibration. Finger calibration is tuned for Meta Quest 3 streamed through WiVRn and the
  reference avatar.
- Holding one object with both hands is not supported.

## Design

See the [Hand Tracking engineering page](../engineering/hand-tracking.md).
