from __future__ import annotations

import subprocess
import sys
import unittest
from pathlib import Path
from tempfile import TemporaryDirectory

TOOL_ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(TOOL_ROOT / "implementation"))

import spec_citation_check as check  # noqa: E402

FILES_COMMAND = TOOL_ROOT / "commands" / "check-spec-citation-files.sh"


def cite(area: str, number: str, suffix: str = "") -> str:
    """Build a citation at run time so this file never contains one literally."""
    return f"{area}-{number}{suffix}"


# Clause letters and the retired folder, split so this file holds no literal citation.
TR = "T" "R"
SPECS_PATH = "wiki/" "specs"


def rules(text: str) -> list[str]:
    return [rule for _, _, rule, _ in check.find_citations(text)]


class FindCitationsTests(unittest.TestCase):
    def test_seeded_citations_are_found_with_line_and_column(self) -> None:
        text = "\n".join(
            [
                "/// Plain sentence.",
                f"/// Keeps the hold ({cite('AI', '002')} {TR}-18).",
                f"# Shared backend under {cite('CORE', '011', '-T' 'AC-004')}.",
                f"// {cite('MIND-AC', '001')}: tool preference.",
                f"// Settle easing (ANIM {TR}2).",
                f"// Pass radius, {TR} 21 orbit.",
                f"see {SPECS_PATH}/testing/001-test-framework",
                f"// {cite('KIMODO-SET', '002')} gate.",
            ]
        )

        findings = list(check.find_citations(text))

        self.assertEqual(
            [(line, rule) for line, _, rule, _ in findings],
            [
                (2, "spec ID"),
                (2, "requirement clause"),
                (3, "spec ID"),
                (4, "acceptance ID"),
                (5, "spec clause"),
                (6, "requirement clause"),
                (7, "spec path"),
                (8, "spec ID"),
            ],
        )
        line, column, _, matched = findings[0]
        self.assertEqual((line, column, matched), (2, 21, cite("AI", "002")))

    def test_clean_text_and_lookalikes_pass(self) -> None:
        text = "\n".join(
            [
                "/// Keeps the hold until the provider settles.",
                "version = 4.6.1-stable; sha256 = a1b2c3d4e5f6; uuid 3f2a-001b",
                "SHA-256 digest, IEEE-754 doubles, UTF-8 text, x86-64 builds",
                "Lint rule AC003 checks page length; HEAD-1 stays; TR808 drum machine",
                "PROTRACTOR-123, AIR-002 and XRAY-003 are not area IDs",
                "CHARGER TR mode, track 21",
                "res://wiki/game/index.md and wiki/engineering pages",
            ]
        )

        self.assertEqual(list(check.find_citations(text)), [])

    def test_one_finding_per_citation_even_when_rules_overlap(self) -> None:
        self.assertEqual(rules(f"({cite('NAV', '001')} {TR}18)"), ["spec ID", "requirement clause"])
        self.assertEqual(rules(f"{cite('ANIM', '003', '-VAR-' 'AC-001')}"), ["spec ID"])


class CoverageTests(unittest.TestCase):
    def test_excluded_paths(self) -> None:
        for path in (
            "game/.godot/editor/x.cfg",
            "game/addons/vendor/plugin.gd",
            "tools/markdown-lint/node_modules/pkg/readme.md",
        ):
            with self.subTest(path=path):
                self.assertFalse(check.is_covered(path))

    def test_included_paths(self) -> None:
        for path in ("game/src/Mind/Mind.cs", "wiki/game/index.md", ".opencode/skills/x/SKILL.md", "README.md"):
            with self.subTest(path=path):
                self.assertTrue(check.is_covered(path))

    def test_binary_files_are_skipped(self) -> None:
        with TemporaryDirectory() as directory:
            root = Path(directory)
            (root / "image.png").write_bytes(b"\x89PNG\0\0" + cite("AI", "002").encode())
            (root / "notes.txt").write_text(f"see {cite('AI', '002')}\n", encoding="utf-8")

            findings = check.check_files(root, ["image.png", "notes.txt"])

        self.assertEqual([finding.path for finding in findings], ["notes.txt"])


class FilesCommandTests(unittest.TestCase):
    """Runs the supported command against seeded files inside this repository's temporary area."""

    def setUp(self) -> None:
        repository = Path(
            subprocess.run(
                ["git", "rev-parse", "--show-toplevel"],
                cwd=TOOL_ROOT,
                capture_output=True,
                text=True,
                check=True,
            ).stdout.strip()
        )
        scratch = repository / "game" / "temp" / "spec-citation-check-tests"
        scratch.mkdir(parents=True, exist_ok=True)
        self._scratch = TemporaryDirectory(dir=scratch)
        self.directory = Path(self._scratch.name)
        self.repository = repository

    def tearDown(self) -> None:
        self._scratch.cleanup()

    def run_command(self, *paths: Path) -> subprocess.CompletedProcess[str]:
        return subprocess.run(
            [str(FILES_COMMAND), *map(str, paths)],
            cwd=self.repository,
            capture_output=True,
            text=True,
            check=False,
        )

    def test_seeded_violation_fails_with_file_and_line(self) -> None:
        seeded = self.directory / "Seeded.cs"
        seeded.write_text(f"// ok\n/// Retained ({cite('XR', '002')} {TR}48).\n", encoding="utf-8")

        completed = self.run_command(seeded)

        self.assertEqual(completed.returncode, 1, completed.stderr)
        relative = seeded.relative_to(self.repository).as_posix()
        self.assertIn(f"{relative}:2:15: spec ID citation", completed.stdout)

    def test_clean_file_passes(self) -> None:
        clean = self.directory / "Clean.cs"
        clean.write_text("/// The hold stays retained until the provider settles.\n", encoding="utf-8")

        completed = self.run_command(clean)

        self.assertEqual(completed.returncode, 0, completed.stdout + completed.stderr)
        self.assertEqual(completed.stdout, "")

    def test_missing_arguments_are_rejected(self) -> None:
        completed = self.run_command()

        self.assertEqual(completed.returncode, 2)


if __name__ == "__main__":
    unittest.main()
