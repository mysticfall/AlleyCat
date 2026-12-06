// @ts-check
"use strict";

const path = require("node:path");

/** Lower-case kebab-case Markdown file names. */
const KEBAB_CASE = /^[a-z0-9]+(-[a-z0-9]+)*\.md$/u;

/** Names that tools require verbatim; override with the rule's `allowed` option. */
const DEFAULT_ALLOWED = ["AGENTS.md", "README.md", "SKILL.md"];

/** @type {import("markdownlint").Rule} */
module.exports = {
  names: ["AC002", "file-name-kebab-case"],
  description: "Markdown file names must be lower-case kebab-case (tool-required names such as README.md excepted)",
  tags: ["files", "alleycat"],
  parser: "none",
  function: (params, onError) => {
    const allowed = Array.isArray(params.config?.allowed) ? params.config.allowed : DEFAULT_ALLOWED;
    const name = path.basename(params.name);
    if (!name.endsWith(".md") || KEBAB_CASE.test(name) || allowed.includes(name)) {
      return;
    }
    onError({
      lineNumber: 1,
      detail: `File name "${name}" must match [a-z0-9]+(-[a-z0-9]+)*.md or be one of: ${allowed.join(", ")}`,
    });
  },
};
