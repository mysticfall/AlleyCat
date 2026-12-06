"use strict";

// End-to-end checks through the real configuration and markdownlint-cli2 binary.

const assert = require("node:assert/strict");
const childProcess = require("node:child_process");
const path = require("node:path");
const { test } = require("node:test");
const { isCovered } = require("../implementation/coverage.cjs");

const TOOL_ROOT = path.resolve(__dirname, "..");
const LINTER = path.join(TOOL_ROOT, "node_modules", ".bin", "markdownlint-cli2");
const CONFIG = path.join(TOOL_ROOT, ".markdownlint-cli2.jsonc");
const FIXTURES = path.join(__dirname, "fixtures");

/**
 * Lint one fixture with the project configuration and return the exit status and output.
 * @param {string} relativePath path relative to `cwd`, as the lint commands pass repository-relative paths
 * @param {string} cwd directory standing in for the repository root
 */
function lintFixture(relativePath, cwd = FIXTURES) {
  const result = childProcess.spawnSync(LINTER, ["--config", CONFIG, `:${relativePath}`], {
    cwd,
    encoding: "utf8",
  });
  return { status: result.status, output: `${result.stdout}${result.stderr}` };
}

/** A stand-in repository root holding page-length fixtures under their real wiki paths. */
const PAGE_LENGTH_ROOT = path.join(FIXTURES, "page-length");

test("a well-formed page passes", () => {
  const { status, output } = lintFixture("pass/well-formed-page.md");
  assert.equal(status, 0, output);
});

test("an over-long prose line fails with its location", () => {
  const { status, output } = lintFixture("fail/line-too-long.md");
  assert.equal(status, 1);
  assert.match(output, /fail\/line-too-long\.md:3:121 error MD013\/line-length/u);
});

test("a heading not in Title Case fails with its location", () => {
  const { status, output } = lintFixture("fail/heading-not-title-case.md");
  assert.equal(status, 1);
  assert.match(output, /fail\/heading-not-title-case\.md:3 error AC001\/heading-title-case .*"to"/u);
});

test("a file name that is not kebab-case fails", () => {
  const { status, output } = lintFixture("fail/Bad_File_Name.md");
  assert.equal(status, 1);
  assert.match(output, /fail\/Bad_File_Name\.md:1 error AC002\/file-name-kebab-case/u);
});

test("a feature page over 400 lines fails and names the split", () => {
  const { status, output } = lintFixture("wiki/engineering/long-page.md", PAGE_LENGTH_ROOT);
  assert.equal(status, 1);
  assert.match(
    output,
    /wiki\/engineering\/long-page\.md:1 error AC003\/page-length .*401 lines exceed the limit of 400; split the page into long-page\/index\.md plus subpages/u,
  );
});

test("a long page outside the feature and workflow folders passes", () => {
  const { status, output } = lintFixture("wiki/long-page.md", PAGE_LENGTH_ROOT);
  assert.equal(status, 0, output);
});

test("coverage includes the documentation set and excludes generated and third-party files", () => {
  for (const file of ["wiki/index.md", ".opencode/skills/qmd/SKILL.md", "AGENTS.md", "README.md", "docker/README.md"]) {
    assert.ok(isCovered(file), file);
  }
  for (const file of [
    ".opencode/skills/godot-visual-verification/references/gdscript-api.md",
    "game/addons/foo/README.md",
    "tools/markdown-lint/node_modules/x/README.md",
    "game/lore/some-fixture.md",
    "tools/markdown-lint/tests/fixtures/fail/line-too-long.md",
    "tools/markdown-lint/tests/fixtures/page-length/wiki/engineering/long-page.md",
  ]) {
    assert.ok(!isCovered(file), file);
  }
});
