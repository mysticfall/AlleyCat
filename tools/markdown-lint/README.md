# Markdown Lint

This tool checks project documentation deterministically with
[markdownlint-cli2](https://github.com/DavidAnson/markdownlint-cli2) and three project rules. It applies the workflow
principle [Reliable Verification](../../wiki/workflow/principles.md): line length, heading case, file names and page
length are checked by this lint rather than by eye.

## Prerequisites and Setup

Node.js 20 or later with npm. Install the pinned dependencies once, and again after `package-lock.json` changes:

```sh
npm ci --prefix tools/markdown-lint
```

`node_modules/` is git-ignored.

## Commands

Run from the repository root. Lint every covered file:

```sh
tools/markdown-lint/commands/lint-docs.sh
```

Lint selected files (the pre-commit hook uses this). Files outside the coverage below are skipped:

```sh
tools/markdown-lint/commands/lint-doc-files.sh wiki/index.md AGENTS.md
```

Both commands exit with 0 when every file passes, 1 when the lint finds problems (each reported as
`path:line[:column] rule description [detail]`), and 2 when the tool is not installed.

## Coverage

[`implementation/coverage.cjs`](implementation/coverage.cjs) is the single list of covered files:

- `wiki/**`, `.opencode/**`, `AGENTS.md` and every `README.md` in the repository.
- Excluded: `node_modules/`, `game/addons/`, `.git/` and the generated
  `.opencode/skills/godot-visual-verification/references/gdscript-api.md`.
- Other Markdown under `game/` (lore fixtures, prompt test assets) is not covered.

## Rules

Configuration lives in [`.markdownlint-cli2.jsonc`](.markdownlint-cli2.jsonc).

| Rule                                                       | What It Enforces                                                                                                                                                                                         |
|------------------------------------------------------------|----------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------|
| `MD013` line length                                        | At most 120 characters. Tables and code blocks are exempt. A longer line passes only when it cannot be wrapped: a single unbroken token such as a URL on its own line, a link-only line or a link definition. |
| `AC001` [heading-title-case](rules/heading-title-case.cjs) | Title Case headings, as described below.                                                                                                                                                                 |
| `AC002` [file-name-kebab-case](rules/file-name-kebab-case.cjs) | Lower-case kebab-case file names matching `[a-z0-9]+(-[a-z0-9]+)*.md`. Tool-required names are allowed: `AGENTS.md` (OpenCode), `README.md` (GitHub and tool READMEs) and `SKILL.md` (OpenCode skills). |
| `AC003` [page-length](rules/page-length.cjs)               | Pages under `wiki/game/`, `wiki/engineering/` and `wiki/workflow/` (subfolders included) have at most 400 lines, front matter included. Split a longer page as described below. Other covered files are not checked. |
| Other markdownlint defaults                                | Enabled except those listed below.                                                                                                                                                                       |

### Title Case

- Every word starts with a capital letter. Only the articles and conjunctions `a`, `an`, `the`, `and`, `but`, `or` and
  `nor`, and `vs`, may stay lower-case, and never as the first word. Prepositions are capitalised:
  `Speaking To Characters`.
- A subtitle after a colon starts afresh, so its first word is capitalised: `Why: The Limits Of Language Models`.
- Code spans, link targets and inline HTML are ignored; link text is checked.
- Words that start with a digit or symbol, and words that already contain a capital (`XR`, `OpenCode`, `iOS`), pass.
- Hyphenated words need only their first part capitalised: `Re-wrap` and `Re-Wrap` pass, `re-wrap` fails.
- Words joined by a slash are checked separately: `Input/Output`.
- Emoji and other symbol-only words do not count as the first word: `## ⚠️ status` fails.

### Page Length

Each area has one page. When it exceeds the limit, turn it into a folder named after the page:

- `speech.md` becomes `speech/index.md`, the area's entry page, plus subpages such as `speech/voices.md`.
- `index.md` keeps the overview and links every subpage; links to the old page now point to `speech/index.md`.
- An `index.md` that exceeds the limit moves more sections into subpages of its folder.

The limit (`maximum`) and the checked folders (`paths`, repository-relative globs) are options of `page-length` in
the configuration.

### Disabled Default Rules

| Rule                          | Reason                                                                                         |
|-------------------------------|------------------------------------------------------------------------------------------------|
| `MD029` ordered list prefix   | Some pages number one list continuously across subsections, so a list may not restart at 1.    |
| `MD033` inline HTML           | Templates and prompts use angle-bracket placeholders such as `<Area Name>` and `<title>`.      |
| `MD038` spaces in code spans  | Code spans deliberately show significant whitespace, for example a `- ` list prefix.           |
| `MD041` first line heading    | Commands and skills open with front matter or prose, and the root README opens with a logo.    |
| `MD060` table column style    | Over 1,600 existing table rows are not column-aligned; alignment is cosmetic.                  |

Adjusted defaults: `MD010` ignores tabs inside code blocks (Godot scene excerpts), `MD024` allows the same heading
under different parents, and `MD025` ignores the front-matter `title` when counting top-level headings.

## Verification

Run the rule and command tests:

```sh
npm test --prefix tools/markdown-lint
```

The tests cover each project rule with passing and seeded failing cases, and run the real configuration through
markdownlint-cli2 against [`tests/fixtures/`](tests/fixtures/): a well-formed page that passes, one seeded
violation each for line length, Title Case, file name and page length, with their reported locations, and a long page
outside the page-length scope that passes. The page-length fixtures sit under `tests/fixtures/page-length/`, which
stands in for the repository root so that they keep their real `wiki/` paths.

## Pre-Commit Hook

[`.githooks/pre-commit`](../../.githooks/pre-commit) lints staged Markdown with `lint-doc-files.sh` before the .NET
checks, and rejects the commit on a lint failure. It lints the working-tree copy of each staged file, so stage the
whole file before committing.
