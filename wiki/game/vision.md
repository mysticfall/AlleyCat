# Vision

AlleyCat is a VR platform for immersive, emergent roleplay with AI-driven characters. It ships no game content of its
own. Content authors build their games as content packs: they define a world, give each character a personality and
memories, and put them in a scene with the player. What happens next is not scripted.

## Goals

- **Immersion.** The player should feel present among people, not in front of a game. This is why AlleyCat is a VR
  game, and that is not negotiable.
- **Emergence.** Nobody, including the author, knows in advance what a character will say or do. Encounters and
  dialogue arise from characters pursuing their own agendas in a shared world.

## Principles

### A Platform For Authors

Authors create the games, so a feature earns its place by what it lets them build. Keep the game configurable and
modular, and give authors enough tools to create varied content. For now the only author is the project's owner; the
project is public, and it should become usable by other authors as it matures.

The same goes for the AI behind the characters. AlleyCat supports both local and cloud-based models and takes no side
between them: which to use is each user's configuration choice.

### Roleplay, Not Challenge

There is no winning, losing or scoring. Combat and other challenge mechanics are not priorities. Effort goes into what
makes roleplay feel real.

### Characters Are People

Characters are AI agents who stay in character and live lives of their own, whether or not the player is present.
They share their world with the player rather than serve them.

### The Player Is Just Another Character

An NPC cannot tell whether it is dealing with the player or another NPC. The player takes part in a scene as one more
character, and the AI side treats them that way: `AgenticMind` builds its prompts with the player as one more
character in the scene.

### Touch Carries Meaning

Fine-grained physical interaction is a form of expression: holding an arm, patting a head, slapping a face. These
interactions must work between the player and characters, and between characters themselves.

### Adult Themes Are a Primary Use Case

AlleyCat is not limited to adult content, but kinky and NSFW roleplay is a main use case, and features those scenarios
need take priority. The project does not censor content. Each content author takes full responsibility for the
scenarios they write.

Explicit content lives in content packs outside this repository. AlleyCat itself provides the features that make
such scenarios possible, not the scenarios.

Characters may still refuse or push back. That is not censorship but realism: different characters hold different
views, and a world of diverse people is more convincing than one where everyone agrees.

## The Main Threats To Believability

Language models are built for turn-based text conversation; AlleyCat is a real-time 3D world. Two gaps follow from
this, and work that closes either of them protects the core experience directly.

**Awareness of time and space.** The hardest problem so far is giving characters temporal and spatial awareness.
Characters still fail to walk to a suitable place before interacting with someone, or wait too short or too long for a
reply.

**Response latency.** Every moment between the player acting and a character reacting weakens the sense of sharing
the world with a person, whether the player has just finished a sentence or touched someone's arm. Each step between
the player's action and the character's reaction must keep its share of that delay as small as it can.
