// @ts-check
"use strict";

/**
 * Headings must be written in Title Case (AGENTS.md "Markdown Formatting").
 *
 * - Every word starts with a capital letter, except the minor words below, which may stay lower-case unless they are
 *   the first word of the heading or of a subtitle after a colon.
 * - Minor words: articles (a, an, the), conjunctions (and, but, or, nor) and `vs`. Prepositions are capitalised.
 * - Ignored: code spans, link destinations, inline HTML, words starting with a digit or symbol, and words that already
 *   contain an upper-case letter (acronyms and names such as `OpenCode` or `iOS`).
 * - Hyphenated words: only the first part must be capitalised (`Re-wrap` and `Re-Wrap` both pass, `re-wrap` fails).
 * - Words separated by a slash are checked separately (`Input/Output`).
 */

const MINOR_WORDS = new Set(["a", "an", "the", "and", "but", "or", "nor", "vs"]);

/** Token types whose text is not checked; their span is replaced by a neutral placeholder word. */
const MASKED_TYPES = new Set(["codeText", "resource", "htmlText", "autolink", "reference"]);

/** Placeholder that occupies a word position (so a following minor word is not "first") but is never checked. */
const PLACEHOLDER = "\u0000";

const LEADING_PUNCTUATION = /^[\s"'“‘(\[{*_~<]+/u;
const TRAILING_PUNCTUATION = /[\s"'”’)\]}*_~>.,:;!?]+$/u;

/**
 * Collect the masked ranges (0-based [start, end) offsets within the heading line) beneath a token.
 * @param {import("markdownlint").MicromarkToken} token
 * @param {number} lineNumber
 * @param {Array<[number, number]>} ranges
 */
function collectMasked(token, lineNumber, ranges) {
  for (const child of token.children) {
    if (MASKED_TYPES.has(child.type) && child.startLine === lineNumber && child.endLine === lineNumber) {
      ranges.push([child.startColumn - 1, child.endColumn - 1]);
    } else {
      collectMasked(child, lineNumber, ranges);
    }
  }
}

/**
 * Return the words of a heading's text with masked spans replaced by placeholders.
 * @param {string} line
 * @param {number} start 0-based offset of the heading text within the line
 * @param {number} end 0-based exclusive end offset
 * @param {Array<[number, number]>} ranges
 * @returns {string[]}
 */
function headingWords(line, start, end, ranges) {
  let text = "";
  let cursor = start;
  for (const [rangeStart, rangeEnd] of ranges.sort((a, b) => a[0] - b[0])) {
    if (rangeStart < cursor) {
      continue;
    }
    text += line.slice(cursor, rangeStart) + " " + PLACEHOLDER + " ";
    cursor = rangeEnd;
  }
  text += line.slice(cursor, end);
  return text.split(/\s+/u).filter((word) => word.length > 0);
}

/**
 * Check one word; returns a description of the problem or null.
 * @param {string} rawWord
 * @param {boolean} isFirst
 * @returns {string | null}
 */
function checkWord(rawWord, isFirst) {
  for (const part of rawWord.split("/")) {
    const word = part.replace(LEADING_PUNCTUATION, "").replace(TRAILING_PUNCTUATION, "");
    if (word.length === 0 || word.includes(PLACEHOLDER)) {
      continue;
    }
    if (!/^\p{Ll}/u.test(word) || /\p{Lu}/u.test(word)) {
      // Starts with a digit, symbol or capital, or already contains a capital (acronym or name).
      continue;
    }
    const firstPart = word.split("-")[0];
    if (!isFirst && MINOR_WORDS.has(firstPart.toLowerCase()) && firstPart === word) {
      continue;
    }
    return isFirst
      ? `First word "${word}" must be capitalised`
      : `Word "${word}" must be capitalised (only a, an, the, and, but, or, nor, vs may stay lower-case)`;
  }
  return null;
}

/**
 * Whether a word occupies a position for the "first word" rule: symbol-only words such as emoji do not.
 * @param {string} word
 */
function occupiesPosition(word) {
  return word.includes(PLACEHOLDER) || /[\p{L}\p{N}]/u.test(word);
}

/** @type {import("markdownlint").Rule} */
module.exports = {
  names: ["AC001", "heading-title-case"],
  description: "Headings must be in Title Case (capitalise every word except a, an, the, and, but, or, nor, vs)",
  tags: ["headings", "alleycat"],
  parser: "micromark",
  function: (params, onError) => {
    for (const token of params.parsers.micromark.tokens) {
      walk(token);
    }

    /** @param {import("markdownlint").MicromarkToken} token */
    function walk(token) {
      if (token.type === "atxHeadingText" || token.type === "setextHeadingText") {
        checkHeadingText(token);
        return;
      }
      for (const child of token.children) {
        walk(child);
      }
    }

    /** @param {import("markdownlint").MicromarkToken} token */
    function checkHeadingText(token) {
      for (let lineNumber = token.startLine; lineNumber <= token.endLine; lineNumber++) {
        const line = params.lines[lineNumber - 1];
        const start = lineNumber === token.startLine ? token.startColumn - 1 : line.length - line.trimStart().length;
        const end = lineNumber === token.endLine ? token.endColumn - 1 : line.length;
        /** @type {Array<[number, number]>} */
        const ranges = [];
        collectMasked(token, lineNumber, ranges);
        let first = lineNumber === token.startLine;
        for (const word of headingWords(line, start, end, ranges)) {
          if (!occupiesPosition(word)) {
            // A lone colon (for example right after a code span) still starts a subtitle.
            if (word.endsWith(":")) {
              first = true;
            }
            continue;
          }
          const problem = checkWord(word, first);
          if (problem) {
            onError({
              lineNumber,
              detail: problem,
              context: line.trim(),
            });
          }
          // A subtitle after a colon starts afresh: its first word is capitalised even if it is a minor word.
          first = word.replace(/[\s"'”’)\]}*_~>]+$/u, "").endsWith(":");
        }
      }
    }
  },
};

module.exports.checkWord = checkWord;
