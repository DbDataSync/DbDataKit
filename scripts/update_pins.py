#!/usr/bin/env python3
"""Moves the pinned vendor downloads to their vendors' newest releases, one pull request into `dev` for each pin that is behind.

The pins: duckdb.pin (DuckDB), polyglot.pin (polyglot-sql) and DbDataSandbox/src/DbDataSandbox/gvisor.pin (gVisor). For each the script asks the
vendor for its newest release and, when that is newer than the pin, downloads it, checks each archive against the vendor's own checksum, and
writes the new pin as the pin's own comment says to: for polyglot also the commit, PinnedCommit and the list gen-ast-types.sh makes. A download that
does not match, or a release that lacks a file the pin names, changes nothing for that pin and fails the run; the other pins still go on.

  python3 -I scripts/update_pins.py --dry-run [--pin duckdb|polyglot|gvisor ...]     show what would change; writes, pushes and opens nothing
  python3 -I scripts/update_pins.py --repo DbDataSync/DbDataKit                    open the pull requests

Without --dry-run it needs PIN_UPDATE_TOKEN, a token that may push branches and open pull requests: a pull request opened with a workflow's own
token starts no CI. A pull request comes from the branch `pins/<name>-<release>`. While a pull request of a pin is open, or when the branch of a
release already exists (its pull request was closed), that pin is left alone. No branch is ever forced. GITHUB_TOKEN, when set, is used to read
GitHub's API.

Standard library only. Design: docs/ci-lessons.md#keeping-the-pins-current
"""
import argparse
import base64
import difflib
import hashlib
import json
import os
import re
import shutil
import subprocess
import sys
import tarfile
import tempfile
import time
import urllib.error
import urllib.request

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from check_ci_failures import PIN_BRANCH  # noqa: E402  (the failures list knows these pull requests by their branch)

ROOT = os.path.abspath(os.path.join(os.path.dirname(os.path.abspath(__file__)), ".."))
DUCKDB_PIN = "duckdb.pin"
POLYGLOT_PIN = "polyglot.pin"
GVISOR_PIN = "DbDataSandbox/src/DbDataSandbox/gvisor.pin"
PINNED_COMMIT_CS = "Shared/src/DbDataKit.Sql.Polyglot/PolyglotNative.cs"
AST_SCRIPT = "DbDataBuild/scripts/gen-ast-types.sh"
AST_TYPES = "Shared/src/DbDataKit.Build.Sql/Ast/expression-types.txt"
API = "https://api.github.com/"
GVISOR_BUCKET = "https://storage.googleapis.com/storage/v1/b/gvisor/o?prefix=releases/release/&delimiter=/"
GVISOR_RELEASES = "https://storage.googleapis.com/gvisor/releases/release/"
# How many of gVisor's newest release folders are compared with `latest` before giving up.
GVISOR_CANDIDATES = 20
TOKEN = "PIN_UPDATE_TOKEN"
BASE_BRANCH = "dev"


class PinError(Exception):
    """The vendor's answer cannot be used; nothing is written for the pin."""


class Update:
    """The new content of the files a pin's move changes: {path from the repository root: text}."""

    def __init__(self, name, title, old, new, files):
        self.name, self.title, self.old, self.new, self.files = name, title, old, new, files


class Web:
    """Reading the vendors. The GitHub token goes to api.github.com alone, never on a redirect to where an asset is kept."""

    def __init__(self, token=None, attempts=4, wait=5):
        self.token, self.attempts, self.wait = token, attempts, wait

    def open(self, url):
        request = urllib.request.Request(url, headers={"User-Agent": "dbdatakit-update-pins"})
        if self.token and url.startswith(API):
            request.add_unredirected_header("Authorization", f"Bearer {self.token}")
        for attempt in range(1, self.attempts + 1):
            try:
                return urllib.request.urlopen(request, timeout=300)
            except urllib.error.HTTPError as error:
                if error.code < 500 and error.code != 429 or attempt == self.attempts:
                    raise PinError(f"{url} answered {error.code}") from error
            except OSError as error:
                if attempt == self.attempts:
                    raise PinError(f"cannot read {url}: {error}") from error
            time.sleep(self.wait * attempt)

    def get(self, url):
        with self.open(url) as response:
            return response.read()

    def download(self, url, path):
        with self.open(url) as response, open(path, "wb") as f:
            shutil.copyfileobj(response, f, 1 << 20)

    def json(self, url):
        return json.loads(self.get(url))


def read(root, path):
    with open(os.path.join(root, *path.split("/")), encoding="utf-8", newline="") as f:
        return f.read()


def pin_values(text):
    return dict(line.split("=", 1) for line in text.splitlines() if "=" in line and not line.startswith("#"))


def set_values(text, values):
    """The pin with those KEY=value lines replaced; every comment and every other line stays. A key the pin lacks is an error."""
    lines = text.split("\n")
    left = dict(values)
    for i, line in enumerate(lines):
        key = line.split("=", 1)[0]
        if not line.startswith("#") and "=" in line and key in left:
            lines[i] = f"{key}={left.pop(key)}"
    if left:
        raise PinError(f"the pin has no line for {', '.join(sorted(left))}")
    return "\n".join(lines)


def version(text):
    """A release name as numbers, to compare: `v2.0.1` and `20261116.0` alike."""
    if not re.fullmatch(r"v?\d+(\.\d+)*", text):
        raise PinError(f"'{text}' is not a release number")
    return tuple(int(part) for part in text.lstrip("v").split("."))


def digest(path, algorithm):
    h = hashlib.new(algorithm)
    with open(path, "rb") as f:
        for block in iter(lambda: f.read(1 << 20), b""):
            h.update(block)
    return h.hexdigest()


def fetch_checked(web, url, path, want, algorithm="sha256"):
    web.download(url, path)
    got = digest(path, algorithm)
    if got != want.lower():
        raise PinError(f"{url} has the {algorithm} {got}, not the {want} its vendor publishes")


def member_digest(archive, name, algorithm):
    """The hash of one regular file of an archive, read without unpacking it."""
    with tarfile.open(archive) as tar:
        for member in tar:
            if member.isfile() and member.name.removeprefix("./") == name:
                h = hashlib.new(algorithm)
                source = tar.extractfile(member)
                for block in iter(lambda: source.read(1 << 20), b""):
                    h.update(block)
                return h.hexdigest()
    raise PinError(f"{os.path.basename(archive)} holds no file {name}")


def latest_release(web, repository, pinned):
    """(release, its version) of the repository's newest release, or None when it is not newer than the pinned version."""
    release = web.json(f"{API}repos/{repository}/releases/latest")
    tag = release["tag_name"]
    return None if version(tag) <= version(pinned) else (release, tag.lstrip("v"))


def assets(release):
    return {asset["name"]: asset for asset in release["assets"]}


def check_duckdb(root, web, work):
    """duckdb.pin: the release's asset digest is DuckDB's checksum of each archive; the library inside gets its own hash."""
    text = read(root, DUCKDB_PIN)
    pin = pin_values(text)
    found = latest_release(web, "duckdb/duckdb", pin["VERSION"])
    if found is None:
        return None
    release, new = found
    base = f"https://github.com/duckdb/duckdb/releases/download/{release['tag_name']}"
    values = {"VERSION": new, "BASE": base}
    published = assets(release)
    for key in [k for k in pin if k.startswith("ARCHIVE_") and not k.startswith("ARCHIVE_SHA256_")]:
        rid, name = key.removeprefix("ARCHIVE_"), pin[key]
        asset = published.get(name)
        if asset is None or not str(asset.get("digest") or "").startswith("sha256:"):
            raise PinError(f"DuckDB {new} has no asset {name} with a sha256 digest")
        sha = asset["digest"].removeprefix("sha256:")
        path = os.path.join(work, name)
        fetch_checked(web, f"{base}/{name}", path, sha)
        values[f"ARCHIVE_SHA256_{rid}"] = sha
        values[f"LIB_SHA256_{rid}"] = member_digest(path, pin[f"LIB_{rid}"], "sha256")
        os.remove(path)
    return Update("duckdb", "DuckDB", pin["VERSION"], new, {DUCKDB_PIN: set_values(text, values)})


def check_polyglot(root, web, work):
    """polyglot.pin: the hashes are the release's checksums.sha256; the commit is the tag's."""
    text = read(root, POLYGLOT_PIN)
    pin = pin_values(text)
    found = latest_release(web, "tobilg/polyglot", pin["VERSION"])
    if found is None:
        return None
    release, new = found
    published = assets(release)

    def asset_url(name):
        if name not in published:
            raise PinError(f"polyglot {new} has no asset {name}")
        return published[name]["browser_download_url"]

    checksums = {}
    for line in web.get(asset_url("checksums.sha256")).decode().splitlines():
        parts = line.split()
        if len(parts) == 2:
            checksums[os.path.basename(parts[1].lstrip("*"))] = parts[0]
    values = {"VERSION": new}
    for key, name in (("SHA256_linux_x86_64", "polyglot-sql-ffi-linux-x86_64.tar.gz"),
                      ("SHA256_windows_x86_64", "polyglot-sql-ffi-windows-x86_64.zip")):
        if name not in checksums:
            raise PinError(f"polyglot {new}'s checksums.sha256 does not name {name}")
        path = os.path.join(work, name)
        fetch_checked(web, asset_url(name), path, checksums[name])
        os.remove(path)
        values[key] = checksums[name]
    commit = web.json(f"{API}repos/tobilg/polyglot/commits/{release['tag_name']}")["sha"]
    if not re.fullmatch(r"[0-9a-f]{40}", commit):
        raise PinError(f"the commit of polyglot {new} is not a commit id: {commit}")
    values["COMMIT"] = commit
    new_pin = set_values(text, values)

    source = read(root, PINNED_COMMIT_CS)
    changed, count = re.subn(r'(const string PinnedCommit = ")[0-9a-f]{40}(")', rf"\g<1>{commit}\g<2>", source)
    if count != 1:
        raise PinError(f"{PINNED_COMMIT_CS} has no one line 'const string PinnedCommit = \"...\"'")
    types = generate_ast_types(root, web, work, commit, new_pin)
    return Update("polyglot", "polyglot-sql", pin["VERSION"], new, {POLYGLOT_PIN: new_pin, PINNED_COMMIT_CS: changed, AST_TYPES: types})


def generate_ast_types(root, web, work, commit, new_pin):
    """expression-types.txt as gen-ast-types.sh writes it for the new commit, run in a copy of the repository's folders it reads and writes."""
    tree = os.path.join(work, "tree")
    for path, content in ((AST_SCRIPT, read(root, AST_SCRIPT)), (POLYGLOT_PIN, new_pin), (AST_TYPES, "")):
        full = os.path.join(tree, *path.split("/"))
        os.makedirs(os.path.dirname(full), exist_ok=True)
        with open(full, "w", encoding="utf-8", newline="") as f:
            f.write(content)
    checkout = os.path.join(work, "polyglot")
    source = os.path.join(checkout, "crates", "polyglot-sql", "src", "expressions.rs")
    os.makedirs(os.path.dirname(source), exist_ok=True)
    web.download(f"https://raw.githubusercontent.com/tobilg/polyglot/{commit}/crates/polyglot-sql/src/expressions.rs", source)
    done = subprocess.run(["bash", os.path.join(tree, *AST_SCRIPT.split("/")), checkout], capture_output=True, text=True)
    if done.returncode != 0:
        raise PinError(f"gen-ast-types.sh failed: {done.stderr.strip()}")
    types = read(tree, AST_TYPES)
    if not [line for line in types.splitlines() if line and not line.startswith("#")]:
        raise PinError("gen-ast-types.sh found no expression variant in the new expressions.rs")
    return types


def gvisor_newest(web, archives, latest):
    """The name of the release folder `latest` is a copy of: each arch's sha512 of one of the newest dated folders equals latest's. The folder
    named by the date alone is preferred, as the pin has had it."""
    prefixes, token = [], None
    while True:
        page = web.json(GVISOR_BUCKET + (f"&pageToken={token}" if token else ""))
        prefixes += page.get("prefixes", [])
        token = page.get("nextPageToken")
        if not token:
            break
    names = [p.rstrip("/").rsplit("/", 1)[-1] for p in prefixes]
    names = sorted((n for n in names if re.fullmatch(r"\d{8}(\.\d+)?", n)), key=version, reverse=True)

    def is_latest(name):
        try:
            return all(published_sha512(web, f"{GVISOR_RELEASES}{name}/{arch}/{archives[arch]}") == latest[arch] for arch in archives)
        except PinError:
            return False   # a folder without this architecture's archive is not the one

    found = [name for name in names[:GVISOR_CANDIDATES] if is_latest(name)]
    if not found:
        raise PinError(f"none of gVisor's newest {GVISOR_CANDIDATES} release folders holds the archive of 'latest'")
    return next((name for name in found if "." not in name), found[0])


def published_sha512(web, url):
    """The hash of the release's own .sha512 file beside an archive."""
    words = web.get(url + ".sha512").decode().split()
    if not words or not re.fullmatch(r"[0-9a-f]{128}", words[0]):
        raise PinError(f"{url}.sha512 holds no sha512")
    return words[0]


def check_gvisor(root, web, work):
    """gvisor.pin: each architecture's archive against its .sha512 file, and a sha512 of each file Docker runs gVisor with."""
    text = read(root, GVISOR_PIN)
    pin = pin_values(text)
    archives = {key.removesuffix(".url"): pin[key].rsplit("/", 1)[-1] for key in pin if key.endswith(".url")}
    latest = {arch: published_sha512(web, f"{GVISOR_RELEASES}latest/{arch}/{name}") for arch, name in archives.items()}
    if all(latest[arch] == pin[f"{arch}.sha512"] for arch in archives):
        return None
    new = gvisor_newest(web, archives, latest)
    if version(new) <= version(pin["release"]):
        return None
    values, files = {"release": new}, {}
    for arch, name in archives.items():
        url = f"{GVISOR_RELEASES}{new}/{arch}/{name}"
        path = os.path.join(work, name)
        fetch_checked(web, url, path, latest[arch], "sha512")
        values[f"{arch}.url"], values[f"{arch}.sha512"] = url, latest[arch]
        files[arch] = gvisor_files(path)
        os.remove(path)
    lines = set_values(text, values).split("\n")
    for arch, hashes in files.items():
        prefix = f"{arch}.file."
        old = [i for i, line in enumerate(lines) if line.startswith(prefix)]
        if not old:
            raise PinError(f"gvisor.pin has no {prefix}<path> line for {arch}")
        lines[old[0]:old[-1] + 1] = [f"{prefix}{path}={sha}" for path, sha in hashes]
    return Update("gvisor", "gVisor", pin["release"], new, {GVISOR_PIN: "\n".join(lines)})


def gvisor_files(archive):
    """[(path, sha512)] of runsc and the helpers in gvisor-bin/, which is what Docker runs gVisor with."""
    with tarfile.open(archive) as tar:
        names = sorted(m.name.removeprefix("./") for m in tar if m.isfile())
    names = [n for n in names if n == "runsc" or n.startswith("gvisor-bin/")]
    if "runsc" not in names:
        raise PinError(f"{os.path.basename(archive)} holds no runsc")
    names.remove("runsc")
    return [(name, member_digest(archive, name, "sha512")) for name in ["runsc", *names]]


CHECKS = {"duckdb": check_duckdb, "polyglot": check_polyglot, "gvisor": check_gvisor}


def diff(root, update):
    out = []
    for path, text in update.files.items():
        out += difflib.unified_diff(read(root, path).splitlines(), text.splitlines(), f"a/{path}", f"b/{path}", lineterm="")
    return "\n".join(out)


def branch_of(update):
    return f"{PIN_BRANCH}{update.name}-{update.new}"


def pull_request_text(update):
    title = f"Pins: {update.title} {update.new}"
    body = (f"{update.title} {update.old} -> {update.new}, written by scripts/update_pins.py from the vendor's release, each download checked "
            f"against the vendor's own checksum.\n\nFiles: {', '.join(update.files)}.\n\nIf CI fails, the failure goes in docs/ci-failures.md and "
            "a worker fixes it from this branch.")
    return title, body


class Publisher:
    """Commits an update on its own branch and opens the pull request into `dev`, with the token that starts CI."""

    def __init__(self, root, repository, token, request=None, run=None):
        self.root, self.repository, self.token = root, repository, token
        self.request = request or self.api
        self.run = run or self.git

    def api(self, method, path, body=None):
        request = urllib.request.Request(f"{API}repos/{self.repository}/{path}", method=method,
                                         data=None if body is None else json.dumps(body).encode(),
                                         headers={"Accept": "application/vnd.github+json", "User-Agent": "dbdatakit-update-pins"})
        request.add_unredirected_header("Authorization", f"Bearer {self.token}")
        try:
            with urllib.request.urlopen(request, timeout=60) as response:
                return json.loads(response.read())
        except urllib.error.HTTPError as error:
            raise PinError(f"GitHub answered {error.code} to {method} {path}: {error.read().decode(errors='replace')[:400]}") from error

    def git(self, *args):
        # the token reaches git as configuration in its environment, so it is in no argument list and no file
        basic = base64.b64encode(f"x-access-token:{self.token}".encode()).decode()
        env = dict(os.environ, GIT_CONFIG_COUNT="1", GIT_CONFIG_KEY_0="http.https://github.com/.extraheader",
                   GIT_CONFIG_VALUE_0=f"AUTHORIZATION: basic {basic}")
        done = subprocess.run(["git", "-C", self.root, *args], env=env, capture_output=True, text=True)
        if done.returncode != 0:
            raise PinError(f"git {args[0]} failed: {done.stderr.strip()}")
        return done.stdout.strip()

    def open_branches(self):
        """The head branches of the open pull requests into dev."""
        found, page = [], 1
        while True:
            items = self.request("GET", f"pulls?state=open&base={BASE_BRANCH}&per_page=100&page={page}")
            found += [item["head"]["ref"] for item in items]
            if len(items) < 100:
                return found
            page += 1

    def publish(self, update):
        """What happened, as one line."""
        waiting = [b for b in self.open_branches() if b.startswith(f"{PIN_BRANCH}{update.name}-")]
        if waiting:
            return f"{update.name}: a pull request is already open ({waiting[0]}); left alone"
        branch = branch_of(update)
        if self.run("ls-remote", "origin", f"refs/heads/{branch}"):
            return f"{update.name}: the branch {branch} already exists and has no open pull request; left alone"
        title, body = pull_request_text(update)
        start = self.run("rev-parse", "HEAD")
        self.run("checkout", "-q", "-b", branch)
        try:
            for path, text in update.files.items():
                with open(os.path.join(self.root, *path.split("/")), "w", encoding="utf-8", newline="") as f:
                    f.write(text)
            self.run("add", *update.files)
            self.run("-c", "user.name=github-actions[bot]", "-c", "user.email=41898282+github-actions[bot]@users.noreply.github.com",
                     "commit", "-q", "-m", title)
            self.run("push", "origin", f"HEAD:refs/heads/{branch}")
        finally:
            self.run("checkout", "-q", "--force", "--detach", start)
        opened = self.request("POST", "pulls", {"title": title, "head": branch, "base": BASE_BRANCH, "body": body})
        return f"{update.name}: opened {opened['html_url']}"


def main(argv=None, root=ROOT, web=None, publisher=None, environ=os.environ):
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("--pin", action="append", choices=sorted(CHECKS), help="check only this pin (repeat for more); default all")
    parser.add_argument("--dry-run", action="store_true", help="show what would change; write, push and open nothing")
    parser.add_argument("--repo", default=environ.get("GITHUB_REPOSITORY", ""), help="owner/name")
    args = parser.parse_args(argv)
    web = web or Web(environ.get("GITHUB_TOKEN") or environ.get(TOKEN))
    updates, failed = [], False
    for name in args.pin or list(CHECKS):
        with tempfile.TemporaryDirectory() as work:
            try:
                update = CHECKS[name](root, web, work)
            except (PinError, OSError, KeyError, ValueError, tarfile.TarError) as error:
                print(f"{name}: not updated: {error!r}", file=sys.stderr)
                failed = True
                continue
        if update is None:
            print(f"{name}: current")
        else:
            print(f"{name}: {update.old} -> {update.new}")
            updates.append(update)
    if args.dry_run:
        for update in updates:
            print(diff(root, update))
        return 1 if failed else 0
    if not updates:
        return 1 if failed else 0
    if publisher is None:
        token = environ.get(TOKEN)
        if not token or not args.repo:
            print(f"A pin is behind, and the pull request needs --repo and the secret {TOKEN}: a token that may push branches and open pull "
                  "requests (docs/ci-lessons.md, \"Keeping the pins current\").", file=sys.stderr)
            return 1
        publisher = Publisher(root, args.repo, token)
    for update in updates:
        try:
            print(publisher.publish(update))
        except PinError as error:
            print(f"{update.name}: the pull request was not opened: {error}", file=sys.stderr)
            failed = True
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main())
