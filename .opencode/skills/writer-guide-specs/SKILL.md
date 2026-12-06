---
name: writer-guide-specs
description: Writer-only guide for feature pages, game pages in wiki/game/ and engineering pages in wiki/engineering/.
---

# Feature Page Writing Guide

Use this guide when writing or updating a feature area's game page or engineering page.

## Goal

The two pages of an area are its single source of truth. Together they must allow a clean-room implementation that
results in a game working much like the current one.

- **Game page** (`wiki/game/<area>.md`): what the feature aims to achieve, in relation to `wiki/game/vision.md`.
- **Engineering page** (`wiki/engineering/<area>.md`): the design, approaches and rationale that would lead to an
  equivalent codebase, not the same one. The code documents itself.

Keep pages concise yet readable: drop redundant information rather than compacting expression.

An area with nothing player-visible, such as Runtime Foundations, Testing or Developer Tools, is engineering-only: it
gets an engineering page and no game page.

For a developer tool, how it is built and how to use it are separate subjects. Its design goes on an engineering page
in `wiki/engineering/`; its usage manual stays with the tool, in its README. `wiki/engineering/index.md` lists the
design page under `Pages` and the manual under `Tool Manuals`, so both are easy to find.

## Templates

Start from [Game Page](templates/game-page.md) and [Engineering Page](templates/engineering-page.md). Keep their
sections and order; omit `Limits`, `Interfaces` and `Current Gaps` when they would be empty. A game page keeps
`Limits` whenever it has `Current Gaps`.

## Game Pages

- No implementation detail.
- `Purpose` links the vision goals or principles the feature serves.
- Each `Player Experience` item is an outcome someone can check by playing the game, as the player or content author.
  Group items under `###` subheadings when the list is long.
- `Limits` holds only what a reader would otherwise assume the feature does.
- Describe an error path only when it has an alternative that lets play continue. Error notification and logging are
  coding conventions, not page content.

## Engineering Pages

- Describe design and rationale, not the code: no method or class lists, signatures, field-by-field behaviour or
  tuning constants.
- Name only types that are extension points or configuration surfaces authors or other systems depend on (for example
  `SpeechGenerator`); describe everything else by role.
- Put the events, data and interfaces other systems consume, and what each guarantees, in `Design`'s `Interfaces`
  subsection. Omit it when nothing outside the area depends on the feature.
- `Verification` states what tests must prove, by behaviour, not a list of test files.
- Cross-cutting principles and conventions are out of scope: note candidates for the user; don't settle them.

## Both Pages

- Link the pair: the game page's `Design` links the engineering page; the engineering `Overview` links the game page.
  An engineering-only area's `Overview` states that the area has no game page.
- List each new page under `## Pages` on its section's index (`wiki/game/index.md`, `wiki/engineering/index.md`).
- Describe the intended behaviour the user has confirmed. Where the code differs, list each difference and what
  happens today under `Current Gaps`, pointing to it from the affected text, and remove the bullet once fixed.
  Elsewhere, never present a gap as current behaviour.
- One page per area. Split it into a folder only when the lint rule `AC003` page-length fails; the limit and the folder
  convention are in the [Markdown Lint README](../../../tools/markdown-lint/README.md).
- No spec IDs: never cite or create them.
- State defaults that define how the feature feels, such as which engines ship by default.
- No Acceptance Criteria, In Scope or review-contract sections.

## Changing a Page

- Where the pages, the code and the user's decisions disagree, or something essential is unclear, ask rather than
  guess. Invent no requirement.
- List for the user anything removed as non-essential.

## Consistency Checks

Report pass/fail for: template sections; game page free of implementation detail; no code description on the
engineering page; no spec IDs; pair and vision links resolve; nothing invented; removed content listed. Escalate any
failure or uncertainty instead of guessing.
