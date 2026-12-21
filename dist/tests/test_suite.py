"""Tests for how dist.py treats the suite's services: the four services run in containers under the host service, so their dist.json names
no Windows service, no Windows platform, no MSI and no announcement, and one that does is refused; the ODBC proxy's programs take their service
names from the suite's table (SuiteServices.cs, read by dist/suite_services.py). Also the PowerShell checks the other dist tests share.
"""
import json
import pathlib
import shutil
import subprocess
import sys
import tempfile
import unittest

DIST = pathlib.Path(__file__).resolve().parent.parent
REPO_ROOT = DIST.parent
sys.path.insert(0, str(DIST))
import suite_services  # noqa: E402
PWSH = shutil.which("pwsh")     # the parse check runs only where PowerShell is installed (CI has it)


def check_balanced(text):
    """A cheap syntax check for machines without PowerShell: braces, brackets and parentheses pair up outside strings, and every quote closes."""
    stack, pairs, i = [], {")": "(", "]": "[", "}": "{"}, 0
    while i < len(text):
        c = text[i]
        if text.startswith("<#", i):                                # a block comment
            i = text.index("#>", i) + 2
            continue
        if c == "#":                                                # a line comment (a # inside a string is skipped with the string)
            i = text.find("\n", i)
            if i < 0:
                break
            continue
        if c in "'\"":
            j = i + 1
            while j < len(text):
                if text[j] == c and text[j + 1:j + 2] == c:      # a doubled quote inside a quoted string
                    j += 2
                    continue
                if text[j] == c:
                    break
                if c == '"' and text[j] == "`":
                    j += 1
                j += 1
            else:
                raise AssertionError(f"a {c} quote opens and never closes near: {text[i:i + 60]!r}")
            i = j
        elif c in "([{":
            stack.append(c)
        elif c in ")]}":
            if not stack or stack.pop() != pairs[c]:
                raise AssertionError(f"unbalanced {c} near: {text[max(0, i - 60):i + 1]!r}")
        i += 1
    if stack:
        raise AssertionError(f"unclosed {stack}")


SERVICES = ["DbDataKit", "DbDataGateway", "DbDataRunner", "DbDataWorkspace"]


def bind(meta_path, out):
    return subprocess.run([sys.executable, "-I", str(DIST / "dist.py"), "bind", "--meta", str(meta_path), "--out", str(out)], capture_output=True, text=True)


class SuiteServiceDistTests(unittest.TestCase):
    def setUp(self):
        self.tmp = pathlib.Path(tempfile.mkdtemp(prefix="suite-services-"))
        self.addCleanup(lambda: shutil.rmtree(self.tmp, ignore_errors=True))

    def test_the_four_services_bind_install_sh_only(self):
        for folder in SERVICES:
            meta = json.loads((REPO_ROOT / folder / "dist.json").read_text())
            for key in ("service", "announces", "msi", "windowsScope"):
                self.assertNotIn(key, meta, folder)
            self.assertEqual(list(meta["platforms"]), ["linux-x64"], folder)
            r = bind(REPO_ROOT / folder / "dist.json", self.tmp / folder)
            self.assertEqual(r.returncode, 0, r.stderr)
            self.assertEqual(sorted(f.name for f in (self.tmp / folder).iterdir()), ["install.sh"], folder)

    def test_a_service_of_the_suite_with_a_windows_service_or_platform_is_refused_naming_the_host_service(self):
        base = json.loads((REPO_ROOT / "DbDataRunner" / "dist.json").read_text())
        for change, word in (({"service": {"register": "service install", "unregister": "service uninstall"}}, "'service'"),
                             ({"announces": True}, "'announces'"),
                             ({"msi": {"upgradeCode": "0F7142E4-5444-4E14-95AB-7AF46EE02CB4"}}, "'msi'"),
                             ({"platforms": {**base["platforms"], "win-x64": {"exe": "dbdatakit-runner.exe"}}}, "no Windows platform (win-x64)")):
            path = self.tmp / "dist.json"
            path.write_text(json.dumps({**base, **change}))
            r = bind(path, self.tmp / "out")
            self.assertNotEqual(r.returncode, 0)
            self.assertIn(word, r.stderr)
            self.assertIn("host service", r.stderr)

    def test_a_product_with_a_service_binds_no_install_ps1(self):
        r = bind(REPO_ROOT / "DbDataOdbcProxy" / "dist-x64.json", self.tmp / "proxy")
        self.assertEqual(r.returncode, 0, r.stderr)
        self.assertFalse((self.tmp / "proxy" / "install.ps1").exists())

    def test_the_four_services_are_the_members_of_the_table_in_start_order(self):
        self.assertEqual([s["program"] for s in suite_services.members()], ["dbdatakit-console", "dbdatakit-gateway", "dbdatakit-runner", "dbdatakit-workspace"])

    def test_the_odbc_proxy_programs_are_in_the_table_and_not_members(self):
        proxies = [s for s in suite_services.load() if not s["member"]]
        self.assertEqual([s["program"] for s in proxies], ["dbdatakit-proxy-x64", "dbdatakit-proxy-x32"])
        self.assertEqual([s["windowsName"] for s in proxies], ["DbDataOdbcProxy64", "DbDataOdbcProxy32"])
        self.assertEqual([s["dataFolder"] for s in proxies], ["proxy-x64", "proxy-x32"])

    def test_the_proxys_service_descriptions_in_docs_odbc_proxy_md_are_the_tables(self):
        text = (REPO_ROOT / "docs" / "odbc-proxy.md").read_text(encoding="utf-8")
        for s in suite_services.load():
            if not s["member"]:
                self.assertIn(f"`{s['windowsName']}`: \"{s['description']}\"", text)


if __name__ == "__main__":
    unittest.main()
