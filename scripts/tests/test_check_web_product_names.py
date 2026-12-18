import os
import sys
import tempfile
import unittest

sys.path.insert(0, os.path.join(os.path.dirname(__file__), ".."))
import check_web_product_names as check  # noqa: E402


def tree(files):
    root = tempfile.mkdtemp()
    for rel, text in files.items():
        path = os.path.join(root, rel)
        os.makedirs(os.path.dirname(path), exist_ok=True)
        with open(path, "w", encoding="utf-8") as f:
            f.write(text)
    return root


DEFINITION = {check.DEFINITION: "export const PRODUCT = { runner: 'dbdatakit-runner' } as const\n"}


class WebProductNames(unittest.TestCase):
    def test_the_definition_and_its_uses_pass(self):
        root = tree({**DEFINITION, "Shared/web/console/src/runs.ts": "if (s.product === PRODUCT.runner) run()\n"})
        self.assertEqual([], check.check(root))

    def test_a_quoted_name_in_a_screen_fails_naming_the_constant(self):
        root = tree({**DEFINITION, "Shared/web/console/src/runs.ts": "a\nif (s.product === 'dbdatakit-runner') run()\n"})
        problems = check.check(root)
        self.assertEqual(1, len(problems))
        self.assertIn("Shared/web/console/src/runs.ts:2", problems[0])
        self.assertIn("PRODUCT.runner", problems[0])

    def test_a_quoted_name_in_a_browser_test_fails(self):
        root = tree({**DEFINITION, "DbDataKit/tests/DbDataKit.Server.Web.Tests/tests/a.spec.ts": 'route({ product: "dbdatakit-proxy-x32" })\n'})
        problems = check.check(root)
        self.assertEqual(1, len(problems))
        self.assertIn("PRODUCT.proxyX32", problems[0])

    def test_a_name_inside_longer_text_and_a_name_in_built_output_are_not_hits(self):
        root = tree({**DEFINITION,
                     "Shared/web/console/src/a.ts": "const command = 'dbdatakit-runner server pair --code x'\n",
                     "Shared/web/console/node_modules/x/index.ts": "'dbdatakit-runner'\n"})
        self.assertEqual([], check.check(root))

    def test_the_repository_passes(self):
        root = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
        self.assertEqual([], check.check(root))


if __name__ == "__main__":
    unittest.main()
