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

    def test_each_program_installs_with_scoop_alone(self):
        # install.ps1 registers no service, so a program that runs as one has none: its Scoop manifest registers it
        for x in ("x64", "x32"):
            r, _ = self.bind(REPO_ROOT / f"DbDataOdbcProxy/dist-{x}.json")
            self.assertEqual(r.returncode, 0, r.stderr)
            self.assertEqual(sorted(f.name for f in (self.tmp / f"dbdatakit-proxy-{x}").iterdir()), [f"dbdatakit-proxy-{x}.json"])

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


class HostManifestTests(unittest.TestCase):
    """The host service's Scoop package (DbDataHost/dist.json): the Windows program with the release beside it, and no service registered by Scoop."""

    def setUp(self):
        self.tmp = pathlib.Path(tempfile.mkdtemp())
        self.names = {"win": f"dbdatakit-v{VERSION}-win-x64.zip", "linux": f"dbdatakit-v{VERSION}-linux-x64.zip"}
        for name in (*self.names.values(), "images.json", "release.sigstore.json"):
            (self.tmp / name).write_text(name, encoding="utf-8")
        self.listed = ("images.json", *self.names.values())
        self.write_sums()

    def write_sums(self):
        import hashlib
        (self.tmp / "SHA256SUMS").write_text("".join(f"{hashlib.sha256((self.tmp / n).read_bytes()).hexdigest()}  {n}\n" for n in self.listed), encoding="utf-8")

    def bind(self, meta=None, extra=()):
        meta_path = REPO_ROOT / "DbDataHost/dist.json"
        if meta is not None:
            meta_path = self.tmp / "dist.json"
            meta_path.write_text(json.dumps(meta), encoding="utf-8")
        out = self.tmp / "bound"
        r = subprocess.run([sys.executable, "-I", str(DIST / "dist.py"), "bind", "--meta", str(meta_path), "--version", VERSION, "--sums", str(self.tmp / "SHA256SUMS"),
                            "--out", str(out), "--repo", REPO, "--base-url", "http://127.0.0.1:8099", *extra], capture_output=True, text=True)
        return r, out

    def gvisor_pin(self):
        values = dict(line.split("=", 1) for line in (REPO_ROOT / "DbDataSandbox/src/DbDataSandbox/gvisor.pin").read_text(encoding="utf-8").splitlines()
                      if line and not line.startswith("#"))
        return values["x86_64.url"], values["x86_64.sha512"]

    def meta(self):
        return json.loads((REPO_ROOT / "DbDataHost/dist.json").read_text(encoding="utf-8"))

    def test_the_package_carries_the_release_the_program_installs_the_vm_from(self):
        r, out = self.bind()
        self.assertEqual(r.returncode, 0, r.stderr)
        m = json.loads((out / "dbdatakit.json").read_text(encoding="utf-8"))
        arch = m["architecture"]["64bit"]
        base = "http://127.0.0.1:8099/dbdatakit/v" + VERSION
        # the Windows zip is unpacked; the Linux zip is saved under another extension so that Scoop copies it whole, and the release's files are copied
        # gVisor's archive comes from gVisor's own address with the pinned sha512, saved under another extension so that Scoop does not unpack it
        url, sha = self.gvisor_pin()
        self.assertEqual(arch["url"], [f"{base}/{self.names['win']}", f"{base}/{self.names['linux']}#/{self.names['linux']}_", f"{base}/SHA256SUMS",
                                       f"{base}/release.sigstore.json", f"{base}/images.json", f"{url}#/gvisor.tar.bz2_"])
        import hashlib
        self.assertEqual(arch["hash"], [hashlib.sha256((self.tmp / n).read_bytes()).hexdigest()
                                        for n in (self.names["win"], self.names["linux"], "SHA256SUMS", "release.sigstore.json", "images.json")] + [f"sha512:{sha}"])
        self.assertEqual(m["bin"], self.meta()["platforms"]["win-x64"]["exe"])
        self.assertNotIn("32bit", m["architecture"])

    def test_a_release_without_images_json_is_packaged_without_it(self):
        # a snapshot of a branch is attested and has no images
        (self.tmp / "images.json").unlink()
        self.listed = tuple(n for n in self.listed if n != "images.json")
        self.write_sums()
        r, out = self.bind()
        self.assertEqual(r.returncode, 0, r.stderr)
        urls = json.loads((out / "dbdatakit.json").read_text(encoding="utf-8"))["architecture"]["64bit"]["url"]
        self.assertEqual(len(urls), 5)
        self.assertFalse(any(u.endswith("images.json") for u in urls))

    def test_a_test_serves_gvisors_archive_from_its_own_address_with_the_same_pinned_hash(self):
        r, out = self.bind(extra=("--pinned-base", "http://127.0.0.1:8099/gvisor/"))
        self.assertEqual(r.returncode, 0, r.stderr)
        arch = json.loads((out / "dbdatakit.json").read_text(encoding="utf-8"))["architecture"]["64bit"]
        self.assertEqual(arch["url"][-1], "http://127.0.0.1:8099/gvisor/gvisor.tar.bz2#/gvisor.tar.bz2_")
        self.assertEqual(arch["hash"][-1], "sha512:" + self.gvisor_pin()[1])

    def test_a_pin_without_the_address_or_the_hash_of_its_architecture_is_refused(self):
        meta = self.meta()
        meta["scoopWith"]["pinned"] = [{"pin": "DbDataSandbox/src/DbDataSandbox/gvisor.pin", "arch": "aarch64"}]
        r, _ = self.bind(meta)
        self.assertNotEqual(r.returncode, 0)
        self.assertIn("gvisor.pin has no aarch64.url and aarch64.sha512", r.stderr)

    def test_the_attestation_and_the_checksums_are_required(self):
        (self.tmp / "release.sigstore.json").unlink()
        r, _ = self.bind()
        self.assertNotEqual(r.returncode, 0)
        self.assertIn("release.sigstore.json is not beside SHA256SUMS", r.stderr)

    def test_a_file_that_is_not_the_one_the_checksums_list_is_refused(self):
        (self.tmp / "images.json").write_text("changed", encoding="utf-8")
        r, _ = self.bind()
        self.assertNotEqual(r.returncode, 0)
        self.assertIn("images.json has the SHA-256", r.stderr)

    def test_scoop_registers_no_service_and_the_host_has_no_install_script_for_windows(self):
        r, out = self.bind()
        self.assertEqual(r.returncode, 0, r.stderr)
        self.assertEqual(sorted(f.name for f in out.iterdir()), ["dbdatakit.json", "install.sh"])
        m = json.loads((out / "dbdatakit.json").read_text(encoding="utf-8"))
        post, undo = "\n".join(m["post_install"]), "\n".join(m["pre_uninstall"])
        self.assertNotIn("(Words $Register)", post)
        self.assertIn("$Service = 'DbDataKit'", post)
        self.assertLess(post.index("if (-not $global)"), post.index("Move-Item"))
        self.assertIn("'*.zip_'", post)
        self.assertIn("'*.bz2_'", post)
        self.assertIn("Start-Service -Name $Service", post)
        # the program's own `service install` makes the service; the package unregisters it on an uninstall only, and starts one an update found stopped
        self.assertIn("$Unregister = 'service uninstall'", undo)
        self.assertIn("if ($cmd -eq 'uninstall')", undo)
        self.assertNotIn("Remove-NetFirewallRule", undo)
        self.assertNotIn("Remove-Item", undo)

    def test_the_scripts_are_balanced_powershell(self):
        r, out = self.bind()
        self.assertEqual(r.returncode, 0, r.stderr)
        m = json.loads((out / "dbdatakit.json").read_text(encoding="utf-8"))
        for name in ("post_install", "pre_uninstall"):
            check_balanced("\n".join(m[name]))
            if PWSH:
                f = self.tmp / f"{name}.ps1"
                f.write_text("\n".join(m[name]) + "\n", encoding="utf-8")
                r = subprocess.run([PWSH, "-NoProfile", "-Command", f"$e=$null;[void][System.Management.Automation.Language.Parser]::ParseFile('{f}',[ref]$null,[ref]$e);if($e){{$e|Out-String;exit 1}}"], capture_output=True, text=True)
                self.assertEqual(r.returncode, 0, r.stdout + r.stderr)

    def test_the_package_needs_the_machine_scope_and_the_service_names(self):
        for change, words in (({"windowsScope": "user"}, "windowsScope 'machine'"), ({"service": {"name": "DbDataKit"}}, "service.name and service.unregister")):
            r, _ = self.bind({**self.meta(), **change})
            self.assertNotEqual(r.returncode, 0)
            self.assertIn(words, r.stderr)


if __name__ == "__main__":
    unittest.main()
