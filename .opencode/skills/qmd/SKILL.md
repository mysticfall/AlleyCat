---
name: qmd
description: Find and cite AlleyCat requirements or workflow and role guidance using QMD. Use Trail instead for code symbols and callers.
---

# Find a Feature Page or Workflow Rule

Scope QMD's `query` to `game` for what a feature achieves for the player,
`engineering` for design, rationale and technical rules, or both
`workflow` and `workflow-build` for process and role instructions.
A feature requirement often spans both `game` and `engineering`; search
both when unsure. QMD skips nested directories named `build`, so the
Build prompt has its own collection. For an identifier or heading,
use typed lexical search, for example:

```json
{
  "collections": ["workflow", "workflow-build"],
  "searches": [{"type": "lex", "query": "Bug Acceptance Ownership"}],
  "intent": "Find who verifies the original player symptom",
  "rerank": false,
  "limit": 5
}
```

For a paraphrase, try the vocabulary used by the source first. Use `vec`
only when status reports a current vector index. Open the actual Markdown
in this checkout: `qmd://game/` paths start at `wiki/game/`,
`qmd://engineering/` at `wiki/engineering/`, `qmd://workflow/` paths at `wiki/workflow/`, and `qmd://workflow-build/`
paths at `wiki/workflow/agents/build/`. Cite the relevant file and
section, not the search snippet.

If the service is unavailable or the index appears stale, start from the
[game index](../../../wiki/game/index.md), the
[engineering index](../../../wiki/engineering/index.md) or the
[workflow index](../../../wiki/workflow/index.md) and search the files
directly. Do not change a global collection to answer a project query.
