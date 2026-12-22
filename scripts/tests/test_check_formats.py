import contextlib
import hashlib
import io
import json
import os
import sys
import tempfile
import unittest

sys.path.insert(0, os.path.join(os.path.dirname(__file__), ".."))
import check_formats as check  # noqa: E402

LOADER = "src/Loader.cs"
SCHEMA = "src/thing.schema.json"
LOADER_TEXT = "public const int Version = 2;\n"
SCHEMA_TEXT = '{ "type": "object" }\n'


def sha(text):
    return hashlib.sha256(text.encode()).hexdigest()


def entry(**changes):
    e = {
        "id": "thing", "current": 2, "previous": 1, "status": "frozen",
        "version_source": {"file": LOADER, "pattern": r"public const int Version = (\d+);"},
        "files": [{"path": SCHEMA, "sha256": sha(SCHEMA_TEXT)}],
    }
    e.update(changes)
    return e


def tree(entries, loader=LOADER_TEXT, schema=SCHEMA_TEXT):
    root = tempfile.mkdtemp()
    files = {LOADER: loader, SCHEMA: schema, "docs/formats.json": json.dumps({"formats": entries})}
    for rel, text in files.items():
        path = os.path.join(root, *rel.split("/"))
        os.makedirs(os.path.dirname(path), exist_ok=True)
        with open(path, "w", encoding="utf-8", newline="") as f:
            f.write(text)
    return root


class CheckFormats(unittest.TestCase):
    def problems(self, entries, **kw):
        return check.check(tree(entries, **kw))

    def test_a_consistent_registry_passes(self):
        self.assertEqual([], self.problems([entry()]))

    def test_an_open_format_may_be_edited(self):
        open_entry = entry(status="open", files=[{"path": SCHEMA, "sha256": None}])
        self.assertEqual([], self.problems([open_entry], schema='{ "type": "array" }\n'))

    def test_an_edited_frozen_schema_fails(self):
        found = self.problems([entry()], schema='{ "type": "array" }\n')
        self.assertEqual(1, len(found))
        self.assertIn("frozen, but src/thing.schema.json changed", found[0])

    def test_line_endings_do_not_count(self):
        self.assertEqual([], self.problems([entry()], schema=SCHEMA_TEXT.replace("\n", "\r\n")))

    def test_a_version_bumped_in_the_code_without_an_entry_fails(self):
        found = self.problems([entry()], loader="public const int Version = 3;\n")
        self.assertEqual(1, len(found))
        self.assertIn("declares version 3", found[0])
        self.assertIn("current 2", found[0])

    def test_an_entry_the_code_does_not_say_yet_fails(self):
        self.assertIn("declares version 2", self.problems([entry(current=3)])[0])

    def test_a_frozen_format_needs_its_hash(self):
        found = self.problems([entry(files=[{"path": SCHEMA, "sha256": None}])])
        self.assertIn("needs its sha256", found[0])

    def test_an_entry_that_is_not_well_formed_fails(self):
        for bad, text in [
            (entry(status="draft"), "`open` or `frozen`"),
            (entry(previous=3), "above `current`"),
            (entry(current="2"), "whole numbers"),
            (entry(files=[]), "`files`"),
            (entry(files=[{"path": "src/missing.json", "sha256": None}]), "does not exist"),
            (entry(version_source={"file": LOADER, "pattern": "no such text (\\d+)"}), "matches 0 times"),
            (entry(version_source={"file": "src/gone.cs", "pattern": "(\\d)"}), "does not exist"),
        ]:
            with self.subTest(text):
                self.assertTrue(any(text in p for p in self.problems([bad])), self.problems([bad]))

    def test_a_format_listed_twice_fails(self):
        self.assertTrue(any("listed twice" in p for p in self.problems([entry(), entry()])))

    def test_a_missing_registry_fails(self):
        self.assertIn("registry is missing", check.check(tempfile.mkdtemp())[0])

    def test_the_repository_agrees_with_its_registry(self):
        root = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
        self.assertEqual([], check.check(root))


class ReleaseCheck(unittest.TestCase):
    """`--release`: a stable release ships only frozen formats; `--release --warn` lists the open ones and passes (a beta, a snapshot, a dry run)."""

    def run_main(self, args, root, env=None):
        out = io.StringIO()
        with contextlib.redirect_stdout(out):
            code = check.main(["check_formats.py", *args, root], env or {})
        return code, out.getvalue()

    def open_entry(self):
        return entry(id="draft", title="A draft format", status="open", files=[{"path": SCHEMA, "sha256": None}])

    def test_a_release_with_every_format_frozen_passes(self):
        code, out = self.run_main(["--release"], tree([entry()]))
        self.assertEqual(0, code)
        self.assertIn("every format", out)

    def test_a_stable_release_with_an_open_format_fails_naming_it(self):
        code, out = self.run_main(["--release"], tree([entry(), self.open_entry()]))
        self.assertEqual(1, code)
        self.assertIn("draft (A draft format)", out)
        self.assertNotIn("thing", out)

    def test_a_beta_or_snapshot_lists_the_open_format_and_goes_on(self):
        code, out = self.run_main(["--release", "--warn"], tree([entry(), self.open_entry()]))
        self.assertEqual(0, code)
        self.assertIn("draft (A draft format)", out)
        self.assertIn("goes on", out)

    def test_under_github_actions_each_open_format_is_an_annotation_and_in_the_summary(self):
        root = tree([self.open_entry()])
        for args, level, heading, want in [(["--release"], "::error::", "Stopped", 1), (["--release", "--warn"], "::warning::", "Warning", 0)]:
            with self.subTest(level):
                summary = os.path.join(tempfile.mkdtemp(), "summary.md")
                code, out = self.run_main(args, root, {"GITHUB_ACTIONS": "true", "GITHUB_STEP_SUMMARY": summary})
                self.assertEqual(want, code)
                self.assertIn(f"{level}format draft (A draft format) is open", out)
                with open(summary, encoding="utf-8") as f:
                    text = f.read()
                self.assertIn(f"### {heading}: open formats", text)
                self.assertIn("- `draft`: A draft format", text)

    def test_a_release_without_a_registry_fails_even_with_warn(self):
        code, out = self.run_main(["--release", "--warn"], tempfile.mkdtemp())
        self.assertEqual(1, code)
        self.assertIn("registry is missing", out)

    def test_warn_alone_is_a_usage_error(self):
        code, out = self.run_main(["--warn"], tree([entry()]))
        self.assertEqual(2, code)
        self.assertIn("usage", out)


class ReleaseGuard(unittest.TestCase):
    """The release guard runs the release check once per release: strict for a stable release, a warning for a beta, a snapshot or a dry run."""

    def test_the_guard_stops_a_stable_release_and_warns_otherwise(self):
        root = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
        with open(os.path.join(root, ".github", "actions", "release-guard", "action.yml"), encoding="utf-8") as f:
            text = f.read()
        step = text[text.index("- name: Require every format to be frozen"):]
        step = step[:step.index("\n    - name:")]
        self.assertIn("if: ${{ contains(github.workflow_ref, format('/{0}@', inputs.workflow-file)) }}", step)
        self.assertIn("STABLE: ${{ inputs.dry-run != 'true' && inputs.snapshot != 'true' && inputs.beta != 'true' }}", step)
        self.assertIn('if [ "$STABLE" = "true" ]; then\n          "$py" -I scripts/check_formats.py --release\n', step)
        self.assertIn('"$py" -I scripts/check_formats.py --release --warn', step)


if __name__ == "__main__":
    unittest.main()
