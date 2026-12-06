---
name: github-backlog
description: >-
  Project backlog as GitHub issues on the public mysticfall/alleycat repository. Load when filing, updating,
  closing, searching or triaging backlog items, including code-vs-intent gaps and work deferred for later.
---

# GitHub Backlog

GitHub issues on `mysticfall/alleycat` are the project backlog: work worth doing later that must survive sessions and
be visible outside OpenChamber. This skill owns the issue format and the `gh` usage; other instructions link here.

## Rules

- **Approval first.** Filing, editing, labelling, commenting on or closing an issue is outward-facing. Act only on items
  the user requested or approved; otherwise list the candidates and ask.
- **Public repository.** Never include secrets, personal details, local absolute paths, session IDs, plan IDs or
  `game/temp/` artefacts. State the finding itself in the issue instead of pointing to private evidence.
- **Links.** Link repository files with repo-relative paths or GitHub URLs
  (`https://github.com/mysticfall/alleycat/blob/main/<path>#<anchor>`), never local paths.
- **Intent stays in the wiki.** For a gap between an intended rule and current code, link the feature page section
  that holds the rule (usually `### Current Gaps` or the rule itself). Do not restate or extend requirements in the
  issue; the wiki page remains the source of truth.
- **Problem, not fix.** Describe the problem and its effect. Include a fix only when the user has decided one.
- **Labels.** Use only the repository's default labels (`bug`, `enhancement`, `documentation`, `question`, and so
  on). Creating a new label needs the user's consent. By default, use `bug` when current code contradicts an intended
  rule already written on a wiki page, and `enhancement` for a new capability not built yet.
- **Not progress.** The backlog never tracks current session progress; the approved plan's `## Steps` remain the
  progress overview. File an issue for work left for later, not for the step in hand.
- **Close with the page.** The change that fixes an issue also removes or updates the matching `### Current Gaps`
  entry, and any pointers to it, in the same change, so code and pages stay in sync.
- **Dedupe.** Search open and closed issues before filing; comment on or reopen a matching issue rather than filing a
  duplicate.
- **Legacy TODOs.** Native OpenChamber TODOs filed before this workflow stay as they are. Do not edit, delete, migrate
  or bulk clear them without the user's explicit request and exact item IDs.

## Issue Template

**Title:** one sentence stating the observable problem, in plain words (for example `<Thing> does not <expected
behaviour> when <condition>`). No prefixes, IDs or solution verbs.

**Body:**

```markdown
## Problem

What happens now, in one or two sentences a player or developer would recognise.

## Why It Matters

The effect on the player, on other systems or on development.

## Intended Behaviour

One-line summary, with a link to the wiki section that defines it.

## Current Behaviour and Evidence

What the code does instead and how that was established (repo-relative file paths, test names, observed output).

## Notes

Optional: related issues, constraints, or a fix the user has already decided.
```

Omit `Notes` when empty. Keep the other sections, even if one is a single line.

## Worked Example

**Title:** Streaming speech generation is not used even when the backend supports it

**Label:** `bug` (the code contradicts a written Speech key decision)

```markdown
## Problem

Each character line waits for its whole audio clip before playback, even when the speech generator can deliver
audio in chunks.

## Why It Matters

The delay between the player finishing speaking and the character replying grows with the length of each line, and
cutting that delay is a stated priority.

## Intended Behaviour

Generation streams audio whenever the backend supports it; only a backend that cannot stream returns whole clips.
See [Speech: Key Decisions](https://github.com/mysticfall/alleycat/blob/main/wiki/engineering/speech.md#key-decisions)
and [Current Gaps](https://github.com/mysticfall/alleycat/blob/main/wiki/engineering/speech.md#current-gaps).

## Current Behaviour and Evidence

The voice requests whole clips and does not use the generators' chunked output. The gap is recorded under
`wiki/engineering/speech.md` § Current Gaps.
```

## Commands

Search before filing (all states, keywords from the title and the wiki section):

```sh
gh issue list --repo mysticfall/alleycat --state all --search "streaming generation in:title,body"
```

File an approved issue, passing the body on standard input so no scratch file is needed:

```sh
gh issue create --repo mysticfall/alleycat \
  --title "Streaming speech generation is not used even when the backend supports it" \
  --label bug \
  --body-file - <<'EOF'
## Problem
...
EOF
```

Triage and follow-up (each change needs approval, as above):

```sh
gh issue list --repo mysticfall/alleycat --state open --limit 50
gh issue view <number> --repo mysticfall/alleycat
gh issue comment <number> --repo mysticfall/alleycat --body-file - <<'EOF'
...
EOF
gh issue close <number> --repo mysticfall/alleycat --reason completed --comment "Fixed by <commit or PR>."
```

Report the issue number and URL in the session after filing or changing an issue.
