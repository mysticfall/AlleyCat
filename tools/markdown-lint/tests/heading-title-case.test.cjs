"use strict";

const assert = require("node:assert/strict");
const { test } = require("node:test");
const rule = require("../rules/heading-title-case.cjs");

/** Lint a Markdown string with only the Title Case rule enabled and return its error lines and details. */
async function lintHeadings(markdown) {
  const { lint } = await import("markdownlint/promise");
  const results = await lint({
    strings: { doc: markdown },
    config: { default: false, "heading-title-case": true },
    customRules: [rule],
  });
  return results.doc.map((error) => ({ line: error.lineNumber, detail: error.errorDetail }));
}

test("accepts Title Case headings with house-style exceptions", async () => {
  const errors = await lintHeadings(
    [
      "# A Platform For Authors",
      "## Speaking To Characters and the World",
      "## Read the `config file` With [Links](https://example.com/lower-case-target)",
      "## OpenCode, XR and iOS Support",
      "## Re-wrap Or Re-Wrap",
      "## Input/Output: 3D Space",
      "## ⚠️ Project Status",
      "## `snake_case` and Friends",
      "Setext Heading Too",
      "------------------",
    ].join("\n\n"),
  );
  assert.deepEqual(errors, []);
});

test("rejects a lower-case preposition", async () => {
  const errors = await lintHeadings("# Speaking to Characters\n");
  assert.equal(errors.length, 1);
  assert.equal(errors[0].line, 1);
  assert.match(errors[0].detail, /"to"/u);
});

test("rejects a lower-case first word, even an article", async () => {
  assert.match((await lintHeadings("# the Beginning\n"))[0].detail, /First word "the"/u);
  assert.match((await lintHeadings("## ⚠️ status Report\n"))[0].detail, /First word "status"/u);
});

test("rejects a lower-case first part of a hyphenated word", async () => {
  const errors = await lintHeadings("# Lines That re-wrap\n");
  assert.equal(errors.length, 1);
  assert.match(errors[0].detail, /"re-wrap"/u);
});

test("checks link text but not link targets or code spans", async () => {
  assert.deepEqual(await lintHeadings("# See [the Docs](lower/case.md) For `lower case`\n"), []);
  assert.match((await lintHeadings("# See [lower Text](Target.md)\n"))[0].detail, /"lower"/u);
});

test("allows a lower-case vs but requires a capitalised etc", async () => {
  assert.deepEqual(await lintHeadings("# Local vs Cloud Models\n"), []);
  assert.match((await lintHeadings("# Voices, Faces, etc\n"))[0].detail, /"etc"/u);
});

test("capitalises the first word of a subtitle after a colon", async () => {
  assert.deepEqual(await lintHeadings("# Why: The Limits Of Language Models\n"), []);
  const errors = await lintHeadings("# Why: the Limits Of Language Models\n");
  assert.equal(errors.length, 1);
  assert.match(errors[0].detail, /First word "the"/u);
  assert.match((await lintHeadings("# The `Foo`: the Bar\n"))[0].detail, /First word "the"/u);
});

test("rejects lower-case setext headings", async () => {
  const errors = await lintHeadings("Bad heading\n===========\n");
  assert.equal(errors.length, 1);
  assert.match(errors[0].detail, /"heading"/u);
});
