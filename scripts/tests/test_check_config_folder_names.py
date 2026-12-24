import os
import sys
import tempfile
import unittest

sys.path.insert(0, os.path.join(os.path.dirname(__file__), ".."))
import check_config_folder_names as check  # noqa: E402


def tree(files):
    root = tempfile.mkdtemp(prefix="config-folder-names-")
    for rel, text in files.items():
        path = os.path.join(root, rel)
        os.makedirs(os.path.dirname(path), exist_ok=True)
        with open(path, "w", encoding="utf-8") as f:
            f.write(text)
    return root


class CheckConfigFolderNames(unittest.TestCase):
    def test_the_repository_is_clean(self):
        root = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
        self.assertEqual([], check.check(root))

    def test_each_old_name_fails_naming_the_file_the_line_and_the_new_name(self):
        problems = check.check(tree({
            "a.md": "keep it in the group setting `config-copy:" + "part`\n",
            "b.cs": "var (_, files) = distribution." + "PartOf(id);\n",
            "c.tsx": "<button>Take its " + "part</button>\n",
            "d.yaml": "# setup." + "members lists them\n",
            "e.cs": "ConsoleSetup" + "Members.Read(path);\n",
        }))
        self.assertEqual(5, len(problems))
        self.assertTrue(problems[0].startswith("a.md:1: "))
        self.assertIn("config-copy:folder", problems[0])
        self.assertIn("ConfigFolderOf", problems[1])
        self.assertIn("Take over its configuration", problems[2])
        self.assertIn("setup.servers", problems[3])
        self.assertIn("ConsoleSetupServers", problems[4])

    def test_the_new_names_other_uses_of_part_and_the_release_notes_pass(self):
        problems = check.check(tree({
            "a.cs": "var x = entry.PartOf(member); // a checkpoint's part\nConsoleSetupServers.Read(p); // config-copy:folder, setup.servers\n",
            "docs/release-notes-pending.md": "`setup." + "members` is refused; Take its " + "part is now Take over its configuration\n",
        }))
        self.assertEqual([], problems)


if __name__ == "__main__":
    unittest.main()
