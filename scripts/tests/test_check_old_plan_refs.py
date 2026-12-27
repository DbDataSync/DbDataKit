import os
import subprocess
import sys
import tempfile
import time
import unittest
from unittest import mock

sys.path.insert(0, os.path.join(os.path.dirname(__file__), ".."))
import check_old_plan_refs as check  # noqa: E402

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))


def tree(files):
    root = tempfile.mkdtemp(prefix="old-plan-refs-")
    for rel, text in files.items():
        path = os.path.join(root, rel)
        os.makedirs(os.path.dirname(path), exist_ok=True)
        with open(path, "wb") as f:
            f.write(text if isinstance(text, bytes) else text.encode("utf-8"))
    return root


def matches(line):
    return check.PATTERN.findall(line)


class Patterns(unittest.TestCase):
    def test_the_references_of_the_deleted_plans_match(self):
        for line, expected in [
            ("// plan 33 SC23: the Sync server is gone", ["plan 33 SC23"]),
            ("(plan 28c E17)", ["plan 28c E17"]),
            ("Plan 32, RC05: the report browser", ["Plan 32, RC05"]),
            ("(plan 13a, L06)", ["plan 13a, L06"]),
            ("plan 27a, decision SD13", ["plan 27a, decision SD13"]),
            ("see plan 20.", ["plan 20"]),
            ("28c E17 and 22a QG11", ["28c E17", "22a QG11"]),
            ("(22a, QG11)", ["22a, QG11"]),
            ("GP16, DBR17, QE5 and ED12", ["GP16", "DBR17", "QE5", "ED12"]),
            ("SC20p and SC23d2", ["SC20p", "SC23d2"]),
            ("see docs/plans/33-fewer-services.md", ["docs/plans/3"]),
        ]:
            with self.subTest(line):
                self.assertEqual(expected, matches(line))

    def test_the_planning_ids_of_today_do_not_match(self):
        for line in ("CODECLEANUP-6 and CODECLEANUP-P4", "INSTALLER-3, KNOWLEDGE-10", "UI-3", "a GP-1 b", "backup/codecleanup-6"):
            with self.subTest(line):
                self.assertEqual([], matches(line))

    def test_what_only_looks_like_a_reference_does_not_match(self):
        for line in (
            "plan 2 if a refresh login is needed", "Plan 2026-10-12-7a515c7a: 12 step(s)", "plans 1:1 mappings",
            "X86 = 32, X64 = 64", "PG14+", "E17 alone", "decision D8", "ED25519", "the folder docs/plans holds the old plans",
            "path/SC23",
        ):
            with self.subTest(line):
                self.assertEqual([], matches(line))



def phase_refs(line, rel="src/a.cs"):
    return check._phase_refs(rel, line)


def refs(text, rel="src/a.cs"):
    return [(number, found) for number, found in check.references(text, rel)]


class PhasePatterns(unittest.TestCase):
    def test_a_phase_named_by_the_word_matches(self):
        for line, expected in [
            ("see phase 109h for why", ["phase 109h"]),
            ("its phase-90 cache", ["phase-90"]),
            ("every pre-phase-168V driver.yaml", ["pre-phase-168V"]),
            ("Phase 35. The diff sits", ["Phase 35"]),
        ]:
            with self.subTest(line):
                self.assertEqual(expected, phase_refs(line))

    def test_phases_of_builds_own_plan_in_its_docs_do_not_match(self):
        self.assertEqual([], phase_refs("(implementation plan phases 5 and 6)", "DbDataBuild/docs/concepts.md"))
        self.assertEqual(["phases 5"], phase_refs("(implementation plan phases 5 and 6)", "DbDataSync/docs/x.md"))
        self.assertEqual(["phase 5"], phase_refs("see phase 5", "DbDataBuild/docs/concepts.md"))

    def test_a_bare_phase_id_with_a_capital_letter_matches(self):
        for line, expected in [
            ("convention 187J/the CT reader use", ["187J"]),
            ("// 185J/186J's confirmed decision", ["185J/186J"]),
            ("Public, 167V, so a script", ["167V"]),
        ]:
            with self.subTest(line):
                self.assertEqual(expected, phase_refs(line))

    def test_a_bare_phase_id_with_a_small_letter_matches(self):
        for line, expected in [
            ("(a compiled plugin, 109h)", ["109h"]),
            ("providers get (109h/109i)", ["109h/109i"]),
            ("held since 109d, exercised", ["109d"]),
            ("the pre-175M contract", ["pre-175M"]),
        ]:
            with self.subTest(line):
                self.assertEqual(expected, phase_refs(line))

    def test_numbers_with_a_suffix_or_a_unit_do_not_match(self):
        for line in (
            "Assert.Equal(42L, value);", "var max = 100M;", "x = 7D + 1F + 3U;", "Assert.Equal(128u, n);", "timeout: 100m", "sleep 30s",
            "keep 100d of history", "90s later", "sed -n '2,20p'", "M20 20l-4.5-4.5", "0x1Fh", "a 64L cap", "rgb #3d4", "v1.5.6", "x86 and x64",
            "plan 2", "a 30-day window",
        ):
            with self.subTest(line):
                self.assertEqual([], phase_refs(line))

    def test_a_reference_split_over_two_comment_lines_matches(self):
        for text in (
            "/// built on phase\n/// 124's on-demand sweep\n",
            "// see phase\n// 195S, on a relationship\n",
            "# Phase\n# 154, then\n",
            "<!-- See phase\n     165V's retrospective -->\n",
            "see plan\n * 33 for why\n",
        ):
            with self.subTest(text):
                found = refs(text)
                self.assertEqual(1, len(found), found)
                self.assertEqual(1, found[0][0])

    def test_words_that_only_end_a_line_before_a_number_do_not_match(self):
        self.assertEqual([], refs("the explain\n// 124 rows\n"))
        self.assertEqual([], refs("a phase\nof work\n"))

class CheckOldPlanRefs(unittest.TestCase):
    def run_check(self, files):
        return check.check(tree(files))

    def test_the_repository_passes(self):
        problems, _ = check.check(ROOT)
        self.assertEqual([], problems)

    def test_the_repository_is_checked_in_a_few_seconds(self):
        # CPU time of this process, not wall clock: the script tests run in parallel parts, which share the machine's processors
        start = time.process_time()
        check.check(ROOT)
        self.assertLess(time.process_time() - start, 10)

    def test_each_file_is_read_once(self):
        root = tree({"a.md": "GP16\n", "src/b.cs": "ok\n", check.BASELINE: "a.md: 1\n"})
        read = []

        def counting(path, *args, **kwargs):
            read.append(os.path.relpath(path, root).replace(os.sep, "/"))
            return open(path, *args, **kwargs)

        with mock.patch.object(check, "open", counting, create=True):
            check.check(root)
        # the baseline is read to be parsed; it is not scanned
        self.assertEqual(["a.md", check.BASELINE, "src/b.cs"], sorted(read))

    def test_a_new_reference_fails_naming_the_file_and_the_line(self):
        problems, _ = self.run_check({"src/a.cs": "ok\n// plan 33 SC23: gone\n"})
        self.assertEqual(1, len(problems), problems)
        self.assertTrue(problems[0].startswith("src/a.cs:2: "), problems[0])
        self.assertIn("plan 33 SC23", problems[0])

    def test_any_text_file_is_scanned_and_binary_is_not(self):
        problems, _ = self.run_check({"docs/a.md": "GP16\n", "x/w.yml": "# plan 28c\n", "bin.png": b"\0GP16"})
        self.assertEqual(["docs/a.md:1", "x/w.yml:1"], sorted(":".join(p.split(":", 2)[:2]) for p in problems))

    def test_a_baselined_file_passes(self):
        problems, warnings = self.run_check({"docs/p.md": "plan 33 SC23 and GP16\n", check.BASELINE: "docs/p.md: 2\n"})
        self.assertEqual(([], []), (problems, warnings))

    def test_more_than_the_baseline_fails_and_lists_the_lines(self):
        problems, _ = self.run_check({"docs/p.md": "GP16\nok\nGP17\n", check.BASELINE: "docs/p.md: 1\n"})
        self.assertEqual(["docs/p.md:1", "docs/p.md:3"], [":".join(p.split(":", 2)[:2]) for p in problems])
        self.assertIn("2 references, the baseline allows 1", problems[0])

    def test_a_falling_count_warns_and_passes(self):
        problems, warnings = self.run_check({"docs/p.md": "GP16\n", check.BASELINE: "docs/p.md: 3\n"})
        self.assertEqual([], problems)
        self.assertEqual(1, len(warnings), warnings)
        self.assertIn("can shrink", warnings[0])

    def test_a_baseline_line_without_a_reference_warns(self):
        problems, warnings = self.run_check({"docs/p.md": "clean\n", check.BASELINE: "docs/p.md: 1\ngone.md: 2\n"})
        self.assertEqual([], problems)
        self.assertEqual(2, len(warnings), warnings)
        self.assertTrue(all("delete the line" in w for w in warnings), warnings)

    def test_out_of_scope_paths_are_skipped(self):
        text = "plan 33 SC23\n"
        problems, _ = self.run_check({
            "planning/CODECLEANUP.md": text, "docs/releases.md": text, "docs/release-notes-pending.md": text, "docs/release-notes/1.0.md": text,
            "docs/ci-lessons.md": text, "DbDataBuild/docs/research/x.md": text, "scripts/rename_x.py": text, "scripts/tests/test_rename_x.py": text,
            check.BASELINE: "# comment\n",
        })
        self.assertEqual([], problems)

    def test_shrink_lowers_and_deletes_lines_but_never_raises_or_adds(self):
        root = tree({
            "a.md": "GP16\n", "b.md": "clean\n", "c.md": "GP16 GP17 GP18\n", "d.md": "GP16\n",
            check.BASELINE: "# head\na.md: 3\nb.md: 1\nc.md: 2\n",
        })
        self.assertEqual(2, check.shrink_baseline(root))
        with open(os.path.join(root, check.BASELINE), encoding="utf-8") as f:
            self.assertEqual("# head\na.md: 1\nc.md: 2\n", f.read())

    def test_a_malformed_baseline_line_is_refused(self):
        with self.assertRaises(ValueError):
            self.run_check({"a.md": "x\n", check.BASELINE: "docs/p.md\n"})

    def test_the_command_fails_on_a_new_reference(self):
        root = tree({"a.md": "GP16\n"})
        result = subprocess.run([sys.executable, "-I", os.path.join(ROOT, "scripts", "check_old_plan_refs.py"), root], capture_output=True, text=True)
        self.assertEqual(1, result.returncode, result.stdout)
        self.assertIn("a.md:1: ", result.stdout)


if __name__ == "__main__":
    unittest.main()
