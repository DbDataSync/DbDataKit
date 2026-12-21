import json
import os
import subprocess
import sys
import tempfile
import unittest

sys.path.insert(0, os.path.join(os.path.dirname(__file__), ".."))
import check_compatibility as check  # noqa: E402


CONSOLE = "dbdatakit-console"
GATEWAY = "dbdatakit-gateway"
OLD_CONSOLE = CONSOLE.removesuffix("-console")   # the console's release name before the rename, spelled so this file is not a hit


def write(root, rel, text):
    path = os.path.join(root, *rel.split("/"))
    os.makedirs(os.path.dirname(path), exist_ok=True)
    with open(path, "w", encoding="utf-8") as f:
        f.write(text)


def suite_cs(*programs):
    """A table of the suite's services, as Shared/src/DbDataKit.Hosting.Startup/SuiteServices.cs declares it, with these programs as its members."""
    entries = "".join(f'    public static SuiteService S{i} {{ get; }} = new("{p}", "{p}", "Service{i}", "A service", "s{i}", {i});\n' for i, p in enumerate(programs))
    members = ", ".join(f"S{i}" for i in range(len(programs)))
    return f"public static class SuiteServices {{\n{entries}    public static IReadOnlyList<SuiteService> All {{ get; }} = [{members}];\n}}\n"


def generation_cs(n):
    return f"public static class SuiteCompatibility {{ public const int Generation = {n}; }}\n"


def formats_json(**formats):
    return json.dumps({"formats": [{"id": k, "current": v[0], "previous": v[1]} for k, v in formats.items()]})


def current(generation=3, **formats):
    root = tempfile.mkdtemp()
    write(root, check.GENERATION_FILE, generation_cs(generation))
    write(root, check.FORMATS_FILE, formats_json(**(formats or {"model": (2, 1)})))
    write(root, check.SUITE_FILE, suite_cs(CONSOLE, GATEWAY))
    return root


def previous(releases):
    """releases: product -> (tag, generation or None, formats or None)."""
    folder = tempfile.mkdtemp()
    for product, (tag, generation, formats) in releases.items():
        write(folder, f"{product}/tag", tag)
        if generation is not None:
            write(folder, f"{product}/SuiteCompatibility.cs", generation_cs(generation))
        if formats is not None:
            write(folder, f"{product}/formats.json", formats_json(**formats))
    return folder


class CompatibilityTests(unittest.TestCase):
    def test_a_previous_release_one_generation_behind_passes_and_every_pair_is_in_the_matrix(self):
        matrix, problems = check.build(current(3), previous({CONSOLE: (f"{CONSOLE}/v2026.12.1.100", 2, {"model": (2, 1)})}))
        self.assertEqual([], problems)
        row = matrix[0]
        self.assertEqual(6, len(row["pairs"]))
        self.assertEqual({"ok"}, {p["verdict"] for p in row["pairs"]})
        self.assertIn("console N with server N-1", [p["pair"] for p in row["pairs"]])
        self.assertIn("Flight SQL client N-1 with serving layer N", [p["pair"] for p in row["pairs"]])
        self.assertEqual([{"format": "model", "writes": 2, "reads": [1, 2], "verdict": "ok"}], row["formats"])
        self.assertEqual("no stable release yet: nothing to run against", matrix[1]["note"])

    def test_a_stub_two_generations_behind_fails_naming_the_pair(self):
        _, problems = check.build(current(3), previous({GATEWAY: (f"{GATEWAY}/v2026.12.1.100", 1, None)}))
        self.assertEqual(6, len(problems))
        self.assertIn(f"{GATEWAY}: serving protocols, Flight SQL client N-1 with serving layer N", "\n".join(problems))
        self.assertIn("generations 3 and 1, 2 apart", problems[0])

    def test_a_stub_two_generations_ahead_fails_too(self):
        _, problems = check.build(current(1), previous({CONSOLE: (f"{CONSOLE}/v2026.12.1.100", 3, None)}))
        self.assertTrue(problems)

    def test_a_release_that_predates_the_generation_is_in_range(self):
        matrix, problems = check.build(current(5), previous({CONSOLE: (f"{CONSOLE}/v2026.11.6.837", None, None)}))
        self.assertEqual([], problems)
        self.assertIn("predates the generation", matrix[0]["pairs"][0]["verdict"])

    def test_a_format_the_build_no_longer_reads_fails_naming_it(self):
        _, problems = check.build(current(2, model=(3, 2)), previous({CONSOLE: (f"{CONSOLE}/v2026.12.1.100", 2, {"model": (1, 1)})}))
        self.assertEqual(1, len(problems))
        self.assertIn(f"format model: the release {CONSOLE}/v2026.12.1.100 writes format 1 and this build reads 2 to 3", problems[0])

    def test_the_matrix_is_generated_from_the_registry(self):
        matrix, _ = check.build(current(2, a=(1, 1), b=(2, 1)), previous({CONSOLE: (f"{CONSOLE}/v2026.12.1.100", 2, {"a": (1, 1)})}))
        self.assertEqual(["a", "b"], [f["format"] for f in matrix[0]["formats"]])
        self.assertIn("no entry", matrix[0]["formats"][1]["verdict"])

    def test_the_latest_stable_tag_ignores_betas_and_snapshots_and_reads_the_source_at_it(self):
        root = tempfile.mkdtemp()
        env = {**os.environ, "GIT_AUTHOR_NAME": "t", "GIT_AUTHOR_EMAIL": "t@t", "GIT_COMMITTER_NAME": "t", "GIT_COMMITTER_EMAIL": "t@t"}

        def run(*args):
            subprocess.run(["git", "-C", root, "-c", "commit.gpgsign=false", *args], check=True, capture_output=True, env=env)

        run("init", "-q")
        write(root, check.GENERATION_FILE, generation_cs(2))
        run("add", "-A")
        run("commit", "-q", "-m", "one")
        for tag in (f"{CONSOLE}/v2026.11.6.837", f"{CONSOLE}/v2026.10.1.100", f"{CONSOLE}/v2026.12.9.100-beta", f"{CONSOLE}/v2026.12.9.100-snapshot.gabc"):
            run("tag", tag)
        write(root, check.GENERATION_FILE, generation_cs(9))
        run("commit", "-qam", "two")
        self.assertEqual(f"{CONSOLE}/v2026.11.6.837", check.latest_stable_tag(root, CONSOLE))
        tag, generation, formats = check.previous_from_git(root, CONSOLE)
        self.assertEqual((2, None), (generation, formats))
        self.assertIsNone(check.previous_from_git(root, "dbdatabuild"))

    def test_the_releases_under_a_products_name_before_its_rename_are_its_releases_too(self):
        root = tempfile.mkdtemp()
        env = {**os.environ, "GIT_AUTHOR_NAME": "t", "GIT_AUTHOR_EMAIL": "t@t", "GIT_COMMITTER_NAME": "t", "GIT_COMMITTER_EMAIL": "t@t"}

        def run(*args):
            subprocess.run(["git", "-C", root, "-c", "commit.gpgsign=false", *args], check=True, capture_output=True, env=env)

        run("init", "-q")
        write(root, check.GENERATION_FILE, generation_cs(2))
        run("add", "-A")
        run("commit", "-q", "-m", "one")
        run("tag", f"{OLD_CONSOLE}/v2026.11.6.837")
        self.assertEqual(f"{OLD_CONSOLE}/v2026.11.6.837", check.latest_stable_tag(root, CONSOLE))
        run("tag", f"{CONSOLE}/v2026.12.9.100")
        self.assertEqual(f"{CONSOLE}/v2026.12.9.100", check.latest_stable_tag(root, CONSOLE))

    def test_the_repository_passes(self):
        root = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
        _, problems = check.build(root)
        self.assertEqual([], problems)


if __name__ == "__main__":
    unittest.main()
