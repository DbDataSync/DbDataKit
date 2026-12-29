"""Dependabot looks at every lockfile and every Directory.Packages.props with a version of its own (.github/dependabot.yml)."""
import fnmatch
import os
import re
import sys
import unittest

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
sys.path.insert(0, os.path.join(ROOT, "scripts"))
import repo_files  # noqa: E402

LOCKFILES = {"package-lock.json": "npm", "npm-shrinkwrap.json": "npm", "yarn.lock": "npm", "pnpm-lock.yaml": "npm"}


def entries(text):
    """{ecosystem: [directory patterns]} of the file, read from its `directory:` and `directories:` lines."""
    found, ecosystem, listing = {}, None, False
    for line in text.splitlines():
        start = re.match(r"\s*- package-ecosystem:\s*[\"']?([\w-]+)", line)
        if start:
            ecosystem, listing = start.group(1), False
            found[ecosystem] = []
        elif re.match(r"\s*directory:", line):
            found[ecosystem].append(line.split(":", 1)[1].strip().strip("\"'"))
        elif re.match(r"\s*directories:\s*$", line):
            listing = True
        elif listing and re.match(r"\s*-\s", line):
            found[ecosystem].append(line.strip()[1:].strip().strip("\"'"))
        elif not line.strip().startswith("#"):
            listing = False
    return found


def covered(path, patterns):
    folder = "/" + os.path.dirname(path)
    return any(fnmatch.fnmatchcase(folder, pattern) for pattern in patterns)


class Dependabot(unittest.TestCase):
    def setUp(self):
        with open(os.path.join(ROOT, ".github", "dependabot.yml"), encoding="utf-8") as f:
            self.text = f.read()
        self.entries = entries(self.text)
        self.files = [f.replace(os.sep, "/") for f in repo_files.list_files(ROOT)]

    def test_the_three_ecosystems_are_checked_weekly_in_one_group_of_minor_and_patch_updates(self):
        self.assertEqual(["nuget", "npm", "github-actions"], list(self.entries))
        self.assertEqual(3, self.text.count("interval: weekly"))
        self.assertEqual(3, self.text.count("update-types: [minor, patch]"))

    def test_a_major_version_in_several_directories_is_one_pull_request(self):
        """Without it each directory gets its own, and each of those runs CI."""
        for block in re.split(r"(?m)^  - package-ecosystem:", self.text)[1:]:
            ecosystem = block.split()[0]
            if "directories:" in block:
                with self.subTest(ecosystem):
                    self.assertRegex(block, r"group-by: dependency-name\n        update-types: \[major\]")

    def test_every_lockfile_is_under_a_directory_of_its_ecosystem(self):
        lockfiles = [f for f in self.files if os.path.basename(f) in LOCKFILES]
        self.assertTrue(lockfiles)
        for path in lockfiles:
            with self.subTest(path):
                self.assertTrue(covered(path, self.entries[LOCKFILES[os.path.basename(path)]]), f"{path}: add its folder to .github/dependabot.yml")

    def test_every_packages_props_with_a_version_is_covered(self):
        """A product's file that only imports the root one and names the repository's own packages by a property holds nothing to update."""
        for path in [f for f in self.files if os.path.basename(f) == "Directory.Packages.props"]:
            with open(os.path.join(ROOT, *path.split("/")), encoding="utf-8-sig") as f:
                own = re.search(r'<PackageVersion\s[^>]*Version="\d', f.read())
            if own:
                with self.subTest(path):
                    self.assertTrue(covered(path, self.entries["nuget"]), f"{path}: add its folder to .github/dependabot.yml")

    def test_every_listed_directory_exists(self):
        for ecosystem, patterns in self.entries.items():
            for pattern in patterns:
                folder = os.path.join(ROOT, *pattern.strip("/").split("/")[:-1 if "*" in pattern else None])
                with self.subTest(ecosystem=ecosystem, pattern=pattern):
                    self.assertTrue(os.path.isdir(folder))


if __name__ == "__main__":
    unittest.main()
