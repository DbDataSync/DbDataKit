"""Tests for the standard distribution files: dist.py binding, install.sh and install.ps1.

The installers run for real against a local fake of the GitHub releases API that serves real zip files, so what is exercised is
release selection (tag prefix, prerelease rules), checksum verification, file replacement and configuration preservation.
install.ps1 tests need pwsh or Windows PowerShell (set PWSH to its path; CI runs both) and are skipped without it. The bash tests run on
Linux and macOS only.
"""
import hashlib
import http.server
import io
import json
import os
import re
import pathlib
import shutil
import subprocess
import sys
import tempfile
import threading
import unittest
import zipfile

DIST = pathlib.Path(__file__).resolve().parent.parent
PWSH = os.environ.get("PWSH") or shutil.which("pwsh")
REPO = "acme/dbdatakit"

META = {
    "product": "widget",
    "displayName": "Widget",
    "description": "A test widget.",
    "homepage": "https://example.test/widget",
    "license": "MIT",
    "platforms": {"win-x64": {"exe": "widget.exe"}, "linux-x64": {"exe": "widget"}},
    "windowsScope": "user",
    "preserve": ["settings.json"],
    "requiresDotnet": "10.0",
    "requiresVcRuntime": True,
    "notes": "Read the manual; it's short.",
}


def make_zip(files):
    buf = io.BytesIO()
    with zipfile.ZipFile(buf, "w") as z:
        for name, content in files.items():
            z.writestr(name, content)
    return buf.getvalue()


class FakeGitHub:
    """Serves /repos/<repo>/releases and the asset downloads."""

    def __init__(self):
        self.releases = []   # api dicts, newest first
        self.clock = 0
        self.blobs = {}      # path -> bytes
        outer = self

        class Handler(http.server.BaseHTTPRequestHandler):
            def log_message(self, *a):
                pass

            def do_GET(self):
                path = self.path.split("?")[0]
                query = self.path.partition("?")[2]
                if path == f"/repos/{REPO}/releases":
                    page = 1
                    for kv in query.split("&"):
                        if kv.startswith("page="):
                            page = int(kv[5:])
                    body = json.dumps(outer.releases if page == 1 else [], separators=(",", ":")).encode()   # the real API is compact
                elif path in outer.blobs:
                    body = outer.blobs[path]
                else:
                    self.send_error(404)
                    return
                self.send_response(200)
                if path.endswith("/releases"):
                    self.send_header("Content-Type", "application/json; charset=utf-8")
                self.send_header("Content-Length", str(len(body)))
                self.end_headers()
                self.wfile.write(body)

        self.server = http.server.ThreadingHTTPServer(("127.0.0.1", 0), Handler)
        self.base = f"http://127.0.0.1:{self.server.server_address[1]}"
        threading.Thread(target=self.server.serve_forever, daemon=True).start()

    def close(self):
        self.server.shutdown()
        self.server.server_close()

    def add_release(self, product, version, *, prerelease=False, draft=False, exe_payload=b"v", corrupt=False, crlf=False, rids=("win-x64", "linux-x64"), platforms=None,
                    extra=None, corrupt_extra=False, attest=None):
        tag = f"{product}/v{version}"
        assets, sums = [], []
        files = {}   # what the release's attestation names (the host service's release)
        for rid in rids:
            exe = (platforms or META["platforms"])[rid]["exe"]
            data = make_zip({exe: exe_payload, "settings.json": b'{"shipped": true}', "lib/a.txt": b"a"})
            name = f"{product}-v{version}-{rid}.zip"
            sums.append(f"{hashlib.sha256(data).hexdigest()}  {name}")
            if corrupt:
                sums[-1] = f"{'0' * 64}  {name}"
            self._asset(assets, tag, name, data)
            files[name] = data
        for name, data in (extra or {}).items():   # further assets the release lists in SHA256SUMS (the host service's images.json)
            sums.append(f"{'0' * 64 if corrupt_extra else hashlib.sha256(data).hexdigest()}  {name}")
            self._asset(assets, tag, name, data)
            files[name] = data
        files["SHA256SUMS"] = (("\r\n" if crlf else "\n").join(sums) + ("\r\n" if crlf else "\n")).encode()
        self._asset(assets, tag, "SHA256SUMS", files["SHA256SUMS"])
        if attest:   # the host service's attestation: a function of the release's files that gives the bundle
            self._asset(assets, tag, "release.sigstore.json", attest(files))
        self._asset(assets, tag, "install.sh", b"#!/bin/sh\n")   # unrelated asset
        self.clock += 1
        self.releases.insert(0, {"tag_name": tag, "name": tag, "draft": draft, "prerelease": prerelease,
                                 "published_at": f"2026-10-19T12:{self.clock:02d}:00Z", "body": 'text with "tag_name": inside',
                                 "assets": assets})

    def _asset(self, assets, tag, name, data):
        path = f"/dl/{tag}/{name}"
        self.blobs[path] = data
        assets.append({"name": name, "browser_download_url": self.base + path})


def bind(out, meta=META, version=None, sums=None, trust=None):
    meta_path = out / "dist.json"
    meta_path.write_text(json.dumps(meta))
    cmd = [sys.executable, "-I", str(DIST / "dist.py"), "bind", "--meta", str(meta_path), "--out", str(out), "--repo", REPO]
    if trust:
        cmd += ["--trust", str(trust)]
    if version:
        sums_path = out / "SHA256SUMS"
        sums_path.write_text(sums)
        cmd += ["--version", version, "--sums", str(sums_path)]
    subprocess.run(cmd, check=True, capture_output=True)


class DistTestCase(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.tmp = pathlib.Path(tempfile.mkdtemp(prefix="dist-tests-"))
        bind(cls.tmp)
        cls.gh = FakeGitHub()
        cls.gh.add_release("widget", "2026.1.1.0100", crlf=True)   # sums written by PowerShell on Windows
        cls.gh.add_release("other", "2026.9.9.0900")                               # another product in the same repo
        cls.gh.add_release("widget", "2026.2.2.0200", exe_payload=b"stable-new")
        cls.gh.add_release("widget", "2026.3.3.0300-beta", prerelease=True, exe_payload=b"beta")
        cls.gh.add_release("widget", "2026.4.4.0400", draft=True)                  # never offered
        cls.gh.add_release("widget", "2026.5.5.0500", corrupt=True, prerelease=True, exe_payload=b"corrupt")

    @classmethod
    def tearDownClass(cls):
        cls.gh.close()
        shutil.rmtree(cls.tmp, ignore_errors=True)

    def fresh(self):
        d = pathlib.Path(tempfile.mkdtemp(prefix="dist-case-", dir=self.tmp))
        return d


REPO_ROOT = DIST.parent


class ShippedGlobalEnvTests(unittest.TestCase):
    """The folders the products default to: each service's folder is <the data root>\\<its name> by the one reader (SuiteEnvironment)."""

    # product folder -> the service name its folder has under the root
    SERVICES = {"DbDataKit": "server", "DbDataRunner": "runner", "DbDataWorkspace": "workspace"}   # no Store, Build or Sync service since plan 33 SC23

    def meta(self, path):
        return json.loads((REPO_ROOT / path).read_text(encoding="utf-8"))

    def test_the_root_and_the_services_folder_are_what_the_source_reads_and_registers(self):
        engines = (REPO_ROOT / "Shared/src/DbDataKit.State.Engines/SuiteEnvironment.cs").read_text(encoding="utf-8")
        self.assertIn('DataRootVariable = "DBDATAKIT_DATA"', engines)
        # the machine folder is <ProgramData>\DbDataKit\<service>: the same text the manifests' programData names
        self.assertIn('Environment.SpecialFolder.CommonApplicationData, Environment.SpecialFolderOption.Create), "DbDataKit", name)', engines)
        self.assertIn('{SuiteServices.LinuxDataRoot}/{name}', engines)
        shared = (REPO_ROOT / "Shared/src/DbDataKit.Hosting.Startup/SuiteServices.cs").read_text(encoding="utf-8")
        self.assertIn('LinuxDataRoot = "/var/lib/dbdatakit"', shared)
        listed = engines.split("Services { get; }")[1].split("]")[0]
        for service in list(self.SERVICES.values()) + ["gateway", "build", "store", "sync"]:   # store, sync: the folders the dbdatastore and dbdatasync command lines default to
            self.assertIn(f'"{service}"', listed)

    def test_each_service_names_the_folder_the_shared_reader_gives_it(self):
        for folder, service in (("DbDataKit", "server"), ("DbDataRunner", "runner"), ("DbDataWorkspace", "workspace")):
            program = folder[6:]
            home = f"{folder}/src/DbDataKit.Server/ConsoleSettings.cs" if folder == "DbDataKit" else f"{folder}/src/{folder}.Server/{program}Settings.cs"
            self.assertIn(f'ServiceName = "{service}"', (REPO_ROOT / home).read_text(encoding="utf-8"), home)

    def test_build_is_a_command_line_with_no_service_and_no_installer(self):
        meta = self.meta("DbDataBuild/dist.json")
        for key in ("service", "msi", "announces", "globalEnv", "windowsScope"):
            self.assertNotIn(key, meta)
        self.assertFalse((REPO_ROOT / "DbDataBuild/src/DbDataBuild.Cli/Server").exists())

    def test_sync_is_a_command_line_with_no_service_and_no_installer(self):
        meta = self.meta("DbDataSync/dist.json")      # the Sync server was deleted (plan 33 SC23)
        for key in ("service", "msi", "announces", "globalEnv", "windowsScope"):
            self.assertNotIn(key, meta)

    def test_the_sync_command_line_defaults_to_the_folder_sync(self):
        cli = (REPO_ROOT / "DbDataSync/src/DbDataSync.Cli/CliOptions.cs").read_text(encoding="utf-8")
        self.assertIn('SuiteEnvironment.MachineFolder("sync")', cli)
        self.assertIn('SuiteEnvironment.ResolveServiceFolder("sync")', cli)

    def test_the_gateway_default_is_the_machine_folder_of_the_shared_reader(self):
        host = (REPO_ROOT / "DbDataGateway/src/DbDataGateway.Server/Hosting/GatewayHost.cs").read_text(encoding="utf-8")
        self.assertIn('SuiteEnvironment.ResolveServiceFolder("gateway", environment)', host)

    def test_no_manifest_names_a_variable_of_an_earlier_release(self):
        old = ("DBDATAKIT_CONSOLE_DIR", "DBDATARUNNER_SERVER_DIR", "DBDATASTORE_SERVER_DIR", "DBDATAWORKSPACE_SERVER_DIR", "DBDATABUILD_SERVER_DIR", "DbDataSync__App__RepoRoot")
        for path in REPO_ROOT.glob("*/dist.json"):
            text = path.read_text(encoding="utf-8")
            for name in old:
                self.assertNotIn(name, text, path.name)


class BindTests(DistTestCase):
    def test_scoop_manifest(self):
        out = self.fresh()
        name = "widget-v2026.2.2.0200-win-x64.zip"
        bind(out, version="2026.2.2.0200", sums=f"{'ab' * 32}  {name}\n")
        m = json.loads((out / "widget.json").read_text())
        self.assertEqual(m["version"], "2026.2.2.0200")
        self.assertEqual(m["architecture"]["64bit"]["url"], f"https://github.com/{REPO}/releases/download/widget/v2026.2.2.0200/{name}")
        self.assertEqual(m["architecture"]["64bit"]["hash"], "ab" * 32)
        self.assertEqual(m["bin"], "widget.exe")
        self.assertEqual(m["persist"], ["settings.json"])
        self.assertEqual(m["suggest"], {"Visual C++ Redistributable": ["extras/vcredist2022"]})
        self.assertNotIn("post_install", m)      # no globalEnv in this product
        self.assertNotIn("pre_uninstall", m)

    def test_each_platform_prints_only_its_own_notes(self):
        meta = dict(META, platforms={"win-x64": {"exe": "widget.exe"}, "linux-x64": {"exe": "widget"}},
                    notes={"linux": "LINUX-ONLY-TEXT sudo widget", "windows": "WINDOWS-ONLY-TEXT scoop install widget"})
        out = self.fresh()
        name = "widget-v2026.2.2.0200-win-x64.zip"
        bind(out, meta=meta, version="2026.2.2.0200", sums=f"{'ab' * 32}  {name}\n")
        manifest = json.loads((out / "widget.json").read_text())["notes"]
        self.assertIn("WINDOWS-ONLY-TEXT", manifest)
        self.assertNotIn("LINUX-ONLY-TEXT", manifest)
        ps1, sh = (out / "install.ps1").read_text(), (out / "install.sh").read_text()
        self.assertIn("WINDOWS-ONLY-TEXT", ps1)
        self.assertNotIn("LINUX-ONLY-TEXT", ps1)
        self.assertIn("LINUX-ONLY-TEXT", sh)
        self.assertNotIn("WINDOWS-ONLY-TEXT", sh)

    def test_the_host_service_s_windows_notes_carry_no_linux_install_text(self):
        notes = json.loads((REPO_ROOT / "DbDataHost/dist.json").read_text())["notes"]
        self.assertEqual(sorted(notes), ["linux", "windows"])
        self.assertNotIn("--system", notes["windows"])
        self.assertNotIn("/etc/dbdatakit", notes["windows"])
        self.assertNotIn("scoop", notes["linux"])

    def test_notes_with_another_key_are_refused(self):
        out = self.fresh()
        meta_path = out / "dist.json"
        meta_path.write_text(json.dumps(dict(META, notes={"macos": "x"})))
        r = subprocess.run([sys.executable, "-I", str(DIST / "dist.py"), "bind", "--meta", str(meta_path), "--out", str(out), "--repo", REPO], capture_output=True, text=True)
        self.assertNotEqual(r.returncode, 0)
        self.assertIn("'notes' is a text", r.stderr)

    def test_a_beta_and_a_snapshot_have_a_manifest_that_pins_their_own_zip(self):
        for suffix in ("beta", "snapshot.gabc1234"):
            out = self.fresh()
            version = f"2026.2.2.0200-{suffix}"
            name = f"widget-v{version}-win-x64.zip"
            bind(out, version=version, sums=f"{'cd' * 32}  {name}\n")
            m = json.loads((out / "widget.json").read_text())
            self.assertEqual(m["version"], version)
            self.assertEqual(m["architecture"]["64bit"]["url"], f"https://github.com/{REPO}/releases/download/widget/v{version}/{name}")
            self.assertEqual(m["architecture"]["64bit"]["hash"], "cd" * 32)

    def test_a_global_install_sets_the_machine_variables_and_an_uninstall_removes_only_those(self):
        out = self.fresh()
        meta = dict(META, globalEnv=[{"name": "WIDGET_DIR", "programData": "Acme\\widget"}, {"name": "WIDGET__ROOT", "programData": "Widget"}])
        name = "widget-v2026.2.2.0200-win-x64.zip"
        bind(out, meta=meta, version="2026.2.2.0200", sums=f"{'ab' * 32}  {name}\n")
        m = json.loads((out / "widget.json").read_text())
        post, pre = m["post_install"], m["pre_uninstall"]
        self.assertEqual(post[0], "if ($global) {")        # a per-user install changes nothing
        self.assertEqual(post[-1], "}")
        self.assertIn("SetEnvironmentVariable('WIDGET_DIR', (Join-Path $env:ProgramData 'Acme\\widget'), 'Machine')", post[1])
        self.assertIn("SetEnvironmentVariable('WIDGET__ROOT', (Join-Path $env:ProgramData 'Widget'), 'Machine')", post[2])
        self.assertEqual(pre[0], "if ($global) {")
        self.assertIn("GetEnvironmentVariable('WIDGET_DIR', 'Machine') -eq (Join-Path $env:ProgramData 'Acme\\widget')", pre[1])
        self.assertIn("SetEnvironmentVariable('WIDGET_DIR', $null, 'Machine')", pre[1])
        self.assertIn("scoop install -g", m["notes"])
        self.assertIn("WIDGET_DIR=%ProgramData%\\Acme\\widget", m["notes"])
        self.assertIn("Read the manual", m["notes"])         # the product's own notes stay

    def test_an_uninstall_never_removes_the_shared_data_root(self):
        out = self.fresh()
        meta = dict(META, globalEnv=[{"name": "DBDATAKIT_DATA", "programData": "DbDataKit"}, {"name": "WIDGET_DIR", "programData": "Acme\\widget"}])
        name = "widget-v2026.2.2.0200-win-x64.zip"
        bind(out, meta=meta, version="2026.2.2.0200", sums=f"{'ab' * 32}  {name}\n")
        m = json.loads((out / "widget.json").read_text())
        self.assertIn("SetEnvironmentVariable('DBDATAKIT_DATA', (Join-Path $env:ProgramData 'DbDataKit'), 'Machine')", "\n".join(m["post_install"]))
        undo = "\n".join(m["pre_uninstall"])
        self.assertIn("WIDGET_DIR", undo)
        self.assertNotIn("DBDATAKIT_DATA", undo)          # another product still installed reads it
        self.assertIn("DBDATAKIT_DATA is left in place", m["notes"])

    def test_a_product_that_sets_only_the_shared_root_has_no_uninstall_script(self):
        out = self.fresh()
        meta = dict(META, globalEnv=[{"name": "DBDATAKIT_DATA", "programData": "DbDataKit"}])
        name = "widget-v2026.2.2.0200-win-x64.zip"
        bind(out, meta=meta, version="2026.2.2.0200", sums=f"{'ab' * 32}  {name}\n")
        m = json.loads((out / "widget.json").read_text())
        self.assertIn("post_install", m)
        self.assertNotIn("pre_uninstall", m)
        self.assertIn("DBDATAKIT_DATA=%ProgramData%\\DbDataKit", m["notes"])

    def test_a_bad_global_env_entry_is_refused(self):
        for bad in ({"name": "not a name", "programData": "Widget"}, {"name": "OK", "programData": "C:\\Widget"}, {"name": "OK", "programData": "\\Widget"}, {"name": "OK"}):
            out = self.fresh()
            name = "widget-v2026.2.2.0200-win-x64.zip"
            with self.assertRaises(subprocess.CalledProcessError):
                bind(out, meta=dict(META, globalEnv=[bad]), version="2026.2.2.0200", sums=f"{'ab' * 32}  {name}\n")

    def test_scoop_manifest_needs_the_checksum(self):
        out = self.fresh()
        with self.assertRaises(subprocess.CalledProcessError):
            bind(out, version="2026.2.2.0200", sums="x  other.zip\n")

    def test_bound_installers_carry_the_product(self):
        out = self.fresh()
        bind(out)
        sh = (out / "install.sh").read_text()
        self.assertIn("PRODUCT='widget'", sh)
        self.assertIn("PLATFORMS='linux-x64=widget'", sh)
        self.assertIn("it's short", sh.replace("'\\''", "'"))   # notes quoting survives
        self.assertIn("Product = 'widget'", (out / "install.ps1").read_text().replace('"', "'"))
        self.assertIn("RequiresVcRuntime = $true", (out / "install.ps1").read_text())

    def test_a_product_with_a_windows_service_has_no_install_ps1(self):
        out = self.fresh()
        bind(out, meta=dict(META, service={"name": "WidgetSvc", "register": "service install", "unregister": "service uninstall"}))
        self.assertTrue((out / "install.sh").exists())
        self.assertFalse((out / "install.ps1").exists())

    @unittest.skipIf(os.name == "nt", "install.sh is for Linux and macOS")
    def test_unbound_templates_refuse_to_run(self):
        r = subprocess.run(["bash", str(DIST / "install.sh")], capture_output=True, text=True)
        self.assertNotEqual(r.returncode, 0)
        self.assertIn("not bound", r.stderr)


RECORDER = b"#!/bin/sh\necho \"$@\" > \"$EXPORT_LOG\"\nexit \"${EXPORT_EXIT:-0}\"\n"


class ExportComponentOptionTests(unittest.TestCase):
    """The installer option that adds the PDF export component (plan 32 DBR16, owner decision 2026-11-12): the installers call the product's own `export install` for the release they installed;
    nothing downloads or verifies the component in a script of ours. A fake program records what it was asked."""

    @classmethod
    def setUpClass(cls):
        cls.tmp = pathlib.Path(tempfile.mkdtemp(prefix="dist-export-"))
        cls.gh = FakeGitHub()
        cls.gh.add_release("widget", "2026.2.2.0200", exe_payload=RECORDER)

    @classmethod
    def tearDownClass(cls):
        cls.gh.close()
        shutil.rmtree(cls.tmp, ignore_errors=True)

    def bound(self, **extra):
        out = pathlib.Path(tempfile.mkdtemp(prefix="bound-", dir=self.tmp))
        bind(out, meta=dict(META, **extra))
        return out

    def install(self, out, *args, exit_code="0"):
        home = pathlib.Path(tempfile.mkdtemp(prefix="home-", dir=self.tmp))
        log = home / "export-args"
        env = {**os.environ, "HOME": str(home), "XDG_DATA_HOME": str(home / "data"), "EXPORT_LOG": str(log), "EXPORT_EXIT": exit_code}
        r = subprocess.run(["bash", str(out / "install.sh"), "--api-base", self.gh.base, *args], capture_output=True, text=True, env=env)
        return home, log, r

    def test_the_flag_is_bound_into_both_installers(self):
        on, off = self.bound(exportComponent=True), self.bound()
        self.assertIn("EXPORT_COMPONENT=1", (on / "install.sh").read_text())
        self.assertIn("ExportComponent = $true", (on / "install.ps1").read_text())
        self.assertIn("EXPORT_COMPONENT=0", (off / "install.sh").read_text())
        self.assertIn("ExportComponent = $false", (off / "install.ps1").read_text())

    def test_the_powershell_installer_has_the_option_and_calls_the_product(self):
        text = (DIST / "install.ps1").read_text()
        self.assertIn("[switch]$WithPdfExport", text)
        self.assertIn("[string]$ExportSource", text)
        self.assertIn("@('export', 'install', '--version', $releaseVersion)", text)
        self.assertIn("'--source', $ExportSource", text)

    @unittest.skipIf(os.name == "nt", "install.sh is for Linux and macOS")
    def test_with_pdf_export_runs_the_products_own_install_for_this_release_and_without_it_nothing_runs(self):
        out = self.bound(exportComponent=True)
        home, log, r = self.install(out, "--with-pdf-export")
        self.assertEqual(r.returncode, 0, r.stderr)
        self.assertEqual(log.read_text().strip(), "export install --version 2026.2.2.0200")
        self.assertIn("Adding PDF export", r.stdout)
        home, log, r = self.install(out)
        self.assertEqual(r.returncode, 0, r.stderr)
        self.assertFalse(log.exists())

    @unittest.skipIf(os.name == "nt", "install.sh is for Linux and macOS")
    def test_an_export_source_is_passed_on_and_is_refused_without_the_option(self):
        out = self.bound(exportComponent=True)
        home, log, r = self.install(out, "--with-pdf-export", "--export-source", "/srv/releases/files")
        self.assertEqual(r.returncode, 0, r.stderr)
        self.assertEqual(log.read_text().strip(), "export install --version 2026.2.2.0200 --source /srv/releases/files")
        home, log, r = self.install(out, "--export-source", "/srv/releases/files")
        self.assertNotEqual(r.returncode, 0)
        self.assertIn("--export-source goes with --with-pdf-export", r.stderr)
        self.assertFalse((home / "data" / "widget").exists())      # refused before anything was installed

    @unittest.skipIf(os.name == "nt", "install.sh is for Linux and macOS")
    def test_a_failed_export_install_fails_the_script_in_words_after_the_product_is_installed(self):
        home, log, r = self.install(self.bound(exportComponent=True), "--with-pdf-export", exit_code="3")
        self.assertNotEqual(r.returncode, 0)
        self.assertIn("is installed, but its PDF export was not", r.stderr)
        self.assertIn("export install --version 2026.2.2.0200", r.stderr)
        self.assertTrue((home / "data" / "widget" / "widget").exists())

    @unittest.skipIf(os.name == "nt", "install.sh is for Linux and macOS")
    def test_a_product_without_the_component_ignores_the_option_and_says_so(self):
        home, log, r = self.install(self.bound(), "--with-pdf-export")
        self.assertEqual(r.returncode, 0, r.stderr)
        self.assertIn("has no PDF export component", r.stderr)
        self.assertFalse(log.exists())

    @unittest.skipIf(os.name == "nt", "install.sh is for Linux and macOS")
    def test_a_dry_run_says_what_would_follow(self):
        home, log, r = self.install(self.bound(exportComponent=True), "--dry-run", "--with-pdf-export", "--export-source", "/srv/f")
        self.assertEqual(r.returncode, 0, r.stderr)
        self.assertIn("widget export install --version 2026.2.2.0200 --source /srv/f", r.stdout)
        self.assertFalse(log.exists())


@unittest.skipIf(os.name == "nt", "install.sh is for Linux and macOS")
class HostServiceInstallTests(DistTestCase):
    """install.sh for the host service (dbdatakit, DbDataHost/dist.json): the release's images.json is downloaded and checked against SHA256SUMS with
    the zip; a system install on Linux then pulls the host image images.json names and starts the host's container from it, with no program and no
    unit (DbDataHost/tests/check-install.sh runs that part on a machine with Docker)."""

    HOST = dict(META, product="hoster", displayName="Hoster", platforms={"linux-x64": {"exe": "hoster"}}, hostService=True)
    COMMIT = "26d16513386ffaa790b1c32f927544f1322e4194"   # sign_release.py's commit
    IMAGES = json.dumps({"schema": "dbdatakit-release-images/3", "commit": COMMIT, "images": {}}).encode()
    BRANCH = "https://github.com/DbDataSync/DbDataKit/.github/workflows/suite-release.yml@refs/heads/feature-x"

    @classmethod
    def signed(cls, signer=None, skip=None, commit=None):
        """An attestation of the release's files, made by dist/tests/sign_release.py with the test's trust (all but `skip`)."""
        def attest(files):
            folder = pathlib.Path(tempfile.mkdtemp(prefix="attest-", dir=cls.tmp))
            args = [sys.executable, "-I", str(DIST / "tests" / "sign_release.py"), "sign", str(cls.keys), str(folder / "bundle.json")]
            for name, data in files.items():
                if name != skip:
                    (folder / name).write_bytes(data)
                    args += ["--file", str(folder / name)]
            if signer:
                args += ["--signer", signer]
            if commit:
                args += ["--commit", commit]
            subprocess.run(args, check=True, capture_output=True)
            return (folder / "bundle.json").read_bytes()
        return attest

    @classmethod
    def setUpClass(cls):
        super().setUpClass()
        cls.keys = cls.tmp / "sigstore"
        subprocess.run([sys.executable, "-I", str(DIST / "tests" / "sign_release.py"), "trust", str(cls.keys)], check=True, capture_output=True)
        platforms = cls.HOST["platforms"]
        cls.gh.add_release("hoster", "2026.6.6.0600", rids=("linux-x64",), platforms=platforms, extra={"images.json": cls.IMAGES}, attest=cls.signed())
        cls.gh.add_release("hoster", "2026.7.7.0700", rids=("linux-x64",), platforms=platforms)
        cls.gh.add_release("hoster", "2026.8.8.0800", rids=("linux-x64",), platforms=platforms, extra={"images.json": cls.IMAGES}, corrupt_extra=True,
                           attest=cls.signed())
        cls.gh.add_release("hoster", "2026.9.9.0900", rids=("linux-x64",), platforms=platforms, extra={"images.json": cls.IMAGES})
        cls.gh.add_release("hoster", "2026.10.10.1000", rids=("linux-x64",), platforms=platforms, extra={"images.json": cls.IMAGES},
                           attest=cls.signed(signer="https://github.com/someone/fork/.github/workflows/suite-release.yml@refs/heads/main"))
        cls.gh.add_release("hoster", "2026.11.11.1100", rids=("linux-x64",), platforms=platforms, extra={"images.json": cls.IMAGES},
                           attest=cls.signed(skip="hoster-v2026.11.11.1100-linux-x64.zip"))
        # a snapshot of a feature branch, a release run from a version tag, and a release whose images.json records another commit than it was signed at
        cls.gh.add_release("hoster", "2026.12.1.0100", rids=("linux-x64",), platforms=platforms, extra={"images.json": cls.IMAGES}, attest=cls.signed(signer=cls.BRANCH))
        cls.gh.add_release("hoster", "2026.12.2.0200", rids=("linux-x64",), platforms=platforms, extra={"images.json": cls.IMAGES},
                           attest=cls.signed(signer="https://github.com/DbDataSync/DbDataKit/.github/workflows/suite-release.yml@refs/tags/dbdatakit/v2026.6.6.0600"))
        cls.gh.add_release("hoster", "2026.12.3.0300", rids=("linux-x64",), platforms=platforms, extra={"images.json": cls.IMAGES}, attest=cls.signed(commit="f" * 40))
        cls.out = cls.tmp / "hoster-bound"
        cls.out.mkdir()
        bind(cls.out, meta={k: v for k, v in cls.HOST.items() if k != "service"}, trust=cls.keys / "trust.json")

    def run_host(self, *args):
        home = self.fresh()
        env = {**os.environ, "HOME": str(home), "XDG_DATA_HOME": str(home / "data")}
        r = subprocess.run(["bash", str(self.out / "install.sh"), "--api-base", self.gh.base, *args], capture_output=True, text=True, env=env)
        return home, r

    def test_the_host_service_s_dist_json_binds_the_host_install(self):
        out = self.fresh()
        subprocess.run([sys.executable, "-I", str(DIST / "dist.py"), "bind", "--meta", str(REPO_ROOT / "DbDataHost/dist.json"), "--out", str(out), "--repo", REPO],
                       check=True, capture_output=True)
        sh = (out / "install.sh").read_text()
        self.assertIn("PRODUCT='dbdatakit'", sh)   # retired-name-ok: the host service's product
        self.assertIn("HOST_SERVICE=1", sh)
        self.assertIn("HOST_SERVICE=0", (self.tmp / "install.sh").read_text())

    def test_the_dry_run_names_the_release_s_images(self):
        home, r = self.run_host("--dry-run", "--version", "2026.6.6.0600")
        self.assertEqual(r.returncode, 0, r.stderr)
        self.assertIn("images    " + self.gh.base + "/dl/hoster/v2026.6.6.0600/images.json", r.stdout)
        self.assertIn("state     postgres, a container the host starts from the image images.json names", r.stdout)
        home, r = self.run_host("--dry-run", "--version", "2026.6.6.0600", "--state-database", "none")
        self.assertEqual(r.returncode, 0, r.stderr)
        self.assertIn("state     none: name your database server in host.yaml before the first start", r.stdout)

    def test_a_state_database_the_host_cannot_start_is_refused_before_anything_is_fetched(self):
        home, r = self.run_host("--version", "2026.6.6.0600", "--state-database", "sqlserver")
        self.assertNotEqual(r.returncode, 0)
        self.assertIn("--state-database sqlserver is not one the host starts yet", r.stderr)
        self.assertFalse((home / "data" / "hoster").exists())
        home, r = self.run_host("--version", "2026.6.6.0600", "--state-database", "postgresql")
        self.assertNotEqual(r.returncode, 0)
        self.assertIn("--state-database is postgres or none, not 'postgresql'.", r.stderr)

    def test_a_release_without_images_json_or_with_another_hash_installs_nothing(self):
        home, r = self.run_host("--version", "2026.7.7.0700")
        self.assertNotEqual(r.returncode, 0)
        self.assertIn("has no images.json", r.stderr)
        self.assertFalse((home / "data" / "hoster").exists())
        home, r = self.run_host("--version", "2026.8.8.0800")
        self.assertNotEqual(r.returncode, 0)
        self.assertIn("Checksum mismatch for images.json", r.stderr)
        self.assertFalse((home / "data" / "hoster").exists())

    def test_a_release_with_no_attestation_or_one_of_another_workflow_or_of_other_files_installs_nothing(self):
        home, r = self.run_host("--version", "2026.9.9.0900")
        self.assertNotEqual(r.returncode, 0)
        self.assertIn("has no attestation (release.sigstore.json), so nothing shows that "
                      "https://github.com/DbDataSync/DbDataKit/.github/workflows/suite-release.yml on refs/heads/main or refs/tags/dbdatakit/v* made it", r.stderr)
        self.assertFalse((home / "data" / "hoster").exists())
        home, r = self.run_host("--version", "2026.10.10.1000")
        self.assertNotEqual(r.returncode, 0)
        self.assertIn("it was signed by https://github.com/someone/fork/.github/workflows/suite-release.yml@refs/heads/main, another repository or workflow", r.stderr)
        self.assertFalse((home / "data" / "hoster").exists())
        home, r = self.run_host("--version", "2026.11.11.1100")
        self.assertNotEqual(r.returncode, 0)
        self.assertIn("it does not name hoster-v2026.11.11.1100-linux-x64.zip, whose SHA-256 is", r.stderr)
        self.assertFalse((home / "data" / "hoster").exists())

    def test_a_release_from_a_version_tag_installs(self):
        home, r = self.run_host("--version", "2026.12.2.0200")
        self.assertEqual(r.returncode, 0, r.stderr)
        self.assertTrue((home / "data" / "hoster" / "hoster").exists())

    def test_a_snapshot_of_a_branch_installs_only_with_its_commit_listed(self):
        home, r = self.run_host("--version", "2026.12.1.0100")
        self.assertNotEqual(r.returncode, 0)
        self.assertIn(f"it was signed by {self.BRANCH} at the commit {self.COMMIT}, and the host trusts that workflow only on refs/heads/main or refs/tags/dbdatakit/v*", r.stderr)
        self.assertIn(f"installed with --trust-release-commit {self.COMMIT}", r.stderr)
        self.assertFalse((home / "data" / "hoster").exists())
        # another commit listed does not help
        home, r = self.run_host("--version", "2026.12.1.0100", "--trust-release-commit", "e" * 40)
        self.assertNotEqual(r.returncode, 0)
        self.assertFalse((home / "data" / "hoster").exists())
        home, r = self.run_host("--version", "2026.12.1.0100", "--trust-release-commit", self.COMMIT.upper())
        self.assertEqual(r.returncode, 0, r.stderr)
        self.assertIn(f"at the commit {self.COMMIT} (https://github.com/DbDataSync/DbDataKit/commit/{self.COMMIT}), which --trust-release-commit lists.", r.stdout)
        self.assertTrue((home / "data" / "hoster" / "hoster").exists())
        home, r = self.run_host("--version", "2026.12.1.0100", "--trust-release-commit", "abc")
        self.assertNotEqual(r.returncode, 0)
        self.assertIn("--trust-release-commit is a full commit id (40 hex digits), not 'abc'.", r.stderr)

    def test_a_release_whose_images_json_records_another_commit_than_it_was_signed_at_installs_nothing(self):
        home, r = self.run_host("--version", "2026.12.3.0300")
        self.assertNotEqual(r.returncode, 0)
        self.assertIn(f"images.json records the commit {self.COMMIT}, and the attestation was signed at the commit {'f' * 40}", r.stderr)
        self.assertFalse((home / "data" / "hoster").exists())

    def test_a_trust_file_under_the_schema_name_release_trust_1_is_refused_naming_the_file_and_the_new_name(self):
        with tempfile.TemporaryDirectory() as tmp:
            path = pathlib.Path(tmp) / "trust.json"
            path.write_text(json.dumps({"schema": "release-trust/1"}), encoding="utf-8")
            r = subprocess.run([sys.executable, "-I", str(DIST / "dist.py"), "bind", "--meta", str(REPO_ROOT / "DbDataHost/dist.json"), "--out", tmp, "--repo", REPO,
                                "--trust", str(path)], capture_output=True, text=True)
        self.assertNotEqual(0, r.returncode)
        self.assertIn(f"{path}: schema is 'release-trust/1', and dist.py binds dbdatakit-release-trust/1", r.stderr)

    def test_the_suite_s_trust_is_bound_from_its_file(self):
        out = self.fresh()
        subprocess.run([sys.executable, "-I", str(DIST / "dist.py"), "bind", "--meta", str(REPO_ROOT / "DbDataHost/dist.json"), "--out", str(out), "--repo", REPO],
                       check=True, capture_output=True)
        sh = (out / "install.sh").read_text()
        self.assertIn("TRUST_WORKFLOW='https://github.com/DbDataSync/DbDataKit/.github/workflows/suite-release.yml'", sh)
        self.assertIn("TRUST_REFS='refs/heads/main\nrefs/tags/dbdatakit/v*'", sh)
        self.assertIn("TRUST_ISSUER='https://token.actions.githubusercontent.com'", sh)
        # the Fulcio extensions, by the OIDs the trust file names
        self.assertIn("TRUST_OID_COMMIT='1.3.6.1.4.1.57264.1.13'", sh)
        self.assertIn("TRUST_OID_REF='1.3.6.1.4.1.57264.1.14'", sh)
        self.assertIn("-----BEGIN CERTIFICATE-----", sh)
        # the transparency log of Sigstore's public instance, by its key's id
        self.assertIn("c0d23d6ad406973f9559f3ba2d1ca01f84147d8ffc5b8445c224f98b9591801d ecdsa ", sh)
        self.assertNotIn("TRUST_WORKFLOW='", (self.tmp / "install.sh").read_text())

    def test_without_a_system_install_only_the_program_is_put_in_place(self):
        home, r = self.run_host("--version", "2026.6.6.0600")
        self.assertEqual(r.returncode, 0, r.stderr)
        self.assertIn("The release's attestation names hoster-v2026.6.6.0600-linux-x64.zip, images.json and SHA256SUMS, signed by "
                      "https://github.com/DbDataSync/DbDataKit/.github/workflows/suite-release.yml on refs/heads/main or refs/tags/dbdatakit/v* at the commit "
                      f"{self.COMMIT} (https://github.com/DbDataSync/DbDataKit/commit/{self.COMMIT}).", r.stdout)
        self.assertTrue((home / "data" / "hoster" / "hoster").exists())
        self.assertIn("only a system install on Linux (--system, as root) sets up the host service", r.stderr)
        template = (DIST / "install.sh").read_text()
        for word in ('one_off settings init --images "$RELEASE_FILES/images.json" --state-database "$STATE_DATABASE" "${trust_args[@]}" --settings "$HOST_SETTINGS"',
                     'one_off container wrapper --image "$HOST_IMAGE" --settings "$HOST_SETTINGS"', '"$HOST_COMMAND" container install'):
            self.assertIn(word, template)
        # the host runs from its image: the install writes no unit
        for word in ("/etc/systemd/system", "service unit", "--systemd-dir"):
            self.assertNotIn(word, template)


@unittest.skipIf(os.name == "nt", "install.sh is for Linux and macOS")
class BashInstallerTests(DistTestCase):
    def run_sh(self, home, *args):
        env = {**os.environ, "HOME": str(home), "XDG_DATA_HOME": str(home / "data")}
        return subprocess.run(["bash", str(self.tmp / "install.sh"), "--api-base", self.gh.base, *args],
                              capture_output=True, text=True, env=env)

    def test_an_unknown_option_is_refused_before_anything_is_fetched(self):
        home = self.fresh()
        r = self.run_sh(home, "--no-such-option", "x")
        self.assertNotEqual(r.returncode, 0)
        self.assertIn("unknown option --no-such-option", r.stderr)
        self.assertFalse((home / "data" / "widget").exists())

    def test_latest_is_the_newest_stable_release_of_this_product(self):
        r = self.run_sh(self.fresh(), "--dry-run")
        self.assertEqual(r.returncode, 0, r.stderr)
        self.assertIn("Widget 2026.2.2.0200 (widget/v2026.2.2.0200)", r.stdout)
        self.assertIn("widget-v2026.2.2.0200-linux-x64.zip", r.stdout)

    def test_prerelease_flag_allows_a_prerelease_but_never_a_draft(self):
        r = self.run_sh(self.fresh(), "--dry-run", "--prerelease")
        self.assertIn("2026.5.5.0500", r.stdout)   # newest non-draft
        self.assertIn("[prerelease]", r.stdout)

    def test_specific_version(self):
        r = self.run_sh(self.fresh(), "--dry-run", "--version", "2026.1.1.0100")
        self.assertIn("Widget 2026.1.1.0100", r.stdout)
        r = self.run_sh(self.fresh(), "--dry-run", "--version", "widget/v2026.1.1.0100")
        self.assertIn("Widget 2026.1.1.0100", r.stdout)

    def test_unknown_version_fails(self):
        r = self.run_sh(self.fresh(), "--dry-run", "--version", "1.0")
        self.assertNotEqual(r.returncode, 0)
        self.assertIn("No Widget release 1.0", r.stderr)

    def test_install_then_upgrade_keeps_configuration(self):
        home = self.fresh()
        r = self.run_sh(home)
        self.assertEqual(r.returncode, 0, r.stderr)
        target = home / "data" / "widget"
        self.assertEqual((target / "widget").read_bytes(), b"stable-new")
        self.assertTrue(os.access(target / "widget", os.X_OK))
        self.assertTrue((target / "lib" / "a.txt").exists())
        self.assertEqual(os.readlink(home / ".local" / "bin" / "widget"), str(target / "widget"))
        self.assertIn("Read the manual", r.stdout)

        (target / "settings.json").write_text('{"mine": true}')
        r = self.run_sh(home, "--version", "2026.1.1.0100")
        self.assertEqual(r.returncode, 0, r.stderr)
        self.assertEqual((target / "widget").read_bytes(), b"v")
        self.assertEqual((target / "settings.json").read_text(), '{"mine": true}')
        self.assertIn("Kept your existing settings.json", r.stdout)

    def test_checksum_mismatch_installs_nothing(self):
        home = self.fresh()
        r = self.run_sh(home, "--version", "2026.5.5.0500")
        self.assertNotEqual(r.returncode, 0)
        self.assertIn("Checksum mismatch", r.stderr)
        self.assertFalse((home / "data" / "widget").exists())


class GatewayContainerManagementTests(unittest.TestCase):
    """The Gateway's management API is the administration API: its container image listens on it on the container's addresses, where the console
    reaches it over the network the host gives the two, and exposes only the public listener (where people sign in at the identity home) and Flight
    SQL, so the machine's addresses publish 7822 only when the host's settings name it (docs/host-service.md, "The settings file")."""

    def test_the_image_listens_on_management_on_the_container_s_addresses_and_exposes_only_public_and_flight(self):
        text = (REPO_ROOT / "dist/images/Dockerfile.gateway").read_text(encoding="utf-8")
        lines = [line for line in text.splitlines() if not line.lstrip().startswith("#")]
        code = "\n".join(lines)
        self.assertIn("DBDATAKIT_Gateway__Management__Listen=https://0.0.0.0:7822", code)
        self.assertIn("DBDATAKIT_Gateway__Public__Listen=https://0.0.0.0:7820", code)
        self.assertIn("DBDATAKIT_Gateway__FlightSql__Listen=https://0.0.0.0:7821", code)
        self.assertNotIn("Management__Enabled=false", code)         # on by default is the owner's decision (D15)
        self.assertEqual([line for line in lines if line.startswith("EXPOSE")], ["EXPOSE 7820 7821"])

    def test_the_host_gives_no_container_a_variable_that_moves_a_listener(self):
        # the image opens the port itself; the host passes no variable of its own but the endpoint's (DockerServiceContainers.Body)
        for path in sorted((REPO_ROOT / "Shared/src/DbDataKit.Host").glob("*.cs")):
            self.assertNotIn("__Listen=", path.read_text(encoding="utf-8"), path.name)


class ServiceImageTests(unittest.TestCase):
    """The images of dist/images: each service's image, and the runtime image of sandboxed runs, run as a user of their own, the egress sidecar's
    image and the host service's image alone run as root, and the licence texts the base image carries are the ones dist/images/native-parts.txt records."""

    def test_each_service_image_runs_as_its_own_user_and_none_as_root(self):
        import re
        users = {}
        for path in sorted((REPO_ROOT / "dist/images").glob("Dockerfile.*")):
            if path.name.endswith(".dockerignore") or path.name == "Dockerfile.base":
                continue
            if path.name == "Dockerfile.egress":
                # nftables and dnsmasq's sets need NET_ADMIN in effect, which a user other than root gets only through file capabilities, and
                # no-new-privileges, which the host sets, ignores those; the host drops every other capability
                self.assertNotRegex(path.read_text(encoding="utf-8"), r"(?m)^\s*USER\s", "the egress image runs as root, with NET_ADMIN alone")
                continue
            if path.name == "Dockerfile.host":
                # the host service runs as root, as its unit does: it holds the platform's socket, writes the host's folders root owns and opens the TPM
                self.assertNotRegex(path.read_text(encoding="utf-8"), r"(?m)^\s*USER\s", "the host service's image runs as root")
                continue
            code = [line for line in path.read_text(encoding="utf-8").splitlines() if not line.lstrip().startswith("#")]
            found = [m.group(1) for line in code if (m := re.match(r"USER\s+(\S+)$", line.strip()))]
            self.assertEqual(1, len(found), f"{path.name} sets its USER once")
            user = found[0]
            self.assertRegex(user, r"^[1-9]\d+:[1-9]\d+$", f"{path.name} runs as a numeric user and group that are not root")
            self.assertNotIn(user, users.values(), f"{path.name} shares its user with another image")
            users[path.name] = user
        self.assertEqual({"Dockerfile.console": "10101:10101", "Dockerfile.gateway": "10102:10102", "Dockerfile.runner": "10103:10103",
                          "Dockerfile.workspace": "10104:10104", "Dockerfile.runtime": "65534:65534"}, users)

    def test_the_export_layer_runs_as_the_gateways_user(self):
        import re
        code = [line.strip() for line in (REPO_ROOT / "dist/export/Dockerfile").read_text(encoding="utf-8").splitlines() if not line.lstrip().startswith("#")]
        users = [line for line in code if re.match(r"USER\s", line)]
        # it installs its packages as root and runs as the Gateway's own user, as the Gateway's image does
        self.assertEqual("USER 10102:10102", users[-1])
        self.assertEqual("USER 10102:10102", [line for line in code if line][-1])

    def test_the_licence_texts_are_the_recorded_ones(self):
        import hashlib
        lines = [line.split() for line in (REPO_ROOT / "dist/images/native-parts.txt").read_text(encoding="utf-8").splitlines()
                 if line.strip() and not line.lstrip().startswith("#")]
        self.assertTrue(lines)
        for pattern, licence, sha, *spdx in lines:
            with self.subTest(part=pattern):
                self.assertTrue(spdx, "every part names its licence as an SPDX expression")
                if licence == "DbDataKit/LICENSE":
                    self.assertEqual("-", sha)
                    continue
                path = REPO_ROOT / "licenses/native" / licence
                self.assertTrue(path.is_file(), f"{licence} is under licenses/native")
                self.assertEqual(sha, hashlib.sha256(path.read_bytes()).hexdigest(), f"licenses/native/{licence} is not the text native-parts.txt records")

    def test_buns_licence_files_name_the_pinned_release_and_the_lgpl_texts_of_what_it_links(self):
        # Bun links JavaScriptCore (LGPL-2.0) and tinycc (LGPL-2.1) statically: the LGPL asks for its text and for where the source is, beside
        # Bun's own licence, and the notice of the source names the release bun.pin pins, so a new pin needs a new notice
        lines = [line.split() for line in (REPO_ROOT / "dist/images/native-parts.txt").read_text(encoding="utf-8").splitlines()
                 if line.strip() and not line.lstrip().startswith("#")]
        bun = [licence for pattern, licence, *_ in lines if pattern == "/opt/dbdatakit/workspace/bun/bun"]
        self.assertEqual(["bun/LICENSE.md", "bun/LGPL-2.0-JavaScriptCore.txt", "bun/LGPL-2.1-tinycc.txt", "bun/SOURCES.md"], bun)
        self.assertIn("GNU LIBRARY GENERAL PUBLIC LICENSE\n\t\t       Version 2, June 1991",
                      (REPO_ROOT / "licenses/native/bun/LGPL-2.0-JavaScriptCore.txt").read_text(encoding="utf-8"))
        self.assertIn("GNU LESSER GENERAL PUBLIC LICENSE\n\t\t       Version 2.1, February 1999",
                      (REPO_ROOT / "licenses/native/bun/LGPL-2.1-tinycc.txt").read_text(encoding="utf-8"))
        version = next(line.split("=", 1)[1] for line in (REPO_ROOT / "bun.pin").read_text(encoding="utf-8").splitlines() if line.startswith("VERSION="))
        sources = (REPO_ROOT / "licenses/native/bun/SOURCES.md").read_text(encoding="utf-8")
        self.assertIn(f"Bun {version} ", sources)
        self.assertIn(f"/releases/tag/bun-v{version}", sources)
        self.assertIn(f"/tree/bun-v{version}", sources)

    @unittest.skipIf(os.name == "nt", "the script runs where the packages are made, on Linux")
    def test_a_package_gets_buns_licence_files_and_a_changed_one_is_found(self):
        script = str(REPO_ROOT / "dist/images/part-licences.sh")
        bun = "/opt/dbdatakit/workspace/bun/bun"
        with tempfile.TemporaryDirectory() as folder:
            copied = subprocess.run(["bash", script, "copy", bun, folder], capture_output=True, text=True)
            self.assertEqual(0, copied.returncode, copied.stderr)
            self.assertEqual(["LGPL-2.0-JavaScriptCore.txt", "LGPL-2.1-tinycc.txt", "LICENSE.md", "SOURCES.md"], sorted(os.listdir(folder)))
            checked = subprocess.run(["bash", script, "check", bun, folder], capture_output=True, text=True)
            self.assertEqual(0, checked.returncode, checked.stderr)
            with open(os.path.join(folder, "LICENSE.md"), "a", encoding="utf-8") as f:
                f.write("changed\n")
            changed = subprocess.run(["bash", script, "check", bun, folder], capture_output=True, text=True)
            self.assertEqual(1, changed.returncode)
            self.assertIn("LICENSE.md is not the text", changed.stderr)
            shutil.copy(REPO_ROOT / "licenses/native/bun/LICENSE.md", os.path.join(folder, "LICENSE.md"))
            os.remove(os.path.join(folder, "SOURCES.md"))
            missing = subprocess.run(["bash", script, "check", bun, folder], capture_output=True, text=True)
            self.assertEqual(1, missing.returncode)
            self.assertIn("has no SOURCES.md", missing.stderr)


@unittest.skipIf(os.name == "nt", "install.sh is for Linux and macOS")
class ShippedGatewayTests(unittest.TestCase):
    """The Gateway ships a linux-x64 zip (framework-dependent, install.sh) and no Windows zip: on Windows the host service runs the suite in the VM
    keeper's VM. Its real dist.json is bound and installed from a fake release."""

    PRODUCT = "dbdatakit-gateway"
    VERSION = "2026.11.11.1200"

    @classmethod
    def setUpClass(cls):
        cls.meta = json.loads((REPO_ROOT / "DbDataGateway" / "dist.json").read_text(encoding="utf-8"))
        cls.tmp = pathlib.Path(tempfile.mkdtemp(prefix="dist-gateway-"))
        cls.gh = FakeGitHub()
        cls.gh.add_release(cls.PRODUCT, cls.VERSION, exe_payload=b"#!/bin/sh\n", platforms=cls.meta["platforms"], rids=tuple(cls.meta["platforms"]))
        cls.bound = cls.tmp / "bound"
        cls.bound.mkdir()
        sums = "".join(f"{'ab' * 32}  {cls.PRODUCT}-v{cls.VERSION}-{rid}.zip\n" for rid in cls.meta["platforms"])
        bind(cls.bound, meta=cls.meta, version=cls.VERSION, sums=sums)

    @classmethod
    def tearDownClass(cls):
        cls.gh.close()
        shutil.rmtree(cls.tmp, ignore_errors=True)

    def test_it_lists_the_linux_platform_only_and_the_zip_needs_the_runtime(self):
        self.assertEqual(sorted(self.meta["platforms"]), ["linux-x64"])
        self.assertEqual(self.meta["platforms"]["linux-x64"]["exe"], "dbdatakit-gateway")
        self.assertEqual(self.meta["platforms"]["linux-x64"]["requiresDotnet"], "10.0")

    def test_there_is_no_scoop_manifest_and_no_powershell_installer(self):
        self.assertTrue((self.bound / "install.sh").exists())
        self.assertFalse((self.bound / f"{self.PRODUCT}.json").exists())
        self.assertFalse((self.bound / "install.ps1").exists())

    def test_the_shell_installer_takes_the_linux_zip(self):
        sh = (self.bound / "install.sh").read_text()
        self.assertIn("PLATFORMS='linux-x64=dbdatakit-gateway'", sh)
        self.assertIn("REQUIRES_DOTNET='10.0'", sh)

    @unittest.skipIf(os.name == "nt", "install.sh is for Linux and macOS")
    def test_install_sh_installs_the_linux_zip(self):
        home = pathlib.Path(tempfile.mkdtemp(prefix="home-", dir=self.tmp))
        out = pathlib.Path(tempfile.mkdtemp(prefix="bound-", dir=self.tmp))
        bind(out, meta=self.meta)
        env = {**os.environ, "HOME": str(home), "XDG_DATA_HOME": str(home / "data")}
        r = subprocess.run(["bash", str(out / "install.sh"), "--api-base", self.gh.base, "--dry-run"], capture_output=True, text=True, env=env)
        self.assertEqual(r.returncode, 0, r.stderr)
        self.assertIn(f"{self.PRODUCT}-v{self.VERSION}-linux-x64.zip", r.stdout)
        r = subprocess.run(["bash", str(out / "install.sh"), "--api-base", self.gh.base], capture_output=True, text=True, env=env)
        self.assertEqual(r.returncode, 0, r.stderr)
        target = home / "data" / self.PRODUCT
        self.assertTrue(os.access(target / "dbdatakit-gateway", os.X_OK))     # the product's folder holds the program
        self.assertEqual(os.readlink(home / ".local" / "bin" / "dbdatakit-gateway"), str(target / "dbdatakit-gateway"))
        self.assertIn("host service", r.stdout)                            # the notes: the suite's services run under the host service


@unittest.skipUnless(PWSH, "pwsh not available")
class PowerShellInstallerTests(DistTestCase):
    def run_ps(self, *args):
        # A PSModulePath left by a parent PowerShell 7 stops Windows PowerShell 5.1 from finding its own modules.
        env = {k: v for k, v in os.environ.items() if k.upper() != "PSMODULEPATH"}   # Windows upper-cases the names
        return subprocess.run([PWSH, "-NoProfile", "-File", str(self.tmp / "install.ps1"), "-ApiBase", self.gh.base, *args],
                              capture_output=True, text=True, env=env)

    def test_latest_is_the_newest_stable_release_of_this_product(self):
        r = self.run_ps("-DryRun")
        self.assertEqual(r.returncode, 0, r.stderr)
        self.assertIn("Widget 2026.2.2.0200 (widget/v2026.2.2.0200)", r.stdout)
        self.assertIn("widget-v2026.2.2.0200-win-x64.zip", r.stdout)

    def test_prerelease_and_version_selection(self):
        r = self.run_ps("-DryRun", "-IncludePrerelease")
        self.assertIn("2026.5.5.0500", r.stdout)
        r = self.run_ps("-DryRun", "-Version", "2026.1.1.0100")
        self.assertIn("Widget 2026.1.1.0100", r.stdout)

    def test_install_then_upgrade_keeps_configuration(self):
        target = self.fresh() / "inst"
        r = self.run_ps("-InstallDir", str(target), "-NoPath")
        self.assertEqual(r.returncode, 0, r.stderr)
        self.assertEqual((target / "widget.exe").read_bytes(), b"stable-new")
        self.assertTrue((target / "lib" / "a.txt").exists())
        (target / "settings.json").write_text('{"mine": true}')
        r = self.run_ps("-InstallDir", str(target), "-NoPath", "-Version", "2026.1.1.0100")
        self.assertEqual(r.returncode, 0, r.stderr)
        self.assertEqual((target / "widget.exe").read_bytes(), b"v")
        self.assertEqual((target / "settings.json").read_text(), '{"mine": true}')

    def test_checksum_mismatch_installs_nothing(self):
        target = self.fresh() / "inst"
        r = self.run_ps("-InstallDir", str(target), "-NoPath", "-Version", "2026.5.5.0500")
        self.assertNotEqual(r.returncode, 0)
        self.assertIn("Checksum mismatch", r.stdout + r.stderr)
        self.assertFalse(target.exists())


META_X86 = dict(META, product="widget32", displayName="Widget (32-bit)", platforms={"win-x86": {"exe": "widget32.exe"}})


class Win32BindTests(unittest.TestCase):
    """A product whose only Windows platform is win-x86 gets an install.ps1 bound to its 32-bit zip and program, and no install.sh."""

    def test_install_ps1_is_bound_to_the_platform_the_product_has(self):
        with tempfile.TemporaryDirectory() as tmp:
            out = pathlib.Path(tmp)
            bind(out, meta=META_X86)
            ps1 = (out / "install.ps1").read_text()
            self.assertIn("Rid = 'win-x86'", ps1)
            self.assertIn("Exe = 'widget32.exe'", ps1)
            self.assertFalse((out / "install.sh").exists())
        with tempfile.TemporaryDirectory() as tmp:
            out = pathlib.Path(tmp)
            bind(out)
            self.assertIn("Rid = 'win-x64'", (out / "install.ps1").read_text())

    def test_the_template_takes_the_platform_from_the_bound_block(self):
        text = (DIST / "install.ps1").read_text()
        self.assertIn("$rid = $Bound.Rid", text)
        self.assertNotIn("$rid = 'win-x64'", text)
        # only a 64-bit program needs 64-bit Windows; a 32-bit one goes to Program Files (x86) where there is one
        self.assertIn("if ($rid -eq 'win-x64' -and -not [Environment]::Is64BitOperatingSystem)", text)
        self.assertIn("${env:ProgramFiles(x86)}", text)


@unittest.skipUnless(PWSH, "pwsh not available")
class Win32InstallerTests(unittest.TestCase):
    """install.ps1 of a 32-bit program finds and installs the release's win-x86 zip."""

    @classmethod
    def setUpClass(cls):
        cls.tmp = pathlib.Path(tempfile.mkdtemp(prefix="dist-x86-"))
        bind(cls.tmp, meta=META_X86)
        cls.gh = FakeGitHub()
        cls.gh.add_release("widget32", "2026.2.2.0200", exe_payload=b"x86", rids=("win-x86",), platforms=META_X86["platforms"])

    @classmethod
    def tearDownClass(cls):
        cls.gh.close()
        shutil.rmtree(cls.tmp, ignore_errors=True)

    def run_ps(self, *args):
        env = {k: v for k, v in os.environ.items() if k.upper() != "PSMODULEPATH"}
        return subprocess.run([PWSH, "-NoProfile", "-File", str(self.tmp / "install.ps1"), "-ApiBase", self.gh.base, *args],
                              capture_output=True, text=True, env=env)

    def test_the_32_bit_zip_is_found_and_installed(self):
        r = self.run_ps("-DryRun")
        self.assertEqual(r.returncode, 0, r.stderr)
        self.assertIn("widget32-v2026.2.2.0200-win-x86.zip", r.stdout)
        target = self.tmp / "inst"
        r = self.run_ps("-InstallDir", str(target), "-NoPath")
        self.assertEqual(r.returncode, 0, r.stdout + r.stderr)
        self.assertEqual((target / "widget32.exe").read_bytes(), b"x86")


@unittest.skipUnless(PWSH, "pwsh not available")
class UnknownPowerShellOptionTests(DistTestCase):
    """install.ps1 refuses a parameter it does not have, as PowerShell refuses any, before anything is fetched."""

    def test_an_unknown_option_is_refused_before_anything_is_fetched(self):
        env = {k: v for k, v in os.environ.items() if k.upper() != "PSMODULEPATH"}
        target = self.fresh() / "inst"
        r = subprocess.run([PWSH, "-NoProfile", "-File", str(self.tmp / "install.ps1"), "-ApiBase", self.gh.base, "-InstallDir", str(target), "-NoPath", "-NoSuchOption"],
                           capture_output=True, text=True, env=env)
        self.assertNotEqual(r.returncode, 0)
        self.assertIn("NoSuchOption", self.message(r.stdout + r.stderr))
        self.assertFalse(target.exists())

    @staticmethod
    def message(output):
        # PowerShell 7 prints an error in colour and wraps it to the console's width under a `|` border; the sentence is read as one line of text
        plain = re.sub(r"\x1b\[[0-9;?]*[A-Za-z]", "", output)
        lines = (re.sub(r"^\s*\|\s?", "", line) for line in plain.splitlines())
        return re.sub(r"\s+", " ", " ".join(lines))


if __name__ == "__main__":
    unittest.main()
