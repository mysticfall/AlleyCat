"""Fail on retired specification-ID citations and specification-path citations in repository text files."""

from __future__ import annotations

import argparse
import re
import subprocess
import sys
from collections.abc import Iterable, Iterator
from dataclasses import dataclass
from pathlib import Path

# Area prefixes of the retired numbered specifications.
_AREAS = (
    "AI|ANIM|BODY|CHAR|CORE|CTRL|IK|INTR|ITEM|KIMODO|NAV|RIG|SCN|SPCH|TEST|TMPL|UI|VISION|XR"
)

# Each rule names one citation shape. Patterns are deliberately anchored on the retired area prefixes or the
# requirement-clause letters so that version strings, hashes and ordinary identifiers do not match.
RULES: tuple[tuple[str, re.Pattern[str]], ...] = (
    # Area IDs, optionally qualified or suffixed: an area ID, a qualified area ID, a sub-area ID.
    (
        "spec ID",
        re.compile(rf"\b(?:[A-Z]+-)*(?:{_AREAS})(?:-[A-Z]+)*-[0-9]{{3}}(?:-[A-Z]+(?:-[A-Z]+)*-[0-9]{{3}})*\b"),
    ),
    # Acceptance-criterion IDs that stand on their own.
    ("acceptance ID", re.compile(r"\b(?:[A-Z]+-)*(?:TAC|UAC|[A-Z]+-AC)-[0-9]{3}\b")),
    # Area shorthand followed by a clause, such as an area name and a technical-requirement number.
    ("spec clause", re.compile(rf"\b(?:{_AREAS})\s+(?:TR|UR|AC)-?\s?[0-9]+")),
    # Bare requirement clauses: technical, user and acceptance requirement numbers.
    ("requirement clause", re.compile(r"\b(?:TR|UR)-?[0-9]{1,2}[a-z]?\b|\bTR [0-9]{1,2}\b|\bAC-?T?[0-9]{1,2}\b")),
    # Paths into the retired specification folder.
    ("spec path", re.compile(r"wiki/" r"specs\b")),
)

# Paths outside coverage: generated engine state, third-party addons and dependencies.
EXCLUDED_PREFIXES = ("game/.godot/", "game/addons/", ".git/")
EXCLUDED_COMPONENTS = frozenset({"node_modules", ".git"})

_BINARY_PROBE_BYTES = 8192


@dataclass(frozen=True)
class Finding:
    path: str
    line: int
    column: int
    rule: str
    text: str

    def format(self) -> str:
        return f"{self.path}:{self.line}:{self.column}: {self.rule} citation '{self.text}'"


def is_covered(relative_path: str) -> bool:
    """Whether a repository-relative POSIX path is inside check coverage."""
    path = relative_path.replace("\\", "/")
    if path.startswith("./"):
        path = path[2:]
    if any(path.startswith(prefix) for prefix in EXCLUDED_PREFIXES):
        return False
    return not any(component in EXCLUDED_COMPONENTS for component in path.split("/"))


def find_citations(text: str) -> Iterator[tuple[int, int, str, str]]:
    """Yield (line, column, rule, matched text) for every citation in the text, in reading order."""
    for line_number, line in enumerate(text.splitlines(), start=1):
        hits: dict[int, tuple[int, str, str]] = {}
        for rule, pattern in RULES:
            for match in pattern.finditer(line):
                start = match.start()
                # Report one finding per position; the first, most specific rule wins.
                if start not in hits:
                    hits[start] = (match.end(), rule, match.group(0))
        covered_until = -1
        for start in sorted(hits):
            end, rule, matched = hits[start]
            if start < covered_until:
                continue
            covered_until = end
            yield line_number, start + 1, rule, matched


def read_text(path: Path) -> str | None:
    """Read a file as UTF-8 text, or return None for binary or undecodable content."""
    try:
        data = path.read_bytes()
    except (FileNotFoundError, IsADirectoryError):
        return None
    if b"\0" in data[:_BINARY_PROBE_BYTES]:
        return None
    try:
        return data.decode("utf-8")
    except UnicodeDecodeError:
        return None


def check_files(root: Path, relative_paths: Iterable[str]) -> list[Finding]:
    findings: list[Finding] = []
    for relative in sorted(set(relative_paths)):
        if not is_covered(relative):
            continue
        text = read_text(root / relative)
        if text is None:
            continue
        for line, column, rule, matched in find_citations(text):
            findings.append(Finding(relative, line, column, rule, matched))
    return findings


def repository_root() -> Path:
    completed = subprocess.run(
        ["git", "rev-parse", "--show-toplevel"], capture_output=True, text=True, check=True
    )
    return Path(completed.stdout.strip())


def repository_files(root: Path) -> list[str]:
    """Tracked files plus untracked files that are not ignored, relative to the root."""
    completed = subprocess.run(
        ["git", "ls-files", "-z", "--cached", "--others", "--exclude-standard"],
        cwd=root,
        capture_output=True,
        check=True,
    )
    return [entry for entry in completed.stdout.decode("utf-8").split("\0") if entry]


def to_relative(root: Path, argument: str) -> str | None:
    candidate = Path(argument)
    absolute = candidate if candidate.is_absolute() else Path.cwd() / candidate
    try:
        return absolute.resolve().relative_to(root.resolve()).as_posix()
    except ValueError:
        return None


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(
        description="Fail on retired specification-ID citations and specification-path citations."
    )
    parser.add_argument(
        "paths",
        nargs="*",
        help="Files to check. Without paths, every covered tracked or unignored file in the repository is checked.",
    )
    parser.add_argument("--all", action="store_true", help="Check the whole repository coverage.")
    arguments = parser.parse_args(argv)

    root = repository_root()
    if arguments.all:
        relative_paths = repository_files(root)
    else:
        if not arguments.paths:
            parser.error("pass file paths, or --all for the whole repository")
        relative_paths = [path for path in (to_relative(root, value) for value in arguments.paths) if path]

    findings = check_files(root, relative_paths)
    for finding in findings:
        print(finding.format())
    if findings:
        files = len({finding.path for finding in findings})
        print(
            f"Found {len(findings)} specification citation(s) in {files} file(s). "
            "State the rule in plain words instead of citing a specification.",
            file=sys.stderr,
        )
        return 1
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
