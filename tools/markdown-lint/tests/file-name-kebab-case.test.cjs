"use strict";

const assert = require("node:assert/strict");
const { test } = require("node:test");
const rule = require("../rules/file-name-kebab-case.cjs");

/** Run the file-name rule against a file name and return the error details. */
async function lintName(name, config = true) {
  const { lint } = await import("markdownlint/promise");
  const results = await lint({
    strings: { [name]: "# Title\n" },
    config: { default: false, "file-name-kebab-case": config },
    customRules: [rule],
  });
  return results[name].map((error) => error.errorDetail);
}

test("accepts lower-case kebab-case names", async () => {
  for (const name of ["index.md", "wiki/engineering/001-area/index.md", "arm-ik-contract.md", "a1.md"]) {
    assert.deepEqual(await lintName(name), [], name);
  }
});

test("accepts tool-required names by default", async () => {
  for (const name of ["README.md", ".opencode/skills/qmd/SKILL.md", "AGENTS.md"]) {
    assert.deepEqual(await lintName(name), [], name);
  }
});

test("rejects upper-case, underscore, space and doubled-hyphen names", async () => {
  for (const name of ["Index.md", "bad_name.md", "bad name.md", "bad--name.md", "-bad.md", "CHANGELOG.md"]) {
    const errors = await lintName(name);
    assert.equal(errors.length, 1, name);
    assert.match(errors[0], /must match/u);
  }
});

test("uses the configured allow-list", async () => {
  assert.deepEqual(await lintName("CHANGELOG.md", { allowed: ["CHANGELOG.md"] }), []);
  assert.equal((await lintName("README.md", { allowed: [] })).length, 1);
});
