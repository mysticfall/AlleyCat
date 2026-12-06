# Attention And Gaze

## Purpose

Attention and gaze make characters look like they are present in the scene. A character notices the people they can
see and hear, keeps track of who has their attention, and shows it the way people do: with their eyes and head. Seeing
a character look at whoever is speaking to them, glance at a detail and look away, or crane their neck to meet the
player's eyes is a large part of feeling present among people rather than in front of a game
([Immersion](vision.md#goals)) and of characters reading as people
([Characters Are People](vision.md#characters-are-people)).

Where a character looks is their own choice, made from the scene as they experience it, never a script
([Emergence](vision.md#goals)). The player is one more person a character can notice and look at
([The Player Is Just Another Character](vision.md#the-player-is-just-another-character)). What a character pays
attention to also decides what they learn about the scene (see [Character Minds](character-minds.md)).

## Player Experience

### What Characters Notice

- Characters notice the people they can see: within their field of view, within range, and not hidden behind walls
  or other solid scenery. Someone behind them or out of sight is not noticed by sight.
- Characters notice whoever they hear speaking, and pay more attention to someone who speaks to them than to someone
  they overhear (see [Character Minds](character-minds.md#conversation)).
- Attention fades. A person who is out of sight and silent drops out of a character's attention within seconds.
  Attention does not fade while the game is paused (see [Current Gaps](#current-gaps)).
- Simply seeing someone around does not fill a character's memory. A character remembers what was said and done, not
  that someone was standing there.
- A character's view of the scene describes each person they are paying attention to, as the character knows them.
- For as long as a character keeps looking at someone, their view of the scene says where that person is relative to
  them: how far away, and on which side of each other. Only the latest position counts; earlier positions do not
  pile up in what the character is told (see [Current Gaps](#current-gaps)).
- When a character looks at another non-player character, they notice that person's stance or way of moving, and
  notice when it changes while they keep looking. They don't notice the player's stance (see
  [Character Movement](character-movement.md#stance-and-gait)).

### Where Characters Look

- Characters choose where to look among the people they are paying attention to, and the details on them, such as a
  face. They can also look at nothing in particular.
- A character usually looks at whoever is speaking or being spoken to, and turns to the person they are about to
  address. Their gaze wanders naturally rather than staring at one spot.
- A character reconsiders where to look regularly, and sooner when they start speaking, finish speaking, when someone
  they are listening to starts or stops speaking, when someone new catches their attention, or when the person they
  were looking at leaves their attention.
- A character looking at nothing in particular gazes ahead, with relaxed eyes.
- When a character cannot decide where to look, their gaze stays where it was.
- The time a character has spent looking at something does not grow while the game is paused (see
  [Current Gaps](#current-gaps)).

### Eyes

- Both eyes move together, toward the same point, and follow a moving person as the person, the head or the
  character moves.
- A new gaze target is reached quickly and smoothly, without overshoot or a visible lag behind head motion.
- The eyes make small, natural darting movements around what they look at, and return to it.
- Characters blink at random, natural intervals, whatever they are looking at.
- Eye movement and blinking blend with the rest of the face; expressions and lip-sync carry on unaffected. Lip-sync
  never moves the eyes (see [Speech](speech.md#player-experience)).
- When a target is too far to the side, above or below, the eyes turn as far as they can and no further.

### Head

- A character who keeps looking at someone, such as a conversation partner, turns their head to face them, even
  when their eyes alone could reach. A character faces whoever they talk to.
- A brief glance moves only the eyes. If the glance goes too far for the eyes alone, the head helps just enough.
- The eyes lead and the head follows a moment later, smoothly, without snapping or twitching back and forth.
- A tall character looking down at a shorter one, or a short character looking up, cranes their neck naturally.
- Looking down at someone low or crouching reads as a natural stoop: the neck and upper back bend with the head,
  the chin continuing the curve.
- The head never cocks sideways while it tracks someone.
- A target beyond how far the head can turn makes the head strain toward it as far as it can while the eyes keep
  tracking, so the character reads as trying to see.
- When a character stops looking at anything in particular, the head eases back to its natural pose.

### What a Character Sees

- A character's eyes can take a still image of what they currently see, which lets a character understand the scene
  around them from their own point of view (see
  [Seeing the Surroundings](awareness-of-space.md#seeing-the-surroundings)).
- A character's image is taken from their own eyes and frames a person they face naturally, without their own hair
  or face in the way. The player's is exactly what they see in VR, and taking it never disturbs the player's view.

### For Authors

- Authors mark the points on a character worth looking at, such as the face, each with a description and how
  visually striking it is. A striking point is more likely to be offered as somewhere to look.
- The shipped characters have one such point, their face, described with that character's appearance; shared
  character templates carry a generic description.
- Authors mark which scenery blocks sight.
- The shipped characters have separate, rotating eyes. A character can instead move its eyes through the face's
  gaze shapes, with the same look and blinking.

## Limits

- Characters notice others only by sight and hearing.
- Characters never work out whom a speaker means from where the speaker looks or faces, or from a name in the speech;
  they rely on whom the speaker said they were addressing (see [Character Minds](character-minds.md#conversation)).
- A character does not turn their body to see someone behind them. The head turns only as far as a person's would.
- The eyes do not converge on very close targets.
- Gaze, head turning and attention belong to characters. The player's own head follows their VR headset, and their
  avatar's eyes rest ahead, with natural darting and blinking.
- A character's head follows only where they choose to look, not what is being said.

### Current Gaps

- A character learns where the person they look at stands only at the first look or when that person moves. A few
  seconds later the position drops out of their view of the scene, even while they keep looking, and looking away
  and back at someone who has not moved tells them nothing.
- Attention keeps fading, and the time a character has spent looking at something keeps growing, while the game is
  paused. After a long pause, characters may have stopped paying attention to the people around them, and treat
  their current look as held for far longer than it was.

## Design

See the [Attention And Gaze engineering page](../engineering/attention-and-gaze.md).
