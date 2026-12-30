import contextlib
import io
import os
import sys
import tempfile
import unittest

sys.path.insert(0, os.path.join(os.path.dirname(__file__), ".."))
import check_message_matching as check  # noqa: E402


def method(body):
    return "class A\n{\n    void M()\n    {\n" + body + "\n    }\n}\n"


class CheckMessageMatching(unittest.TestCase):
    def problems(self, body, path="Shared/src/A/A.cs"):
        return check.check_text(path, method(body))

    def test_a_search_of_a_message_is_refused_naming_the_file_and_the_line(self):
        found = self.problems('catch (Exception ex) when (ex.Message.Contains("UNIQUE")) { }')
        self.assertEqual(1, len(found), found)
        self.assertTrue(found[0].startswith("Shared/src/A/A.cs:5: "), found[0])

    def test_every_way_of_deciding_by_the_words_is_found(self):
        for body in ('if (e.Message.StartsWith("x", StringComparison.Ordinal)) return;',
                     'if (ex.Message.ToLowerInvariant().Contains("x")) return;',
                     'if (e.Message.IndexOf(" said:", StringComparison.Ordinal) > 0) return;',
                     'if (ex.Message == "no such table") return;',
                     'if (ex.Message is "a" or "b") return;',
                     'if ("a" == ex.Message) return;',
                     'var k = ex.Message switch { _ => 1 };',
                     'var m = Regex.Match(ex.Message, "x");',
                     'var m = Port().Match(e.Message);',
                     'catch (Exception e) when (Denied(e.Message)) { }',
                     'if (IsRefusal(e.Message)) return;',
                     'if (e is Exception { Message: "x" }) return;',
                     'var text = ex.Message;\n        if (text.Contains("401")) return;'):
            with self.subTest(body):
                self.assertEqual(1, len(self.problems(body)))

    def test_showing_splitting_and_passing_on_a_message_passes(self):
        for body in ('Say($"failed: {ex.Message}");',
                     'var first = ex.Message.Split(\'\\n\')[0];',
                     'if (last != ex.Message) log.LogError(ex, "{Message}", ex.Message);',
                     'if (o.Message == v.Message) return;',
                     'if (Message.Contains("x")) return;',
                     'if (!string.IsNullOrEmpty(result.Message)) return;',
                     'if (!Send(reading.Message)) return;',
                     '// catch (Exception ex) when (ex.Message.Contains("x"))',
                     'Say("ex.Message.Contains(1)");'):
            with self.subTest(body):
                self.assertEqual([], self.problems(body))

    def test_a_marked_reading_of_a_librarys_words_passes(self):
        self.assertEqual([], self.problems('// message text: the library gives no number\n        if (ex.Message.Contains("x")) return;'))

    def test_typescript_product_code_is_read_and_its_tests_are_not(self):
        root = tempfile.mkdtemp()
        for rel in ("Shared/web/a/src/a.ts", "Shared/web/a/src/a.test.ts", "Shared/tests/B/B.cs"):
            path = os.path.join(root, rel)
            os.makedirs(os.path.dirname(path), exist_ok=True)
            with open(path, "w", encoding="utf-8") as f:
                f.write('if (e.message.includes("x")) {}\n' if rel.endswith(".ts") else 'if (e.Message.Contains("x")) {}\n')
        found = check.check(root, ["Shared/web/a/src/a.ts", "Shared/web/a/src/a.test.ts", "Shared/tests/B/B.cs"])
        self.assertEqual(1, len(found), found)
        self.assertIn("a.ts:1", found[0])

    def test_the_repository_passes(self):
        root = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
        with contextlib.redirect_stdout(io.StringIO()) as out:
            self.assertEqual(0, check.main(["", root]), out.getvalue())


if __name__ == "__main__":
    unittest.main()
