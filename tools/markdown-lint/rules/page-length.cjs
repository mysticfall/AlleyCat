// @ts-check
"use strict";

const path = require("node:path");

/** Default maximum number of lines; override with the rule's `maximum` option. */
const DEFAULT_MAXIMUM = 400;

/** Feature and workflow pages checked by default (repository-relative globs); override with the `paths` option. */
const DEFAULT_PATHS = ["wiki/game/**/*.md", "wiki/engineering/**/*.md", "wiki/workflow/**/*.md"];

/**
 * Normalise the linted file name to a POSIX path relative to the current directory. The lint commands run from the
 * repository root, so this is the repository-relative path.
 * @param {string} name
 */
function relativeName(name) {
  const relative = path.isAbsolute(name) ? path.relative(process.cwd(), name) : path.normalize(name);
  return relative.split(path.sep).join("/");
}

/**
 * Count a file's lines as `wc -l` does for files ending in a newline (MD047 requires one): front matter
 * included, and a final newline does not start an extra line.
 * @param {import("markdownlint").RuleParams} params
 */
function countLines(params) {
  const { lines } = params;
  const trailingEmpty = lines.length > 0 && lines[lines.length - 1] === "" ? 1 : 0;
  return params.frontMatterLines.length + lines.length - trailingEmpty;
}

/** @type {import("markdownlint").Rule} */
module.exports = {
  names: ["AC003", "page-length"],
  description: "Feature and workflow pages must not exceed the line limit; split a longer page into a folder",
  tags: ["length", "alleycat"],
  parser: "none",
  function: (params, onError) => {
    const maximum = Number.isInteger(params.config?.maximum) ? params.config.maximum : DEFAULT_MAXIMUM;
    const paths = Array.isArray(params.config?.paths) ? params.config.paths : DEFAULT_PATHS;
    const name = relativeName(params.name);
    if (!paths.some((/** @type {string} */ pattern) => path.posix.matchesGlob(name, pattern))) {
      return;
    }
    const count = countLines(params);
    if (count <= maximum) {
      return;
    }
    const area = path.posix.basename(name, ".md");
    const split =
      area === "index"
        ? "move sections into subpages of this folder, linked from index.md"
        : `split the page into ${area}/index.md plus subpages`;
    onError({
      lineNumber: 1,
      detail: `${count} lines exceed the limit of ${maximum}; ${split} (see tools/markdown-lint/README.md)`,
    });
  },
};
