# Character Minds

## Purpose

Character minds make the characters people rather than props. Each character is an AI agent that stays in character,
decides for itself what to say and do, and keeps acting whether or not the player is involved
([Characters Are People](vision.md#characters-are-people)). Nothing a character says is scripted, so encounters arise
from characters pursuing their own agendas ([Emergence](vision.md#goals)).

A mind treats the player exactly like any other character in the scene
([The Player Is Just Another Character](vision.md#the-player-is-just-another-character)). Language models are built
for turn-based chat, so most of this feature exists to close the gap to a real-time world:
[The Main Threats To Believability](vision.md#the-main-threats-to-believability) name the two it works on. Characters
should know what time it is and how long ago things happened, wait neither too long nor too briefly for a reply, and
react as quickly as possible.

Authors shape each character's instructions and can extend what characters can do. Users choose the AI models,
local or cloud, through configuration ([A Platform For Authors](vision.md#a-platform-for-authors)).

## Player Experience

### Characters Who Act On Their Own

- Characters take their own turns. Each one speaks, acts or stays silent as their personality and situation suggest,
  without waiting for the player to say something first.
- After a character speaks or acts, they pause to let others respond. The parts of one contribution, such as several
  short sentences or words with an action, follow each other without gaps.
- A character expecting a reply acts again soon after a response arrives, as soon as their next check on the scene
  notices it, without waiting out their pause. A response can be words, an action or a pointed refusal, not only a
  spoken answer. The check comes early when the player speaks or when someone the character is listening to stops
  talking.
- When nothing calls for them, a character waits longer before taking the initiative, but never waits forever.
  When the scene offers an opening, they take it sooner than when they have no reason to act. By default a character
  gets their next chance after about 3 seconds when the scene offers an opening, 5 seconds when a reply they expect
  has not come, and 10 seconds when they have no reason to act, each varied by up to a fifth.
- Several waiting characters do not all start acting at the same moment.
- A character can deliberately stay quiet for a while. The quiet ends early when circumstances give them an opening.
- A chance to act is never a command: a character may stay silent or wait again.
- When an action the character started finishes, such as arriving where they walked to, they react straight away.

### Conversation

- A character does not reply to a half-finished sentence from someone they are listening to. They wait while that
  person speaks, including across short pauses, and drop any reply they were forming when the speaker carries on.
- Speech addressed to a character who is busy deciding what to do makes them drop that and reconsider at once. A
  character who is pausing after their last action reconsiders when the line addressed to them ends, whoever said
  it. Speech between other characters is overheard: the character knows about it but is not pushed to answer.
- Characters say whom they are talking to, and listeners know whether they were addressed, whether someone else was,
  or whether the speaker did not say.
- The player's replies are not disadvantaged by the time it takes to speak and be transcribed. When the player's
  words arrive, listening characters who are deciding on older context drop that and reconsider with them, and
  waiting characters check the scene at once, whoever the words were meant for.
- A character remembers exactly what they said, once. A line cut off before anyone heard it leaves no memory and no
  trace for anyone.

### Memory and Time

- Characters remember everything they heard and did for the whole time they are in the scene. Nothing they were told
  is forgotten or repeated to them as if new.
- Routine, unchanged scene details such as where someone stands or what they look like do not flood a character's
  memory. Each time a character decides, they see a fresh view of the scene as they perceive it.
- Characters always know the current game time, and how long ago each remembered event happened.
- Characters can recall lore they know before choosing what to do (see
  [Stories And Lore](stories-and-lore.md#what-characters-know)).

### For Authors

- Authors build each character's standing instructions from ordered sections: shared guidance, lore, the characters
  in the scene, dialogue examples, a lore catalogue, the animation catalogue and the scenario. The current-scene view
  is authored separately and refreshed on every decision.
- Instruction text can use template placeholders, shared fragments and simple helpers such as arithmetic, comparisons,
  number formatting, repetition and "how long ago" phrases.
- Authored dialogue examples and animation catalogue text appear as written, never interpreted as template code.
- Templates can name a character by their canonical ID, but cannot reach their internal state.
- Authors can give characters extra tools beyond the shipped speak, wait and lore tools.

### Setting Up the AI

- The conversational model is chosen in game configuration: any OpenAI-compatible endpoint, cloud or local. The
  shipped configuration points at a cloud model through OpenRouter, which needs an API key.
- Users can set how much reasoning the model does and how detailed a reasoning summary it returns, or leave both to
  the provider.
- Several characters sharing one local llama.cpp server can each keep their own server slot, so they do not evict
  each other's prompt caches. Nobody assigns slot numbers.
- The model behind pacing decisions is configured separately. With no configuration it uses the local decision
  service, which needs no API key.
- Developers can turn on readable per-turn transcripts of each character's model traffic, with an index per character
  showing tool use, decision changes and why the character woke.

## Limits

- Memory lasts only while the character is in the scene. Nothing carries over to the next session.
- A character's working context grows for the whole session and is never summarised, so a very long session can
  eventually exceed what the model accepts.
- Characters are never told which character is the player, and nothing in their instructions should single the
  player out (see [Current Gaps](#current-gaps)). A few differences follow from how the player plays: characters
  do not notice the player's stance or way of walking, the player's speech names no addressee, and characters
  always reconsider when the player speaks (see [Characters](characters.md#every-character)).
- Hearing is not spatial: every character hears all speech (see [Speech](speech.md#limits)).
- By design, a character stops taking turns for the rest of the scene when their AI fails in a way it cannot recover
  from: several invalid model replies in a row, a model service that stays unreachable after a few retries, or any other
  serious error. They still notice and look at what happens around them, and the rest of the scene carries on.

### Current Gaps

- Authors' templates can still name the player's character through a special value. Shipped scenarios no longer
  use it and name participants by lore ID instead (see [Stories And Lore](stories-and-lore.md#scenarios)). The
  value should be removed.

## Design

See the [Character Minds engineering page](../engineering/character-minds/index.md).
