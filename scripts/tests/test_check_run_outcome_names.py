import os
import sys
import tempfile
import unittest

sys.path.insert(0, os.path.join(os.path.dirname(__file__), ".."))
import check_run_outcome_names as check  # noqa: E402


def tree(files):
    root = tempfile.mkdtemp()
    files = {check.CSHARP: 'public const string CompletedWithFailures = "completed_with_failures";\n',
             check.WEB: "export const COMPLETED_WITH_FAILURES = 'completed_with_failures'\n", **files}
    for rel, text in files.items():
        path = os.path.join(root, *rel.split("/"))
        os.makedirs(os.path.dirname(path), exist_ok=True)
        with open(path, "w", encoding="utf-8") as f:
            f.write(text)
    return root


class CheckRunOutcomeNames(unittest.TestCase):
    def problems(self, files):
        return check.check(tree(files))

    def test_the_definitions_and_their_uses_pass(self):
        self.assertEqual([], self.problems({
            "Shared/src/DbDataKit.Runner/A.cs": "var w = RunOutcomeNames.CompletedWithFailures;\n",
            "Shared/web/console/src/runs.ts": "if (o === COMPLETED_WITH_FAILURES) show()\n",
        }))

    def test_the_word_in_product_csharp_fails_naming_the_constant(self):
        problems = self.problems({"Shared/src/DbDataKit.Runner/A.cs": 'a();\nvar w = "completed_with_failures";\n'})
        self.assertEqual(1, len(problems))
        self.assertIn("Shared/src/DbDataKit.Runner/A.cs:2", problems[0])
        self.assertIn("RunOutcomeNames.CompletedWithFailures", problems[0])

    def test_the_word_without_underscores_fails_too(self):
        problems = self.problems({"DbDataRunner/src/DbDataRunner.Server/B.cs": 'if (o == "completedwithfailures") x();\n'})
        self.assertEqual(1, len(problems))

    def test_a_comment_a_longer_string_and_a_test_pass(self):
        self.assertEqual([], self.problems({
            "Shared/src/DbDataKit.Runner/A.cs": '// ends "completed_with_failures"\nvar m = "the run ended completed_with_failures";\n',
            "Shared/tests/DbDataKit.Runner.Tests/T.cs": 'Assert.Equal("completed_with_failures", w);\n',
            "Shared/web/runner/src/model.test.ts": "expect(outcomeText('completed_with_failures')).toBe('Completed with failures')\n",
        }))

    def test_the_word_quoted_in_a_screen_fails_naming_the_constant(self):
        problems = self.problems({"Shared/web/runner/src/model.ts": "a\nconst bad = (o: string) => o === 'completedwithfailures'\n"})
        self.assertEqual(1, len(problems))
        self.assertIn("Shared/web/runner/src/model.ts:2", problems[0])
        self.assertIn("COMPLETED_WITH_FAILURES", problems[0])


if __name__ == "__main__":
    unittest.main()
