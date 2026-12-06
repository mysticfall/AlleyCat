# Characters

## Purpose

A character is a whole person in the world: a body that moves and reaches, eyes that see, a voice that speaks and,
for non-player characters, ears that hear ([Characters Are People](vision.md#characters-are-people)). The player is
built the same way and takes part as one more character
([The Player Is Just Another Character](vision.md#the-player-is-just-another-character)).

This area defines what every character has in common: one humanoid body standard, a stable identity, an appearance
others can see, and who is present in a scene. Authors create new characters from their own models and choose
whether each is the player or a non-player character, without code
([A Platform For Authors](vision.md#a-platform-for-authors)).

## Player Experience

### Every Character

- Every character, the player included, has a full humanoid body with working hands, eyes, a voice and an
  appearance. The player's character is assembled like any other; only its controls differ.
- Non-player characters walk, see and hear; the player moves with their own body and the controllers instead (see
  [Character Movement](character-movement.md) and [Player Movement](player-movement.md)).
- Non-player characters are never told which character is the player: the player appears to them as one more
  character in the scene, named by identity. A few differences follow from how the player plays: characters do not
  notice the player's stance or way of walking, the player's speech names no addressee, and characters always
  reconsider when the player speaks (see [Character Minds](character-minds.md)).
- Each character has an authored description of their appearance, which other characters see when they look at
  them (see [Attention And Gaze](attention-and-gaze.md)).
- A character's speech comes from their own voice, wherever it is used.

### Identity

- Each character has one stable identity, set by their author, which lore, scenarios, memory, transcripts and the
  map use to refer to them.
- Identities can be written in the author's own script, such as Korean, as well as plain lower-case English. They
  are used exactly as written, never transliterated or renamed.
- A character's voice carries the same identity as the character.

### For Authors

- Any humanoid model rigged to the standard humanoid skeleton works with body tracking, hands, finger tracking,
  lip-sync, eye movement and animation, without per-character changes.
- An author makes a character from their imported model by choosing a role, player or non-player character, and
  the model's body type. The shared templates for that role supply everything else: hands, eyes, voice, body
  physics, posture solving and, for non-player characters, movement and a mind.
- A character's own settings, such as their voice, their appearance description, their mind and scenario, or their
  stances and gaits, live in a small template beside the character. Shared templates stay free of anything
  specific to one character.
- Improvements to the shared templates reach every character the next time it loads, while each character's own
  settings are kept.
- Each character can have their own body collision shape.
- Characters face the right way once assembled, whatever their model's internal naming, with no per-character
  rotation to author.
- An author marks which characters take part in a scene, and which one the player controls. A scene has at most
  one player; a scene without one still plays (see [Current Gaps](#current-gaps)).

## Limits

- Characters are humanoid. There are no animals, creatures or other non-human characters.
- Objects and items are never characters, even when they can be picked up or looked at.
- A character's identity is not proof of who is speaking. It names the speaker; it does not authenticate them.

### Current Gaps

- In a scene without a player, non-player characters' minds fail to start, so those characters stay passive.

## Design

See the [Characters engineering page](../engineering/characters.md).
