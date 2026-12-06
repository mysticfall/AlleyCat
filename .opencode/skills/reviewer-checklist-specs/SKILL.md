---
name: reviewer-checklist-specs
description: Reviewer-only checklist for feature pages in wiki/game/ and wiki/engineering/.
---

# Feature Page Review Checklist

Use this checklist with `reviewer-checklist-markdown` when reviewing game pages or engineering pages.

## Source Of Truth

- `writer-guide-specs` and its page templates.
- `wiki/game/vision.md`, the code and the user's decisions.

## Checks

- [ ] Each page has its template's sections in order; `Limits`, `Interfaces` and `Current Gaps` appear only when they
  have content.
- [ ] Intended behaviour the code does not yet deliver is listed under `Current Gaps`, with a pointer from the
  affected text, never presented as current behaviour.
- [ ] Events, data and interfaces other systems consume are in the engineering page's `Interfaces` subsection.
- [ ] The game page is free of implementation detail, and each Player Experience outcome is observable by playing.
- [ ] The game page describes error paths only where an alternative lets play continue, and promises no error
  notification or logging.
- [ ] The engineering page holds design and rationale, not class or method lists, signatures, field-by-field
  behaviour or tuning constants.
- [ ] One page per area, split into a folder only when lint rule `AC003` page-length requires it (see the
  [Markdown Lint README](../../../tools/markdown-lint/README.md)); each new page is listed under its section index's
  `## Pages`.
- [ ] An area without a game page has nothing player-visible, and its engineering `Overview` says it has no game
  page.
- [ ] A tool's design is on an engineering page and its usage manual stays in the tool's README; index pages list
  the two separately.
- [ ] Only extension points and configuration surfaces are named by type; everything else is described by role.
- [ ] No spec IDs are cited or created.
- [ ] The game page links the vision goals or principles it serves; paired pages link each other.
- [ ] Nothing is invented beyond the existing pages, the code or the user's decisions.
- [ ] Content removed as non-essential is listed for the user.

## Escalate Immediately When

- Existing pages, code and user decisions conflict on essential behaviour.
- Two pages claim ownership of the same behaviour, creating competing sources of truth.
