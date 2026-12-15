"""Tests for a product's own Scoop manifest that registers its Windows service (`"scoopService": true` in its dist.json, dist/service-scripts.ps1):
the ODBC proxy's two programs, the 64-bit one as a `64bit` manifest and the 32-bit one as a `32bit` manifest, each registering its own service."""
import json
import re
import pathlib
import subprocess
import sys
import tempfile
import unittest

DIST = pathlib.Path(__file__).resolve().parent.parent
REPO_ROOT = DIST.parent
sys.path.insert(0, str(DIST))
sys.path.insert(0, str(DIST / "tests"))
from test_suite import PWSH, check_balanced  # noqa: E402

VERSION = "2026.2.2.0200"
REPO = "acme/dbdatakit"


class ServiceManifestTests(unittest.TestCase):
    def setUp(self):
        self.tmp = pathlib.Path(tempfile.mkdtemp())

    def bind(self, meta_path, base_url=None):
        meta = json.loads(pathlib.Path(meta_path).read_text(encoding="utf-8"))
        rid = next(iter(meta["platforms"]))
        name = f"{meta['product']}-v{VERSION}-{rid}.zip"
        (self.tmp / "SHA256SUMS").write_text(f"{'ab' * 32}  {name}\n", encoding="utf-8")
        out = self.tmp / meta["product"]
        args = [sys.executable, "-I", str(DIST / "dist.py"), "bind", "--meta", str(meta_path), "--version", VERSION, "--sums", str(self.tmp / "SHA256SUMS"),
                "--out", str(out), "--repo", REPO] + (["--base-url", base_url] if base_url else [])
        r = subprocess.run(args, capture_output=True, text=True)
        return r, (json.loads((out / f"{meta['product']}.json").read_text(encoding="utf-8")) if r.returncode == 0 else None)

    def test_each_program_is_a_manifest_of_its_own_architecture_with_its_service(self):
        # the 32-bit program runs on 64-bit Windows too: Scoop refuses a manifest with no entry for the machine's architecture
        for bits, rid, archs in (("64", "win-x64", ["64bit"]), ("32", "win-x86", ["64bit", "32bit"])):
            x = "x64" if bits == "64" else "x32"
            r, m = self.bind(REPO_ROOT / f"DbDataOdbcProxy/dist-{x}.json", base_url="http://127.0.0.1:8099")
            self.assertEqual(r.returncode, 0, r.stderr)
            self.assertEqual(list(m["architecture"]), archs)
            for arch in archs:
                self.assertEqual(m["architecture"][arch]["url"], f"http://127.0.0.1:8099/dbdatakit-proxy-{x}/v{VERSION}/dbdatakit-proxy-{x}-v{VERSION}-{rid}.zip")
                self.assertEqual(m["architecture"][arch]["hash"], "ab" * 32)
            self.assertEqual(m["bin"], f"dbdatakit-proxy-{x}.exe")
            post, undo = "\n".join(m["post_install"]), "\n".join(m["pre_uninstall"])
            # the service's name is the suite's table's, never spelled in the dist.json
            self.assertIn(f"$Service = 'DbDataOdbcProxy{bits}'", post)
            self.assertIn(f"$JoinProduct = 'proxy-{x}'", post)
            self.assertIn("$Register = 'service install'", post)
            self.assertIn("$Unregister = 'service uninstall'", undo)
            self.assertIn("[Environment]::SetEnvironmentVariable('DBDATAKIT_DATA'", post)
            # the data root is shared with the other products: an uninstall leaves it
            self.assertNotIn("SetEnvironmentVariable('DBDATAKIT_DATA', $null", undo)

    def test_each_program_has_an_install_ps1_for_its_own_zip(self):
        for x, rid in (("x64", "win-x64"), ("x32", "win-x86")):
            r, _ = self.bind(REPO_ROOT / f"DbDataOdbcProxy/dist-{x}.json")
            self.assertEqual(r.returncode, 0, r.stderr)
            ps1 = (self.tmp / f"dbdatakit-proxy-{x}" / "install.ps1").read_text(encoding="utf-8")
            self.assertIn(f"Rid = '{rid}'", ps1)
            self.assertIn(f"Exe = 'dbdatakit-proxy-{x}.exe'", ps1)
            self.assertIn(f"ServiceName = 'DbDataOdbcProxy{x[1:]}'", ps1)

    def test_the_install_is_global_elevated_and_runs_a_copy_with_a_firewall_rule_for_trusted_networks_only(self):
        _, m = self.bind(REPO_ROOT / "DbDataOdbcProxy/dist-x64.json")
        post, undo = "\n".join(m["post_install"]), "\n".join(m["pre_uninstall"])
        self.assertLess(post.index("if (-not $global)"), post.index("Copy-Item"))
        self.assertIn("WindowsBuiltInRole]::Administrator", post)
        self.assertIn('"DbDataKit\\programs\\$Product"', post)
        self.assertNotIn("DbDataKit\\bin'", post)          # the suite's copies are under bin, and its install removes what else is there
        self.assertIn("-Profile Domain, Private", post)
        self.assertIn("-Program $programExe", post)
        self.assertIn("@('health', 'check')", post)
        # the rule and the service go only on a real uninstall; an update stops the service
        removing = undo[undo.index("if ($removing)"):undo.index("} elseif (UnderFolder")]
        self.assertIn("Remove-NetFirewallRule", removing)
        self.assertIn("(Words $Unregister)", removing)
        self.assertNotIn("Remove-NetFirewallRule", undo[undo.index("} elseif (UnderFolder"):])

    def test_the_install_test_counts_a_scoop_error_as_a_failure(self):
        # Scoop exits 0 after refusing a manifest whose architectures leave this machine out
        text = (DIST / "tests" / "odbc-proxy-scoop-e2e.ps1").read_text(encoding="utf-8")
        for verb, var in (("install", "install"), ("update", "update"), ("uninstall", "remove")):
            self.assertIn(f"Assert (ScoopDone ${var}) \"scoop {verb} -g", text)
        self.assertIn("$result.Text -notmatch '(?m)^ERROR '", text)

    def test_no_variable_is_spelled_two_ways(self):
        # PowerShell names ignore case: `$service = Get-Service ...` replaces the bound $Service, and the service name becomes an object
        for path in (DIST / "service-scripts.ps1", DIST / "tests" / "odbc-proxy-scoop-e2e.ps1"):
            text = "\n".join(line for line in path.read_text(encoding="utf-8").splitlines() if not line.lstrip().startswith("#"))
            spellings = {}
            for name in re.findall(r"\$([A-Za-z_]\w*)", text):
                spellings.setdefault(name.lower(), set()).add(name)
            clashes = {k: sorted(v) for k, v in spellings.items() if len(v) > 1}
            self.assertEqual(clashes, {}, path.name)

    def test_the_scripts_are_balanced_powershell(self):
        for x in ("x64", "x32"):
            _, m = self.bind(REPO_ROOT / f"DbDataOdbcProxy/dist-{x}.json")
            for name in ("post_install", "pre_uninstall"):
                check_balanced("\n".join(m[name]))
                if PWSH:
                    f = self.tmp / f"{x}-{name}.ps1"
                    f.write_text("\n".join(m[name]) + "\n", encoding="utf-8")
                    r = subprocess.run([PWSH, "-NoProfile", "-Command", f"$e=$null;[void][System.Management.Automation.Language.Parser]::ParseFile('{f}',[ref]$null,[ref]$e);if($e){{$e|Out-String;exit 1}}"], capture_output=True, text=True)
                    self.assertEqual(r.returncode, 0, r.stdout + r.stderr)

    def test_a_service_manifest_needs_the_machine_scope_a_join_product_and_both_commands(self):
        meta = json.loads((REPO_ROOT / "DbDataOdbcProxy/dist-x64.json").read_text(encoding="utf-8"))
        for change, words in (({"windowsScope": "user"}, "windowsScope 'machine'"), ({"joinProduct": ""}, "joinProduct"),
                              ({"service": {"register": "service install"}}, "service.register and service.unregister")):
            path = self.tmp / "dist.json"
            path.write_text(json.dumps({**meta, **change}), encoding="utf-8")
            r, _ = self.bind(path)
            self.assertNotEqual(r.returncode, 0)
            self.assertIn(words, r.stderr)


if __name__ == "__main__":
    unittest.main()
