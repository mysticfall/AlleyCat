// @ts-check
"use strict";

// Single source of truth for which Markdown files the documentation lint covers.
//
//   node coverage.cjs --all           Print every covered file known to git (tracked or untracked, not ignored).
//   node coverage.cjs <file>...       Print the covered subset of the given files (paths relative to the cwd).
//
// Printed paths are relative to the repository root.

const childProcess = require("node:child_process");
const fs = require("node:fs");
const path = require("node:path");

const REPO_ROOT = path.resolve(__dirname, "..", "..", "..");

/** Covered files: the wiki vault, OpenCode configuration, the agent entrypoint and every README. */
const INCLUDE = ["wiki/**/*.md", ".opencode/**/*.md", "AGENTS.md", "README.md", "**/README.md"];

/** Excluded even when an include pattern matches: dependencies, third-party addons and generated files. */
const EXCLUDE = [
  "**/node_modules/**",
  "game/addons/**",
  ".git/**",
  ".opencode/skills/godot-visual-verification/references/gdscript-api.md",
];

/**
 * @param {string} relativePath POSIX path relative to the repository root
 * @returns {boolean}
 */
function isCovered(relativePath) {
  const matches = (/** @type {string} */ pattern) => path.posix.matchesGlob(relativePath, pattern);
  return INCLUDE.some(matches) && !EXCLUDE.some(matches);
}

/**
 * @param {string} file path relative to the current directory or absolute
 * @returns {string | null} POSIX path relative to the repository root, or null when outside it
 */
function toRepoRelative(file) {
  const relative = path.relative(REPO_ROOT, path.resolve(file));
  if (relative.startsWith("..") || path.isAbsolute(relative)) {
    return null;
  }
  return relative.split(path.sep).join("/");
}

function listAll() {
  const output = childProcess.execFileSync(
    "git",
    ["ls-files", "--cached", "--others", "--exclude-standard", "-z", "--", "*.md"],
    { cwd: REPO_ROOT, encoding: "utf8", maxBuffer: 64 * 1024 * 1024 },
  );
  return output
    .split("\0")
    .filter((file) => file.length > 0 && isCovered(file) && fs.existsSync(path.join(REPO_ROOT, file)))
    .sort();
}

function main() {
  const args = process.argv.slice(2);
  const files =
    args.length === 1 && args[0] === "--all"
      ? listAll()
      : args
          .map(toRepoRelative)
          .filter((file) => file !== null && isCovered(file) && fs.existsSync(path.join(REPO_ROOT, file)));
  for (const file of new Set(files)) {
    process.stdout.write(`${file}\n`);
  }
}

if (require.main === module) {
  main();
}

module.exports = { isCovered, REPO_ROOT };
