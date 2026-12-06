# Spec Citation Check

This tool fails on citations of the retired numbered specifications in repository text. Code, tests and tools state
their rules in plain words and do not point to documentation; the check enforces that, following the workflow
principle [Reliable Verification](../../wiki/workflow/principles.md). It follows the
[Tool Layout](../../wiki/engineering/developer-tools/index.md#tool-layout).

## Prerequisites

Python 3.10 or later and Git. The tool has no other dependencies.

## Commands

Run from the repository root. Check every covered file:

```sh
tools/spec-citation-check/commands/check-spec-citations.sh
```

Check selected files (the pre-commit hook uses this with the staged files). Files outside the coverage below, deleted
files and binary files are skipped:

```sh
tools/spec-citation-check/commands/check-spec-citation-files.sh game/src/Mind/Mind.cs README.md
```

Both commands exit with 0 when no citation is found and 1 otherwise, printing each finding as
`path:line:column: <rule> citation '<matched text>'`. The selected-files command exits with 2 when no file is given.

## What It Finds

The patterns live in [`implementation/spec_citation_check.py`](implementation/spec_citation_check.py):

- **Spec IDs**: a retired area prefix (`AI`, `ANIM`, `BODY`, `CHAR`, `CORE`, `CTRL`, `IK`, `INTR`, `ITEM`, `KIMODO`,
  `NAV`, `RIG`, `SCN`, `SPCH`, `TEST`, `TMPL`, `UI`, `VISION` or `XR`) followed by a hyphen and a three-digit
  number, including qualified and suffixed forms such as a sub-area ID or an acceptance ID attached to an area ID.
- **Acceptance IDs** that stand alone: `TAC`, `UAC` or a `<NAME>-AC` prefix followed by a three-digit number.
- **Clause tags**: a technical (`TR`) or user (`UR`) requirement with a one- or two-digit number, with or without a
  hyphen, and acceptance tags (`AC`, `AC-T`) with one or two digits; also an area prefix followed by a clause.
- **Spec paths**: any path into the retired `wiki` specifications folder.

Version strings, hashes, `SHA-256`, `IEEE-754`, lint rule names with three digits and lower-case identity strings do
not match.

## Coverage

Tracked files plus untracked files that Git does not ignore, except `game/.godot/`, `game/addons/`, `.git/` and any
`node_modules/` folder. Binary and non-UTF-8 files are skipped.

## Tests

```sh
PYTHONDONTWRITEBYTECODE=1 python3 -m unittest discover -s tools/spec-citation-check/tests
```

The tests seed violations and clean look-alikes, and run the selected-files command on scratch files under
`game/temp/`. They prove the patterns and the command's exit codes; they do not prove that a plain-word rewrite of a
removed citation is accurate.
