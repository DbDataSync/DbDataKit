import contextlib
import io
import os
import sys
import tempfile
import unittest

sys.path.insert(0, os.path.join(os.path.dirname(__file__), ".."))
import check_message_paths as check  # noqa: E402


def tree(files):
    root = tempfile.mkdtemp()
    for rel, text in files.items():
        path = os.path.join(root, rel)
        os.makedirs(os.path.dirname(path), exist_ok=True)
        with open(path, "w", encoding="utf-8") as f:
            f.write(text)
    return root


def method(body):
    return "class A\n{\n    void M()\n    {\n" + body + "\n    }\n}\n"


class CheckMessagePaths(unittest.TestCase):
    def problems(self, body, path="Shared/src/A/A.cs"):
        return check.check_text(path, method(body))

    def test_a_message_with_an_absolute_path_is_refused_naming_the_file_and_the_line(self):
        found = self.problems('throw new IOException("The settings file /etc/dbdatakit-sandbox/sandbox.yaml is not there.");')
        self.assertEqual(1, len(found), found)
        self.assertTrue(found[0].startswith("Shared/src/A/A.cs:5: "), found[0])
        self.assertIn("/etc/dbdatakit-sandbox/sandbox.yaml", found[0])

    def test_a_message_with_a_relative_path_passes(self):
        self.assertEqual([], self.problems(
            'throw new IOException("`sandbox.yaml` in the settings folder of the sandbox launcher (`dbdatakit-sandbox`) on `runner-01` is not there.");'))
        self.assertEqual([], self.problems('Console.WriteLine($"Wrote {output}/package.zip; see runs/2026/log.txt.");'))

    def test_a_path_that_names_its_machine_vm_and_container_passes(self):
        self.assertEqual([], self.problems('Say($"/etc/dbdatakit/host.yaml (Host {h}, VM {v}, container {c}) cannot be read.");'))
        self.assertEqual(1, len(self.problems('Say($"/etc/dbdatakit/host.yaml (Host {h}, container {c}) cannot be read.");')))
        self.assertEqual(1, len(self.problems('Say("The file /var/lib/host/VM/container/x is not there.");')))

    def test_a_path_stored_on_a_machine_vm_and_container_passes(self):
        self.assertEqual([], self.problems('Say("/etc/dbdatakit/host.yaml (stored on db-01/dbdatakit/dbdatakit-gateway) cannot be read.");'))
        self.assertEqual([], self.problems('Say($"/etc/dbdatakit/host.yaml (stored on {h}/{v}/{c}) cannot be read.");'))
        self.assertEqual(1, len(self.problems('Say("/etc/dbdatakit/host.yaml (stored on db-01/dbdatakit) cannot be read.");')))
        self.assertEqual(1, len(self.problems('Say("/etc/dbdatakit/x is stored on /var/lib/dbdatakit.");')))

    def test_a_file_name_does_not_name_the_host(self):
        self.assertEqual(1, len(self.problems('Say($"The file host.yaml is /etc/dbdatakit/x (VM {v}, container {c}).");')))
        self.assertEqual([], self.problems('Say($"The file host.yaml is /etc/dbdatakit/x (Host {h}, VM {v}, container {c}).");'))

    def test_every_kind_of_absolute_path_is_found(self):
        for text in ("in /var/lib/dbdatakit", "at '/opt/dbdatakit/x'", "under C:\\\\ProgramData\\\\DbDataKit", "in D:/data now",
                     "in %ProgramData%\\\\DbDataKit", "(`/tmp/dbdatakit-host/host.sock`)", "home /home/robot here"):
            with self.subTest(text):
                self.assertEqual(1, len(self.problems(f'Say("The file is {text}.");')))

    def test_a_path_inside_a_word_or_a_url_is_not_an_absolute_path(self):
        for text in ("see https://example.com/etc/x", "the folder runs/etc/ is relative", "a$root/etc/docker b"):
            with self.subTest(text):
                self.assertEqual([], self.problems(f'Say("{text}");'))

    def test_a_value_without_a_space_and_a_raw_string_are_not_messages(self):
        self.assertEqual([], self.problems('const string Folder = "/etc/dbdatakit";'))
        self.assertEqual([], self.problems('var path = $"/var/lib/dbdatakit/{name}";'))
        self.assertEqual([], self.problems('var script = """\n    mkdir -p /etc/docker && echo done\n    """;'))

    def test_comments_are_skipped(self):
        self.assertEqual([], self.problems('// the file is in /etc/dbdatakit by default\n/* or in C:\\ProgramData\\DbDataKit */\nRun();'))

    def test_a_hole_that_makes_a_path_absolute_is_found(self):
        for hole in ("Path.GetFullPath(output)", "AppContext.BaseDirectory", "Environment.CurrentDirectory", "Directory.GetCurrentDirectory()"):
            with self.subTest(hole):
                self.assertEqual(1, len(self.problems(f'Say($"Written to {{{hole}}}.");')))

    def test_a_hole_that_names_a_constant_holding_an_absolute_path_is_found(self):
        launcher = 'class Launcher\n{\n    public const string DefaultSocket = "/var/lib/dbdatakit-sandbox/sandbox.sock";\n}\n'
        caller = method('Say($"No launcher answers on {Launcher.DefaultSocket}.");\nSay($"No launcher answers on {Other.DefaultSocket}.");')
        root = tree({"Shared/src/A/Launcher.cs": launcher, "Shared/src/A/Caller.cs": caller})
        problems, _ = check.check(root, files=["Shared/src/A/Launcher.cs", "Shared/src/A/Caller.cs"])
        self.assertEqual(1, len(problems), problems)
        self.assertTrue(problems[0].startswith("Shared/src/A/Caller.cs:5: "), problems[0])
        self.assertIn("{Launcher.DefaultSocket}", problems[0])
        local = method('const string link = "/usr/local/bin/tool";\nSay($"Linked {link}.");')
        self.assertEqual(1, len(check.check_text("Shared/src/A/B.cs", local, *check.absolute_constants({"Shared/src/A/B.cs": local}))))

    def test_a_comment_that_says_why_an_absolute_path_is_named_marks_the_text(self):
        self.assertEqual([], self.problems('// a shell command the container runs, with the absolute path of its files inside it\nRun("sh", $"cat /run/x/{file} > out");'))
        marked = method('// the absolute path of the machine the person runs the command on\nconst string link = "/usr/local/bin/tool";\nSay($"Linked {link}.");')
        self.assertEqual([], check.check_text("Shared/src/A/B.cs", marked, *check.absolute_constants({"Shared/src/A/B.cs": marked})))

    def test_a_string_in_a_hole_is_read_and_escaped_quotes_do_not_end_a_string(self):
        self.assertEqual(1, len(self.problems('Say($"The {(a ? "file /etc/x is" : "y")} gone.");')))
        self.assertEqual(1, len(self.problems('Say("He said \\"hi\\" from /etc/hosts now.");')))
        self.assertEqual(1, len(self.problems('Say(@"The file ""x"" is in C:\\ProgramData\\DbDataKit now.");')))

    def test_tests_and_testing_libraries_are_not_product_code(self):
        for path in ("Shared/tests/DbDataKit.Host.Tests/A.cs", "DbDataSync/tests/X.Tests/A.cs", "Shared/src/DbDataKit.Testing.Suite/A.cs",
                     "scripts/x/A.cs", "Shared/src/A/obj/A.cs", "docs/a.md"):
            with self.subTest(path):
                self.assertFalse(check.is_product_source(path))
        self.assertTrue(check.is_product_source("DbDataHost/src/DbDataHost/HostProgram.cs"))

    def test_the_whole_check_fails_on_a_file_and_the_baseline_only_shrinks(self):
        bad = method('Say("The file /etc/dbdatakit/host.yaml is missing.");')
        root = tree({"Shared/src/A/A.cs": bad})
        problems, _ = check.check(root, files=["Shared/src/A/A.cs"])
        self.assertEqual(1, len(problems), problems)
        with contextlib.redirect_stdout(io.StringIO()):
            self.assertEqual(1, check.main(["x", root]))

        tree_with = tree({"Shared/src/A/A.cs": bad, check.BASELINE: "Shared/src/A/A.cs: 1\n"})
        self.assertEqual([], check.check(tree_with, files=["Shared/src/A/A.cs"])[0])
        fixed = tree({"Shared/src/A/A.cs": method('Say("`host.yaml` in the settings folder of the host service (`dbdatakit`) is missing.");'),
                      check.BASELINE: "Shared/src/A/A.cs: 1\n"})
        problems, _ = check.check(fixed, files=["Shared/src/A/A.cs"])
        self.assertEqual(1, len(problems), problems)
        self.assertIn("delete its line", problems[0])

    def test_the_repository_passes_with_an_empty_baseline(self):
        root = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
        self.assertEqual({}, check.load_baseline(root))
        problems, _ = check.check(root)
        self.assertEqual([], problems)


if __name__ == "__main__":
    unittest.main()
