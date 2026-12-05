import os
import sys
import tempfile
import unittest

sys.path.insert(0, os.path.join(os.path.dirname(__file__), ".."))
import check_kit_name as check  # noqa: E402

OLD = "DbDataKit.Runner" + ".Kit"  # spelled in two parts so this file is not a hit if the exemption is removed
WORDS = "the" + " kit"


def tree(files):
    root = tempfile.mkdtemp(prefix="kit-name-")
    for rel, text in files.items():
        path = os.path.join(root, rel)
        os.makedirs(os.path.dirname(path), exist_ok=True)
        with open(path, "wb") as f:
            f.write(text if isinstance(text, bytes) else text.encode("utf-8"))
    return root


class CheckKitName(unittest.TestCase):
    def run_check(self, files):
        return check.check(tree(files))

    def test_the_repository_is_clean(self):
        root = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
        problems, _ = check.check(root)
        self.assertEqual([], problems)

    def test_the_new_names_and_the_kits_that_say_which_kit_pass(self):
        problems, warnings = self.run_check({
            "a.cs": "using DbDataKit.Jobs.Http;\n// the agent kit writes skills; DbDataKit.Jobs is the job library\nclass AgentKitTests { var agentKit = 1; }\n",
            "b.md": "Slack's Block Kit, a kitchen, the kits, a toolkit, WebKit, Docker's BuildKit, `project agent-kit`, Builds_agent_kit\n",
            "c.yml": "program: dbdatakit\nenv: DBDATAKIT_TEST_PASSWORD\npassword: DbKit_Test_Pw1\nrun: python3 -I scripts/check_kit_name.py\n",
            "d.md": "the list scripts/kit_name_baseline.txt and the test test_check_kit_name.py\n",
        })
        self.assertEqual(([], []), (problems, warnings))

    def test_kit_alone_as_a_name_fails_in_every_form(self):
        for text in ("Kit's tests", "the Kit job", "jobs `kit / test (windows-latest)`", "suite: kit", '"kit": Suite(', "name: kit-servers",
                     "%ProgramData%\\Kit\\console", "KIT_DIR", "class KitEngines", "var kitDir", "if (name is \"kit\")", "dbdata" + ":kit:console:signing-key",
                     "acme/kit", "Group=kit", "RunnerKit"):
            with self.subTest(text):
                problems, _ = self.run_check({"src/a.txt": f"ok\n{text} here\n"})
                self.assertEqual(1, len(problems), problems)
                self.assertTrue(problems[0].startswith("src/a.txt:2: "), problems[0])
                self.assertIn("the control service", problems[0])

    def test_a_planted_the_kit_fails_with_file_and_line_in_any_case(self):
        for text in (WORDS, WORDS.upper(), "The" + " Kit's run simulator"):
            with self.subTest(text):
                problems, _ = self.run_check({"docs/a.md": f"ok\n{text} does it\n"})
                self.assertEqual(1, len(problems), problems)
                self.assertTrue(problems[0].startswith("docs/a.md:2: "), problems[0])
                self.assertIn("DbDataKit.Jobs", problems[0])

    def test_each_bare_kit_on_a_line_counts(self):
        problems, _ = self.run_check({"a.yml": "needs: [kit, x]  # kit\n", check.BASELINE: "a.yml: 2\n"})
        self.assertEqual([], problems)

    def test_the_old_library_name_fails_in_code_and_project_files(self):
        problems, _ = self.run_check({
            "src/a.cs": f"using {OLD}.Http;\n",
            "src/a.csproj": '<DbDataKitReference Include="Runner' + '.Kit.Testing" />\n',
        })
        self.assertEqual(["src/a.cs:1", "src/a.csproj:1"], sorted(":".join(p.split(":", 2)[:2]) for p in problems))

    def test_binary_files_and_the_history_files_are_exempt(self):
        problems, _ = self.run_check({
            "bin.dat": b"\0" + OLD.encode(), "docs/ci-lessons.md": OLD, "docs/releases.md": WORDS,
            "docs/release-notes-pending.md": OLD, "docs/release-notes/v1.md": WORDS, "scripts/branches-to-delete.txt": "suite/typed-kit\n",
        })
        self.assertEqual([], problems)

    def test_a_baseline_entry_tolerates_exactly_its_count_and_only_shrinks(self):
        problems, warnings = self.run_check({"docs/p.md": f"{WORDS} and {OLD}\n", check.BASELINE: "docs/p.md: 2\n"})
        self.assertEqual(([], ["docs/p.md: 2 (baseline)"]), (problems, warnings))
        problems, _ = self.run_check({"docs/p.md": f"{WORDS}\n", check.BASELINE: "docs/p.md: 2\n"})
        self.assertIn("lower it", problems[0])
        problems, _ = self.run_check({"docs/p.md": f"{WORDS} {WORDS} {WORDS}\n", check.BASELINE: "docs/p.md: 2\n"})
        self.assertIn("3 occurrences, the baseline allows 2", problems[0])
        problems, _ = self.run_check({"docs/p.md": "clean\n", check.BASELINE: "docs/p.md: 1\n"})
        self.assertIn("delete the line", problems[0])


if __name__ == "__main__":
    unittest.main()
