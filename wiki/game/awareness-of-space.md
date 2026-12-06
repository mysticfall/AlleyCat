# Awareness Of Space

## Purpose

Language models are built for turn-based text; AlleyCat is a real-time 3D world. Not knowing where things and people
are is one of the [main threats to believability](vision.md#the-main-threats-to-believability): a character who does
not walk to a suitable place before talking to someone, or who faces the wrong way, stops reading as a person
([Characters Are People](vision.md#characters-are-people)) and breaks the sense of sharing a place with them
([Immersion](vision.md#goals)).

This area gives characters a picture of the space around them and the means to move through it on their own
initiative ([Emergence](vision.md#goals)). They read a map of their surroundings, look through their own eyes, and
walk, turn and stop as they choose. Authors decide what appears on the map, without code
([A Platform For Authors](vision.md#a-platform-for-authors)).

## Player Experience

### Seeing the Surroundings

- A character can look at a top-down map of the area around them. The map is centred on the character, shows them
  highlighted in gold and labelled `*You*`, shows the other people and labelled things nearby, and carries a grid
  of world coordinates in metres.
- The map never rotates. Which way each person faces shows as an arrow on their marker.
- A character can take a fresh look through their own eyes. With the image they are told which way their head is
  turned, when it is turned away from their body, and what the visible details they see are, such as another
  character's face as the character knows it (see [Attention And Gaze](attention-and-gaze.md#what-a-character-sees)).
- By default a character looks at the map or through their eyes only when they choose to. A user can instead have
  characters receive both pictures before every decision, or turn the feature off entirely.
- Pictures are only ever current. Once the scene moves on, an old picture is gone, and the character must look
  again to see the present.
- A failed picture never stops a character: they are told it failed, or they carry on without it.
- With session transcripts turned on, a developer finds every picture a character saw beside the turn that used it
  (see [Character Minds](character-minds.md)).

### Moving Around

- A character can walk to a spot they pick off the map, at a stroll, a walk or a hurry, and face a chosen direction
  when they get there.
- Without a chosen direction, a character ends facing roughly the way they arrived. A small turn on the spot after
  arriving is normal.
- A character can turn on the spot to face a direction, and can stop where they stand.
- A character keeps talking and acting while walking. They learn at once whether the move started, and later, once
  per move, whether they arrived, failed and why, stopped, or switched to a newer move, together with where they now
  stand and which way they face.
- A character who arrives somewhere or whose walk fails reacts straight away, even while waiting, but is never
  interrupted mid-thought by it.
- A character who changes their mind mid-walk heads smoothly for the new spot without stopping first.
- Asking for a spot that cannot be reached changes nothing: a walk already under way carries on.
- Only characters that can move have these abilities.

### For Authors

- Anything in a scene appears on the map once the author attaches a map marker to it, built from rectangles,
  circles, triangles and labels in any colour. There is no fixed set of categories or legend.
- A label shows either authored text or, automatically, the identity of the character or thing it is attached to.
  A Korean identity shows in Hangul.
- The shipped characters carry a marker: a circle, an arrow showing their heading, and their identity.
- Labels of markers that crowd together are pushed apart so each stays readable. Only extreme crowding hides a
  label, and never the highlighted `*You*` label.
- The same scene always produces the same map.
- In the editor, authors preview the whole map of the scene, pan and zoom it, and see each marker's shapes outlined
  in the 3D view.

## Limits

- The map shows only markers. Walls, furniture and floors appear only where an author has marked them.
- The map is not a memory or a line of sight: a character's map shows everything marked within reach, including
  things they cannot see or have never visited. It covers one floor.
- The player has no map on screen; the map exists for characters and authors.
- Characters move by map coordinates and compass directions only. They cannot yet be told to "go to the door",
  follow a moving person, or plan a route through chosen points.
- Facing someone who can only be judged from the destination, such as a person seen from where the character will
  stand, is unreliable, even with a turn after arriving.

## Design

See the [Awareness Of Space engineering page](../engineering/awareness-of-space.md).
