---
name: qmd
description: Find and cite AlleyCat requirements or workflow and role guidance using QMD. Use Trail instead for code symbols and callers.
---

# Find a Specification or Workflow Rule

Scope QMD's `query` to `specs` for product and technical requirements,
`docs` for developer reference such as content packs and the GDScript API, or
both `workflow` and `workflow-build` for process and role instructions.
QMD skips nested directories named `build`, so the Build prompt has its
own collection. For an identifier or heading,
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
in this checkout: `qmd://specs/` paths start at `wiki/specs/`, `qmd://docs/` at `wiki/docs/`,
`qmd://workflow/` paths at `wiki/workflow/`, and `qmd://workflow-build/`
paths at `wiki/workflow/agents/build/`. Cite the relevant file and
section, not the search snippet.

If the service is unavailable or the index appears stale, start from the
[specification index](../../../wiki/specs/index.md) or the
[workflow index](../../../wiki/workflow/index.md) and search the files
directly. Do not change a global collection to answer a project query.
