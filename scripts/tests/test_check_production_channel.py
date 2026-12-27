import os
import sys
import tempfile
import unittest

sys.path.insert(0, os.path.join(os.path.dirname(__file__), ".."))
import check_production_channel as check  # noqa: E402


def tree(files):
    root = tempfile.mkdtemp()
    for rel, text in files.items():
        path = os.path.join(root, rel)
        os.makedirs(os.path.dirname(path), exist_ok=True)
        with open(path, "w", encoding="utf-8") as f:
            f.write(text)
    return root


class CheckProductionChannel(unittest.TestCase):
    def test_asking_the_list_passes(self):
        root = tree({
            "Shared/src/A/Rule.cs": "if (ReleaseChannelNames.IsProduction(channels, channel)) return;\nstring channel = DefinitionStore.Production;\n",
            "Shared/web/console/src/rule.ts": "if (isProduction(channels, channel)) warn()\nconst fallback = PRODUCTION\n",
        })
        self.assertEqual([], check.problems(root))

    def test_a_comparison_with_the_name_fails_naming_the_file_and_line(self):
        root = tree({
            "Shared/src/A/Rule.cs": "var x = 1;\nif (channel == DbDataKit.Dialect.ReleaseChannelNames.Production) return;\n",
            "DbDataRunner/src/R/Run.cs": "if (string.Equals(channel, \"prod\", StringComparison.Ordinal)) return;\n",
            "Shared/web/runner/src/rule.ts": "if (channel !== PRODUCTION) return\nif ('prod' === c) return\n",
        })
        found = check.problems(root)
        self.assertEqual(4, len(found), found)
        self.assertTrue(any(f.startswith("DbDataRunner/src/R/Run.cs:1:") for f in found), found)
        self.assertTrue(any(f.startswith("Shared/src/A/Rule.cs:2:") for f in found))

    def test_tests_and_other_folders_are_not_read(self):
        root = tree({
            "Shared/web/console/src/rule.test.ts": "expect(channel === 'prod')\n",
            "Shared/tests/A.Tests/RuleTests.cs": "Assert.True(channel == \"prod\");\n",
            "Shared/web/console/node_modules/x/src/a.ts": "if (c === 'prod') {}\n",
        })
        self.assertEqual([], check.problems(root))

    def test_an_allowed_default_passes_only_in_its_file(self):
        line = "        var channel = release == DbDataKit.State.DefinitionStore.Production ? Find(name) : null;\n"
        self.assertEqual([], check.problems(tree({"Shared/src/DbDataKit.Delivery/DeliveryTypes.cs": line})))
        self.assertEqual(1, len(check.problems(tree({"Shared/src/DbDataKit.Delivery/Other.cs": line}))))


class StorageKeys(unittest.TestCase):
    def test_a_listed_storage_key_passes_and_another_fails(self):
        root = tree({
            "Shared/src/DbDataKit.Apps.Instances/AppInstances.cs": 'public const string Kept = DefinitionStore.StorageKeyPrefix + "app-instances";\n',
            "Shared/src/Other/Thing.cs": 'const string Where = DefinitionStore.StorageKeyPrefix + "things";\n',
        })
        found = check.problems(root)
        self.assertEqual(1, len(found), found)
        self.assertTrue(found[0].startswith("Shared/src/Other/Thing.cs:1: makes a storage key"), found)


if __name__ == "__main__":
    unittest.main()
