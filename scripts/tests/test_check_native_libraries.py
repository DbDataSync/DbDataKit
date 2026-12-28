import os
import sys
import tempfile
import unittest

sys.path.insert(0, os.path.join(os.path.dirname(__file__), ".."))
import check_native_libraries as check  # noqa: E402


def tree(names):
    root = tempfile.mkdtemp(prefix="native-libraries-")
    for rel in names:
        path = os.path.join(root, rel)
        os.makedirs(os.path.dirname(path), exist_ok=True)
        with open(path, "wb") as f:
            f.write(b"\x7fELF\0")
    return root


class CheckNativeLibraries(unittest.TestCase):
    def test_the_repository_is_clean(self):
        root = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
        self.assertEqual([], check.check(root))

    def test_a_shared_object_a_dll_and_a_dylib_are_named(self):
        problems = check.check(tree([
            "DbDataBuild/native/linux-x64/libpolyglot_sql_ffi.so",
            "lib/libz.so.1.3",
            "win/polyglot_sql_ffi.DLL",
            "mac/libduckdb.dylib",
        ]))
        named = sorted(p.split(":")[0] for p in problems)
        self.assertEqual(["DbDataBuild/native/linux-x64/libpolyglot_sql_ffi.so", "lib/libz.so.1.3", "mac/libduckdb.dylib",
                          "win/polyglot_sql_ffi.DLL"], named)

    def test_other_names_and_an_allowed_library_pass(self):
        root = tree(["docs/so.md", "src/Native.so.cs", "dist/install.ps1", "tests/fixtures/fake.so"])
        self.assertEqual([], check.check(root, allowed={"tests/fixtures/fake.so": "a fixture"}))


if __name__ == "__main__":
    unittest.main()
