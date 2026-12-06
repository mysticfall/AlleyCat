"use strict";

const assert = require("node:assert/strict");
const { test } = require("node:test");
const rule = require("../rules/page-length.cjs");

/** Build a page of exactly `count` lines ending in a newline. */
function pageOf(count) {
  return ["# Title", ...Array.from({ length: count - 1 }, (_, i) => `Line ${i + 2}.`)].join("\n") + "\n";
}

/** Run the page-length rule against a named page and return the error details. */
async function lintPage(name, markdown, config = true) {
  const { lint } = await import("markdownlint/promise");
  const results = await lint({
    strings: { [name]: markdown },
    config: { default: false, "page-length": config },
    customRules: [rule],
  });
  return results[name].map((error) => error.errorDetail);
}

test("passes a scoped page at the limit", async () => {
  for (const name of ["wiki/game/speech.md", "wiki/engineering/minds/index.md", "wiki/workflow/principles.md"]) {
    assert.deepEqual(await lintPage(name, pageOf(400)), [], name);
  }
});

test("fails a scoped page over the limit and names the split", async () => {
  const errors = await lintPage("wiki/engineering/speech.md", pageOf(401));
  assert.equal(errors.length, 1);
  assert.match(errors[0], /401 lines exceed the limit of 400/u);
  assert.match(errors[0], /split the page into speech\/index\.md plus subpages/u);
});

test("an over-long index page is told to move sections into subpages", async () => {
  const errors = await lintPage("wiki/game/minds/index.md", pageOf(401));
  assert.equal(errors.length, 1);
  assert.match(errors[0], /move sections into subpages of this folder, linked from index\.md/u);
});

test("counts front matter lines", async () => {
  const frontMatter = "---\ntitle: Speech\n---\n";
  assert.equal((await lintPage("wiki/game/speech.md", frontMatter + pageOf(398))).length, 1);
  assert.deepEqual(await lintPage("wiki/game/speech.md", frontMatter + pageOf(397)), []);
});

test("ignores long files outside the scope", async () => {
  for (const name of ["wiki/long-page.md", "wiki/index.md", "README.md", ".opencode/a/SKILL.md"]) {
    assert.deepEqual(await lintPage(name, pageOf(1000)), [], name);
  }
});

test("uses the configured limit and paths", async () => {
  assert.equal((await lintPage("wiki/game/a.md", pageOf(11), { maximum: 10 })).length, 1);
  assert.deepEqual(await lintPage("wiki/game/a.md", pageOf(1000), { paths: ["docs/**/*.md"] }), []);
  assert.equal((await lintPage("docs/a.md", pageOf(401), { paths: ["docs/**/*.md"] })).length, 1);
});
