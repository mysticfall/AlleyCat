# Speech

## Purpose

Speech is how the player and characters talk to each other. Spoken conversation in VR, with voices coming from the
characters' mouths and lips moving in time, serves [Immersion](vision.md#goals). Characters say whatever they decide
to say, so dialogue is never scripted, which serves [Emergence](vision.md#goals).

The player speaks into the microphone and characters hear them through the same path that carries a character's
speech, as [The Player Is Just Another Character](vision.md#the-player-is-just-another-character) requires.
Characters hear each other too, which keeps their lives going without the player
([Characters Are People](vision.md#characters-are-people)).

Turn-taking and response time are where speech meets
[The Main Threats To Believability](vision.md#the-main-threats-to-believability): characters should neither talk over
the player nor reply to a half-finished sentence, and they should start replying with as little delay as possible.
Authors choose voices and the spoken language, and users choose between local and cloud speech services
([A Platform For Authors](vision.md#a-platform-for-authors)).

## Player Experience

### Hearing Characters

- A character's speech comes from their head position in 3D space, in their own voice, with their lips and face moving
  in time with the words.
- A character who says several lines in a row says each one in full and in order; a later line never cuts off an
  earlier one.
- Different characters can speak at the same time; one character's speech never waits for or stops another's.
- Once a line's audio is ready, the character starts saying it without waiting for all of its face animation, so a
  long line adds little extra delay for lip-sync.
- If facial animation falls behind the voice, the face holds its last pose while the voice carries on, then catches
  up. The voice never stutters or pauses for the face.
- When a line fails to generate, the character skips it and carries on with their next line.
- When the lip-sync service is unavailable or rejects a line, or its face animation stops arriving partway through,
  the character still says the whole line without lip-sync (see [Current Gaps](#current-gaps)).
- A character's eyes follow what they are paying attention to, not the words they are saying.

### Speaking To Characters

- The player can hold a record button (by default the left trigger) to speak, and release it to finish. Recording also
  stops at a maximum length.
- When hands-free input is on, the player can simply talk; no button press is needed. The shipped player character has
  both the button and hands-free input on.
- Short pauses do not end the player's turn. Characters receive each stretch of the player's speech as it finishes,
  in the order spoken, and treat speech separated only by short pauses as one utterance. A longer silence ends the
  turn.
- A character paying attention to the player does not start speaking until the player's turn has ended, including
  across short pauses. Characters not paying attention to the player may talk while the player speaks.
- When the player starts speaking just as a character is about to reply, the character either says the whole line or
  does not say it at all. Lines a character had already queued before the player began are still said in full. The
  player's speech never cuts a character off mid-sentence.
- Pressing the record button during hands-free speech discards that hands-free speech; only the button recording
  counts.
- Silence and failed transcription never reach characters as words, and characters waiting for the player to finish
  stop waiting.
- The player does not hear their own microphone played back, and their words are not re-voiced; characters receive
  them as text.
- If hands-free detection cannot start or stops working, the record button keeps working where it is enabled, and
  the player is told once that automatic voice detection is unavailable.

### What Characters Hear

- Every character hears what the player and other characters say, and knows which voice said it. A character does
  not mistake their own lines for someone else's speech.
- When a speaker names who they are talking to, listeners learn that too; everyone still hears the speech.
- Characters hear a line only once it starts playing aloud, never before.

### For Authors

- The selected content pack's spoken language is used both for transcribing the player and for characters' voices,
  with no other setup. Built-in content uses English. English and Korean are supported.
- Switching between content packs in different languages needs no change to the speech services.
- Authors pick each character's voice from a set of preset voice styles. An unknown style name still produces speech
  in the default voice.
- Character voices work without a network connection or API key using the default local voice generator.
- Optional hint text and a list of unusual words (such as character names) improve how the player's speech is
  transcribed.

## Limits

- Hearing is not spatial: every character hears all speech, whatever the distance or obstacles between them.
- Characters react only to finished stretches of the player's speech; there are no live, word-by-word transcripts.
- Speech that is already playing is never interrupted by the player starting to talk.
- Characters don't yet interject mid-line.
- One spoken language applies to the whole content pack, never per character, and the player's language is not
  detected automatically.
- The player gets no microphone indicator, tone or haptic cue showing that recording or hands-free listening is
  active.
- Speech has no expression tags such as laughter.

### Current Gaps

The game does not yet behave as described above in these cases:

- When a line's face animation cannot be prepared, the character currently does not say the line at all.
- When face animation stops arriving partway through a line, the voice currently stops there too instead of saying
  the rest of the line without lip-sync.
- A line cut short that way still counts as fully said: listeners and memory treat it as complete. This known
  limitation is unsolved and should be fixed.

## Design

See the [Speech engineering page](../engineering/speech.md).
