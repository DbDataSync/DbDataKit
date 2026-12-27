import os
import subprocess
import sys
import tempfile
import unittest

sys.path.insert(0, os.path.join(os.path.dirname(__file__), ".."))
import check_web_image_inputs as check  # noqa: E402

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))

DOCKERFILE = """FROM node:24 AS web
WORKDIR /src
COPY Shared/web Shared/web
COPY Lib/limits.json Lib/limits.json
COPY Lib/schemas Lib/schemas
COPY Docs/docs Docs/docs
RUN build
FROM other AS build
COPY Other Other
"""
IGNORE = "**/node_modules/\nDocs/\n!Docs/docs/\n"


def tree(files):
    root = tempfile.mkdtemp()
    base = {
        "dist/images/Dockerfile.base": DOCKERFILE,
        "dist/images/Dockerfile.base.dockerignore": IGNORE,
        "Shared/web/app/package.json": '{"name": "app", "dbdatakit": {"docs": {"id": "d", "dir": "../../../Docs/docs"}}}',
        "Shared/web/app/src/limits.ts": "import limits from '../../../../Lib/limits.json'\nimport { x } from './local'\n",
        "Shared/web/app/src/schemas.ts": "const s = import.meta.glob(['../../../../Lib/schemas/*.json', '!../../../../Lib/schemas/no.json'], { eager: true })\n",
        "Shared/web/app/src/limits.test.ts": "import t from '../../../../Tests/only.json'\n",
        "Lib/limits.json": "{}",
        "Lib/schemas/a.json": "{}",
        "Docs/docs/index.md": "# Docs",
        "Other/x.txt": "",
    }
    base.update(files)
    for rel, text in base.items():
        if text is None:
            continue
        path = os.path.join(root, rel)
        os.makedirs(os.path.dirname(path), exist_ok=True)
        with open(path, "w", encoding="utf-8") as f:
            f.write(text)
    return root


class CheckWebImageInputs(unittest.TestCase):
    def test_every_read_reaches_the_stage(self):
        self.assertEqual([], check.check(tree({})))

    def test_a_static_import_the_stage_does_not_copy(self):
        problems = check.check(tree({"Shared/web/app/src/more.ts": "import m from '../../../../Other/x.txt?raw'\n"}))
        self.assertEqual(1, len(problems))
        self.assertIn("reads Other/x.txt, but", problems[0])
        problems = check.check(tree({"Shared/web/app/src/more.ts": "export { y } from '../../../../Extra/y.json'\n", "Extra/y.json": "{}"}))
        self.assertEqual(1, len(problems))
        self.assertIn("copies neither Extra/y.json nor a folder that holds it", problems[0])

    def test_a_glob_the_stage_does_not_copy(self):
        problems = check.check(tree({"Shared/web/app/src/more.ts": "const e = import.meta.glob<string>('../../../../Other/*.txt', { query: '?raw' })\n"}))
        self.assertEqual(1, len(problems))
        self.assertIn("Shared/web/app/src/more.ts: reads Other/*.txt", problems[0])

    def test_a_read_that_names_no_file(self):
        problems = check.check(tree({"Lib/schemas/a.json": None}))
        self.assertEqual(1, len(problems))
        self.assertIn("names no file", problems[0])

    def test_a_file_the_dockerignore_leaves_out(self):
        problems = check.check(tree({"dist/images/Dockerfile.base.dockerignore": IGNORE + "Lib/schemas/\n"}))
        self.assertEqual(1, len(problems))
        self.assertIn("leaves out Lib/schemas/a.json", problems[0])

    def test_a_docs_folder_the_dockerignore_leaves_out(self):
        problems = check.check(tree({"dist/images/Dockerfile.base.dockerignore": "Docs/\n"}))
        self.assertEqual(1, len(problems))
        self.assertIn("Shared/web/app/package.json: reads Docs/docs", problems[0])

    def test_a_copy_in_another_stage_does_not_count(self):
        problems = check.check(tree({"Shared/web/app/src/more.ts": "import x from '../../../../Other/x.txt'\n"}))
        self.assertEqual(1, len(problems))

    def test_test_files_are_not_read(self):
        self.assertEqual([], check.check(tree({"Shared/web/app/src/more.test.ts": "import x from '../../../../Missing/x.json'\n"})))

    def test_braces_in_a_glob(self):
        files = {"Shared/web/app/src/more.ts": "const e = import.meta.glob('../../../../Lib/{schemas,more}/*.json')\n"}
        problems = check.check(tree(files))
        self.assertEqual([], problems)

    def test_this_repository_passes(self):
        result = subprocess.run([sys.executable, "-I", os.path.join(ROOT, "scripts", "check_web_image_inputs.py"), ROOT], capture_output=True, text=True)
        self.assertEqual(0, result.returncode, result.stdout)


if __name__ == "__main__":
    unittest.main()
