---
name: writer-guide-prompts
description: Writer-only guide for authoring or editing shared prompt files under game/prompts/.
---

# Prompt File Writing Guide

Use this guide when writing, rewriting, or editing authored prompt files under `game/prompts/`.

## Scope

- These conventions apply only to authored prompt files (`game/prompts/*.md`).
- They do not apply to feature pages in `wiki/game/` and `wiki/engineering/`, tests, code, or other documentation.
- Lore pages (`game/lore/**`, including content-pack lore roots) follow `.opencode/skills/writer-guide-lore/SKILL.md`.

## Source Of Truth

- User request and intended prompt-file scope.
- `@wiki/engineering/character-minds/prompts-and-templating.md` (Prompts) for the mandatory guidance topics of
  `game/prompts/mind.md`, including its canonical-reference and backtick presentation teaching.
- `@wiki/engineering/stories-and-lore.md` (Entries and Identity, Presentation) for the canonical ID grammar and the
  universal backtick rule.

## Formatting Rules

1. Write each paragraph on a single line, with no linebreaks inside sentences, and separate paragraphs with exactly
   one blank line; never hard-wrap prose.
2. Wrap every ID written in prose in backticks. Subject full IDs take the form `[type]:[id]` with types `char`,
   `loc`, and `item` (for example `` `char:vadim` ``); lore entries are addressed by canonical full IDs of the form
   `[type]:[wiki-relative path]` with types `char`, `loc`, and `world` (for example `` `world:charter` ``).
3. Teach lore referencing with canonical IDs only: lore guidance identifies backticked `char:`/`loc:`/`world:` full
   IDs as `read_lore` handles rather than subject `FullId` values, and never presents authoring dot-handle ids such
   as `vadim.self`.
4. Wrap every tool name written in prose in backticks (for example `` `read_lore` ``).
5. Tool-call argument values are exact bare strings: when prose teaches or exemplifies a call, the argument value
   carries no backticks — backticks are display-only, never part of the value.
6. Template placeholders that render IDs model-visibly sit inside the authored backticks — for example
   `` `{{ character.FullId }}` `` — so the resolved value reads as a backticked ID; placeholders that do not render
   IDs stay unbackticked.

## Verbatim Rendering Rationale

`FilePromptSection` returns a prompt file's text as-is, with no render-time reflow, so the authored lines are exactly
what the model sees. Unlike lore pages, which the formatter reflows at render time, a prompt file's formatting reaches
the model unchanged.

## Content Ownership

- The guidance content of `game/prompts/mind.md` is owned by the Character Minds pages, which define its mandatory
  topics
  (event-history interpretation, current-scene interpretation, action selection, available watch tools, and lore
  discovery/retrieval with canonical-reference teaching); exact prose stays tunable.
- This guide licenses formatting changes only; substantive guidance changes in `mind.md` need scope backed by
  the Character Minds pages.
- Preserve the distinction taught in `mind.md`'s `# Subject References` section: prose references wrap IDs and tool
  names in backticks, while tool arguments take the exact bare ID string without backticks.

## Consistency Checks

- Formatting Audit: pass/fail — each paragraph is a single line with no linebreaks inside sentences, separated by
  exactly one blank line, and no prose is hard-wrapped.
- ID Backticking Audit: pass/fail — subject full IDs, canonical full IDs, and tool names in prose are backticked,
  while tool-call argument values remain exact bare strings and template placeholders that render IDs sit inside
  their authored backticks.
- Subject-Reference Distinction: pass/fail — prose ID references remain backticked and tool-argument ID references
  remain bare.
- Scope Audit: pass/fail — only files under `game/prompts/` changed, and `mind.md` guidance content changed only
  under a request backed by the Character Minds pages.

If any item is `fail` or uncertain, escalate instead of guessing.

## Escalate Immediately When

- A request changes `mind.md` guidance content beyond formatting without backing from the Character Minds pages.
- A requested edit would break the backticked-prose versus bare-tool-argument distinction in `# Subject References`,
  or reintroduce authoring dot-handle or other non-canonical lore references.
- The task targets lore pages, feature pages, tests, or code; use the matching guide or stop.
