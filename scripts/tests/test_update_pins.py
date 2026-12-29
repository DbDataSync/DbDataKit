"""scripts/update_pins.py against recorded vendor answers: no network, no real repository but a throwaway one."""
import contextlib
import hashlib
import io
import json
import os
import shutil
import subprocess
import sys
import tarfile
import tempfile
import unittest
import zipfile

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
sys.path.insert(0, os.path.join(ROOT, "scripts"))
import update_pins  # noqa: E402

COMMIT = "0123456789012345678901234567890123456789"
# the files of the repository the script reads; each test gets its own copy
COPIED = (update_pins.DUCKDB_PIN, update_pins.POLYGLOT_PIN, update_pins.GVISOR_PIN, update_pins.PINNED_COMMIT_CS, update_pins.AST_SCRIPT,
          update_pins.AST_TYPES)
EXPRESSIONS = b"pub enum Expression {\n    Abs(Box<UnaryFunc>),\n    DateAdd(Box<DateFunc>),\n}\n"


def sha(data, algorithm="sha256"):
    return hashlib.new(algorithm, data).hexdigest()


def tarball(files, mode="w:gz"):
    out = io.BytesIO()
    with tarfile.open(fileobj=out, mode=mode) as tar:
        for name, data in files:
            info = tarfile.TarInfo(name)
            info.size = len(data)
            tar.addfile(info, io.BytesIO(data))
    return out.getvalue()


class Recorded(update_pins.Web):
    """Answers from a dictionary of address to bytes; an address not in it fails as a 404 does."""

    def __init__(self, answers):
        super().__init__()
        self.answers, self.asked = answers, []

    def open(self, url):
        self.asked.append(url)
        if url not in self.answers:
            raise update_pins.PinError(f"{url} answered 404")
        return io.BytesIO(self.answers[url])


class Repo(unittest.TestCase):
    def setUp(self):
        self.root = tempfile.mkdtemp()
        self.addCleanup(shutil.rmtree, self.root, ignore_errors=True)
        for path in COPIED:
            target = os.path.join(self.root, *path.split("/"))
            os.makedirs(os.path.dirname(target), exist_ok=True)
            shutil.copy(os.path.join(ROOT, *path.split("/")), target)
        self.pins = {name: update_pins.pin_values(update_pins.read(self.root, path)) for name, path in
                     (("duckdb", update_pins.DUCKDB_PIN), ("polyglot", update_pins.POLYGLOT_PIN), ("gvisor", update_pins.GVISOR_PIN))}

    # recorded vendor answers: the newest release of each vendor is `version`

    def duckdb(self, version, wrong_checksum=False):
        pin = self.pins["duckdb"]
        tag = "v" + version
        answers, assets = {}, []
        for key in [k for k in pin if k.startswith("ARCHIVE_") and not k.startswith("ARCHIVE_SHA256_")]:
            name, lib = pin[key], pin["LIB_" + key.removeprefix("ARCHIVE_")]
            data = tarball([(lib, f"{lib} {version} {key}".encode())])
            assets.append({"name": name, "digest": "sha256:" + ("0" * 64 if wrong_checksum else sha(data))})
            answers[f"https://github.com/duckdb/duckdb/releases/download/{tag}/{name}"] = data
        answers[update_pins.API + "repos/duckdb/duckdb/releases/latest"] = json.dumps({"tag_name": tag, "assets": assets}).encode()
        return answers

    def polyglot(self, version, wrong_checksum=False):
        linux, windows = f"linux {version}".encode(), io.BytesIO()
        with zipfile.ZipFile(windows, "w") as z:
            z.writestr("polyglot.dll", version)
        files = {"polyglot-sql-ffi-linux-x86_64.tar.gz": linux, "polyglot-sql-ffi-windows-x86_64.zip": windows.getvalue()}
        checksums = "".join(f"{'0' * 64 if wrong_checksum else sha(data)}  {name}\n" for name, data in files.items())
        base = f"https://example.invalid/polyglot/{version}/"
        files["checksums.sha256"] = checksums.encode()
        answers = {base + name: data for name, data in files.items()}
        assets = [{"name": name, "browser_download_url": base + name} for name in files]
        answers[update_pins.API + "repos/tobilg/polyglot/releases/latest"] = json.dumps({"tag_name": "v" + version, "assets": assets}).encode()
        answers[update_pins.API + f"repos/tobilg/polyglot/commits/v{version}"] = json.dumps({"sha": COMMIT}).encode()
        answers[f"https://raw.githubusercontent.com/tobilg/polyglot/{COMMIT}/crates/polyglot-sql/src/expressions.rs"] = EXPRESSIONS
        return answers

    def gvisor(self, release, wrong_checksum=False):
        data = tarball([("runsc", f"runsc {release}".encode()), ("containerd-shim-runsc-v1", b"shim"),
                        ("gvisor-bin/gofer", b"gofer"), ("gvisor-bin/a-helper", b"helper")], mode="w:bz2")
        digest = sha(data, "sha512")
        releases = update_pins.GVISOR_RELEASES
        answers = {
            update_pins.GVISOR_BUCKET: json.dumps({"prefixes": ["releases/release/20260101/", "releases/release/latest/"],
                                                   "nextPageToken": "more"}).encode(),
            update_pins.GVISOR_BUCKET + "&pageToken=more": json.dumps(
                {"prefixes": [f"releases/release/{release}/", f"releases/release/{release}.0/"]}).encode(),
        }
        for folder in ("latest", release, release + ".0"):
            answers[f"{releases}{folder}/x86_64/gvisor.tar.bz2.sha512"] = f"{digest}  gvisor.tar.bz2\n".encode()
        answers[f"{releases}{release}/x86_64/gvisor.tar.bz2"] = data + (b"changed" if wrong_checksum else b"")
        return answers

    def unchanged(self):
        gvisor = self.pins["gvisor"]
        answers = {update_pins.API + f"repos/{repo}/releases/latest": json.dumps({"tag_name": "v" + self.pins[name]["VERSION"], "assets": []}).encode()
                   for name, repo in (("duckdb", "duckdb/duckdb"), ("polyglot", "tobilg/polyglot"))}
        answers[f"{update_pins.GVISOR_RELEASES}latest/x86_64/gvisor.tar.bz2.sha512"] = gvisor["x86_64.sha512"].encode()
        return answers

    def run_main(self, answers, argv, publisher=None, environ=None):
        out, err = io.StringIO(), io.StringIO()
        with contextlib.redirect_stdout(out), contextlib.redirect_stderr(err):
            code = update_pins.main(argv, root=self.root, web=Recorded(answers), publisher=publisher, environ=environ or {})
        return code, out.getvalue(), err.getvalue()

    def files(self):
        return {path: update_pins.read(self.root, path) for path in COPIED}


class Checks(Repo):
    def update(self, name, answers):
        with tempfile.TemporaryDirectory() as work:
            return update_pins.CHECKS[name](self.root, Recorded(answers), work)

    def test_a_newer_duckdb_writes_the_version_the_base_and_every_hash(self):
        answers = self.duckdb("99.1.0")
        update = self.update("duckdb", answers)
        pin = update_pins.pin_values(update.files[update_pins.DUCKDB_PIN])
        self.assertEqual("99.1.0", pin["VERSION"])
        self.assertEqual("https://github.com/duckdb/duckdb/releases/download/v99.1.0", pin["BASE"])
        archive = answers[f"{pin['BASE']}/{pin['ARCHIVE_linux_x64']}"]
        self.assertEqual(sha(archive), pin["ARCHIVE_SHA256_linux_x64"])
        self.assertEqual(sha(b"libduckdb.so 99.1.0 ARCHIVE_linux_x64"), pin["LIB_SHA256_linux_x64"])
        self.assertIn("# To move to a new release", update.files[update_pins.DUCKDB_PIN])

    def test_a_newer_polyglot_writes_the_pin_the_commit_and_the_ast_types(self):
        update = self.update("polyglot", self.polyglot("99.0.1"))
        pin = update_pins.pin_values(update.files[update_pins.POLYGLOT_PIN])
        self.assertEqual(("99.0.1", COMMIT), (pin["VERSION"], pin["COMMIT"]))
        self.assertEqual(sha(b"linux 99.0.1"), pin["SHA256_linux_x86_64"])
        self.assertIn(f'const string PinnedCommit = "{COMMIT}"', update.files[update_pins.PINNED_COMMIT_CS])
        types = update.files[update_pins.AST_TYPES]
        self.assertIn(f"# pin: {COMMIT}\n", types)
        self.assertTrue(types.endswith("abs\ndate_add\n"), types)

    def test_a_newer_gvisor_writes_the_release_the_address_and_each_file_docker_runs(self):
        answers = self.gvisor("20991231")
        update = self.update("gvisor", answers)
        pin = update_pins.pin_values(update.files[update_pins.GVISOR_PIN])
        self.assertEqual("20991231", pin["release"])
        self.assertEqual(f"{update_pins.GVISOR_RELEASES}20991231/x86_64/gvisor.tar.bz2", pin["x86_64.url"])
        self.assertEqual(sha(answers[pin["x86_64.url"]], "sha512"), pin["x86_64.sha512"])
        self.assertEqual(["x86_64.file.runsc", "x86_64.file.gvisor-bin/a-helper", "x86_64.file.gvisor-bin/gofer"],
                         [key for key in pin if key.startswith("x86_64.file.")])
        self.assertEqual(sha(b"gofer", "sha512"), pin["x86_64.file.gvisor-bin/gofer"])
        self.assertEqual(self.pins["gvisor"]["runtime_args"], pin["runtime_args"])

    def test_an_unchanged_release_changes_nothing(self):
        for name in update_pins.CHECKS:
            with self.subTest(name):
                self.assertIsNone(self.update(name, self.unchanged()))

    def test_an_older_release_than_the_pin_changes_nothing(self):
        self.assertIsNone(self.update("duckdb", self.duckdb("0.1.0")))
        self.assertIsNone(self.update("gvisor", self.gvisor("20000101")))

    def test_a_checksum_that_does_not_match_is_refused(self):
        for name, answers in (("duckdb", self.duckdb("99.1.0", wrong_checksum=True)),
                              ("polyglot", self.polyglot("99.0.1", wrong_checksum=True)),
                              ("gvisor", self.gvisor("20991231", wrong_checksum=True))):
            with self.subTest(name), self.assertRaisesRegex(update_pins.PinError, "not the"):
                self.update(name, answers)

    def test_a_release_without_a_file_the_pin_names_is_refused(self):
        answers = self.duckdb("99.1.0")
        answers[update_pins.API + "repos/duckdb/duckdb/releases/latest"] = json.dumps({"tag_name": "v99.1.0", "assets": []}).encode()
        with self.assertRaisesRegex(update_pins.PinError, "no asset"):
            self.update("duckdb", answers)


class Publishes:
    def __init__(self):
        self.updates = []

    def publish(self, update):
        self.updates.append(update)
        return f"{update.name}: opened"


class Runs(Repo):
    def test_nothing_behind_opens_no_pull_request_and_needs_no_token(self):
        code, out, _ = self.run_main(self.unchanged(), [])
        self.assertEqual(0, code)
        self.assertEqual("duckdb: current\npolyglot: current\ngvisor: current\n", out)

    def test_a_bad_checksum_writes_nothing_and_the_other_pins_still_go(self):
        answers = self.unchanged() | self.duckdb("99.1.0", wrong_checksum=True) | self.gvisor("20991231")
        before, publisher = self.files(), Publishes()
        code, _, err = self.run_main(answers, [], publisher=publisher)
        self.assertEqual(1, code)
        self.assertIn("duckdb: not updated", err)
        self.assertEqual(["gvisor"], [u.name for u in publisher.updates])
        self.assertEqual(before, self.files())

    def test_a_dry_run_shows_the_change_and_writes_and_opens_nothing(self):
        before, publisher = self.files(), Publishes()
        code, out, _ = self.run_main(self.unchanged() | self.polyglot("99.0.1"), ["--dry-run"], publisher=publisher)
        self.assertEqual(0, code)
        self.assertIn("+VERSION=99.0.1", out)
        self.assertEqual([], publisher.updates)
        self.assertEqual(before, self.files())

    def test_a_pin_behind_without_the_token_fails_and_names_it(self):
        code, _, err = self.run_main(self.unchanged() | self.gvisor("20991231"), ["--repo", "a/b"])
        self.assertEqual(1, code)
        self.assertIn(update_pins.TOKEN, err)


class Publishing(Repo):
    """Against a real git repository whose origin is a folder, with GitHub's API recorded."""

    def git(self, *args, cwd=None):
        return subprocess.run(["git", "-C", cwd or self.root, "-c", "user.name=t", "-c", "user.email=t@example.invalid", *args], check=True,
                              capture_output=True, text=True).stdout.strip()

    def setUp(self):
        super().setUp()
        origin = tempfile.mkdtemp()
        self.addCleanup(shutil.rmtree, origin, ignore_errors=True)
        self.git("init", "-q", "--bare", origin)
        self.git("init", "-q")
        self.git("add", "-A")
        self.git("commit", "-qm", "start")
        self.git("remote", "add", "origin", origin)
        self.origin, self.open, self.posted = origin, [], []
        self.publisher = update_pins.Publisher(self.root, "a/b", "token", request=self.request)

    def request(self, method, path, body=None):
        if method == "GET":
            return [{"head": {"ref": branch}} for branch in self.open]
        self.posted.append(body)
        return {"html_url": "https://example.invalid/pull/1"}

    def update(self):
        return update_pins.Update("duckdb", "DuckDB", "1.0.0", "2.0.0", {update_pins.DUCKDB_PIN: "VERSION=2.0.0\n"})

    def test_an_update_is_committed_on_its_branch_and_opened_into_dev(self):
        start = self.git("rev-parse", "HEAD")
        said = self.publisher.publish(self.update())
        self.assertIn("opened", said)
        self.assertEqual("VERSION=2.0.0", self.git("show", f"pins/duckdb-2.0.0:{update_pins.DUCKDB_PIN}", cwd=self.origin))
        self.assertEqual([("pins/duckdb-2.0.0", "dev")], [(p["head"], p["base"]) for p in self.posted])
        self.assertEqual(start, self.git("rev-parse", "HEAD"))
        self.assertEqual("", self.git("status", "--porcelain"))

    def test_an_open_pull_request_of_the_pin_or_a_branch_of_the_release_is_left_alone(self):
        self.open = ["pins/duckdb-1.9.0"]
        self.assertIn("already open", self.publisher.publish(self.update()))
        self.open = []
        self.git("push", "-q", "origin", "HEAD:refs/heads/pins/duckdb-2.0.0")
        self.assertIn("already exists", self.publisher.publish(self.update()))
        self.assertEqual([], self.posted)


class Token(unittest.TestCase):
    def test_the_github_token_is_sent_to_the_api_alone_and_never_on_a_redirect(self):
        seen = []

        def opener(request, timeout):
            seen.append(request)
            return io.BytesIO(b"")

        real, update_pins.urllib.request.urlopen = update_pins.urllib.request.urlopen, opener
        self.addCleanup(setattr, update_pins.urllib.request, "urlopen", real)
        web = update_pins.Web("secret")
        web.open(update_pins.API + "repos/a/b")
        web.open("https://github.com/a/b/releases/download/v1/x")
        self.assertEqual({"Authorization": "Bearer secret"}, seen[0].unredirected_hdrs)
        self.assertNotIn("Authorization", seen[0].headers)
        self.assertEqual({}, seen[1].unredirected_hdrs)


if __name__ == "__main__":
    unittest.main()
