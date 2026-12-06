import os
import sys
import tempfile
import unittest

sys.path.insert(0, os.path.join(os.path.dirname(__file__), ".."))
import check_program_names as check  # noqa: E402

# the old names, spelled so that this file is not a hit if its exemption is removed
GATEWAY = "dbdata" + "gateway"
CONSOLE = "dbdatakit-console".removesuffix("-console")
RUNNER = "dbdata" + "runner"


def tree(files):
    root = tempfile.mkdtemp(prefix="program-names-")
    for rel, text in files.items():
        path = os.path.join(root, rel)
        os.makedirs(os.path.dirname(path), exist_ok=True)
        with open(path, "wb") as f:
            f.write(text if isinstance(text, bytes) else text.encode("utf-8"))
    return root


class CheckProgramNames(unittest.TestCase):
    def run_check(self, files):
        return check.check(tree(files))

    def test_the_repository_is_clean(self):
        root = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
        problems, _ = check.check(root)
        self.assertEqual([], problems)

    def test_the_new_names_and_the_product_names_pass(self):
        problems, warnings = self.run_check({
            "docs/a.md": "Run `dbdatakit-gateway server run`, then `dotnet dbdatakit-console.dll instance list`.\n",
            "dist/suite.json": f'{{ "product": "{GATEWAY}", "folder": "gateway" }}\n',
            "docs/b.md": f"The release `{GATEWAY}/v2026.12.1` writes `startup-failure-{GATEWAY}.txt`; `systemctl status {RUNNER}`.\n",
            "scripts/c.sh": f"eval \"$(testenv/testenv.sh env {CONSOLE})\"\nscoop install {CONSOLE}-full\n",
        })
        self.assertEqual(([], []), (problems, warnings))

    def test_an_old_program_typed_with_a_command_is_found_with_file_and_line(self):
        problems, _ = self.run_check({"docs/a.md": f"intro\n`{GATEWAY} server pair --max-role admin`\n", "s.sh": f"{CONSOLE} server run --listen https://x\n"})
        self.assertEqual(2, len(problems), problems)
        self.assertTrue(problems[0].startswith("docs/a.md:2: the program `" + GATEWAY + "` is now `dbdatakit-gateway`"), problems[0])
        self.assertTrue(problems[1].startswith("s.sh:1: the program `" + CONSOLE + "` is now `dbdatakit-console`"), problems[1])

    def test_an_old_program_file_and_the_build_and_package_names_are_found(self):
        problems, _ = self.run_check({
            "a.yml": f"run: dotnet /app/{CONSOLE}.dll health check\n",
            "b.ps1": f"& (Join-Path $dir '{RUNNER}.exe') --version\n",
            "X/dist.json": f'{{ "exe": "{GATEWAY}.exe" }}\n',
            "X/x.csproj": f"<AssemblyName>{RUNNER}</AssemblyName>\n",
            "X/Cli.cs": f'public const string Program = "{GATEWAY}";\n',
        })
        self.assertEqual(["X/Cli.cs", "X/dist.json", "X/x.csproj", "a.yml", "b.ps1"], sorted(p.split(":")[0] for p in problems))

    def test_a_marked_line_and_the_history_are_not_hits(self):
        problems, _ = self.run_check({
            "a.md": f"<!-- retired-name-ok -->\n`{GATEWAY} server run` was the old command.\n",
            "planning/X.md": f"`{GATEWAY} server run`\n",
            "docs/release-notes-pending.md": f"`{RUNNER} server run` is now `dbdatakit-runner server run`\n",
        })
        self.assertEqual([], problems)

    def test_the_baseline_tolerates_its_count_and_only_shrinks(self):
        files = {"docs/x.md": f"`{CONSOLE} health check`\n", check.BASELINE: "docs/x.md: 1\n"}
        problems, warnings = self.run_check(files)
        self.assertEqual([], problems)
        self.assertEqual(["docs/x.md: 1 (baseline)"], warnings)
        problems, _ = self.run_check({**files, check.BASELINE: "docs/x.md: 2\n"})
        self.assertIn("lower it", problems[0])
        problems, _ = self.run_check({"docs/x.md": "`dbdatakit-console health check`\n", check.BASELINE: "docs/x.md: 1\n"})
        self.assertIn("delete the line", problems[0])


if __name__ == "__main__":
    unittest.main()
