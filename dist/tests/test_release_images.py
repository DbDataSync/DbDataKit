"""The images of a suite release (dist/release_images.py): images.json lists each image by its digest, and the sandbox launcher's runtimes file
names the released runtime image."""
import json
import pathlib
import subprocess
import sys
import tempfile
import unittest

DIST = pathlib.Path(__file__).resolve().parent.parent
REPO_ROOT = DIST.parent
SCRIPT = DIST / "release_images.py"
COMMIT = "0123456789abcdef0123456789abcdef01234567"


def ref(name, digit="a"):
    return f"ghcr.io/example/dbdatakit-{name}@sha256:{digit * 64}"


STATE = ref("state", "c")
EVERY = {"console": ref("console"), "gateway": ref("gateway"), "runner": ref("runner"), "workspace": ref("workspace"), "runtime": ref("runtime"),
         "egress": ref("egress"), "state": STATE, "host": ref("host")}


def run(*args):
    return subprocess.run([sys.executable, "-I", str(SCRIPT), *args], capture_output=True, text=True)


class WriteTests(unittest.TestCase):
    def setUp(self):
        self.tmp = pathlib.Path(tempfile.mkdtemp())
        self.addCleanup(lambda: __import__("shutil").rmtree(self.tmp, ignore_errors=True))

    def write(self, images, version="2026.12.13.1415"):
        out = self.tmp / "images.json"
        return out, run("write", "--version", version, "--commit", COMMIT, "--out", str(out), *(f"{k}={v}" for k, v in images.items()))

    def test_every_image_is_listed_by_its_digest(self):
        images = dict(EVERY, **{"gateway-export": ref("gateway", "b")})
        out, r = self.write(images)
        self.assertEqual(0, r.returncode, r.stderr)
        document = json.loads(out.read_text(encoding="utf-8"))
        self.assertEqual({"schema": "dbdatakit-release-images/3", "version": "2026.12.13.1415", "commit": COMMIT, "images": images}, document)
        r = run("check", str(out))
        self.assertEqual(0, r.returncode, r.stderr)
        self.assertIn(ref("runtime"), r.stdout)
        self.assertIn(STATE, r.stdout)

    def test_a_beta_and_a_snapshot_version_are_release_versions(self):
        for version in ("2026.12.13.1415-beta", "2026.12.13.1415-snapshot.g0123456"):
            with self.subTest(version=version):
                _, r = self.write(EVERY, version)
                self.assertEqual(0, r.returncode, r.stderr)

    def test_an_image_in_another_registry_than_the_console_s_is_refused(self):
        _, r = self.write(dict(EVERY, state="docker.io/library/postgres@sha256:" + "c" * 64))
        self.assertNotEqual(0, r.returncode)
        self.assertIn("`images.state` is in docker.io/library, and every image of a release is in ghcr.io/example", r.stderr)

    def test_an_image_named_by_a_tag_is_refused(self):
        _, r = self.write(dict(EVERY, runner="ghcr.io/example/dbdatakit-runner:2026.12.13.1415"))
        self.assertNotEqual(0, r.returncode)
        self.assertIn("`images.runner`", r.stderr)
        self.assertIn("not an image named by its digest", r.stderr)

    def test_a_missing_image_is_refused(self):
        images = dict(EVERY)
        del images["runtime"]
        out, r = self.write(images)
        self.assertNotEqual(0, r.returncode)
        self.assertIn("`images` has no `runtime`", r.stderr)
        self.assertFalse(out.exists())

    def test_a_release_without_the_state_database_s_image_is_refused(self):
        images = dict(EVERY)
        del images["state"]
        out, r = self.write(images)
        self.assertNotEqual(0, r.returncode)
        self.assertIn("`images` has no `state`", r.stderr)
        self.assertFalse(out.exists())

    def test_a_release_without_the_host_s_image_is_refused(self):
        images = dict(EVERY)
        del images["host"]
        out, r = self.write(images)
        self.assertNotEqual(0, r.returncode)
        self.assertIn("`images` has no `host`", r.stderr)
        self.assertFalse(out.exists())

    def test_an_unknown_image_is_refused(self):
        _, r = self.write(dict(EVERY, store=ref("store")))
        self.assertNotEqual(0, r.returncode)
        self.assertIn("`images` names `store`", r.stderr)

    def test_subjects_lists_each_image_by_its_digest_for_the_release_s_attestation(self):
        out, r = self.write(EVERY)
        self.assertEqual(0, r.returncode, r.stderr)
        r = run("subjects", str(out))
        self.assertEqual(0, r.returncode, r.stderr)
        self.assertEqual(sorted(f"{image.split('@sha256:')[1]}  {image.split('@')[0]}" for image in EVERY.values()), sorted(r.stdout.splitlines()))

    def test_check_names_the_file_and_what_is_wrong(self):
        path = self.tmp / "images.json"
        path.write_text(json.dumps({"schema": "dbdatakit-release-images/2", "version": "2026.12.13.1415", "commit": COMMIT, "images": EVERY}), encoding="utf-8")
        r = run("check", str(path))
        self.assertNotEqual(0, r.returncode)
        self.assertIn(str(path), r.stderr)
        self.assertIn("`schema` is 'dbdatakit-release-images/2', and this file must be 'dbdatakit-release-images/3'", r.stderr)

    def test_a_file_under_the_schema_name_release_images_3_is_refused_naming_the_file_and_the_new_name(self):
        path = self.tmp / "images.json"
        path.write_text(json.dumps({"schema": "release-images/3", "version": "2026.12.13.1415", "commit": COMMIT, "images": EVERY}), encoding="utf-8")
        r = run("check", str(path))
        self.assertNotEqual(0, r.returncode)
        self.assertIn(str(path), r.stderr)
        self.assertIn("`schema` is 'release-images/3', and this file must be 'dbdatakit-release-images/3'", r.stderr)


class PinRuntimeTests(unittest.TestCase):
    def setUp(self):
        self.tmp = pathlib.Path(tempfile.mkdtemp())
        self.addCleanup(lambda: __import__("shutil").rmtree(self.tmp, ignore_errors=True))

    def pin(self, shipped, image=ref("runtime")):
        path = self.tmp / shipped
        path.write_text((REPO_ROOT / "DbDataSandbox/src/DbDataSandbox" / shipped).read_text(encoding="utf-8"), encoding="utf-8")
        return path, run("pin-runtime", "--file", str(path), "--image", image)

    def test_the_linux_file_names_the_released_image_in_place_of_the_one_it_named(self):
        path, r = self.pin("runtimes.yaml")
        self.assertEqual(0, r.returncode, r.stderr)
        entries = [line for line in path.read_text(encoding="utf-8").splitlines() if line and not line.startswith("#")]
        self.assertEqual([f"dotnet: {ref('runtime')}"], entries)

    def test_the_windows_file_gets_the_released_image_and_keeps_its_comments(self):
        shipped = (REPO_ROOT / "DbDataSandbox/src/DbDataSandbox/runtimes.wslc.yaml").read_text(encoding="utf-8")
        path, r = self.pin("runtimes.wslc.yaml")
        self.assertEqual(0, r.returncode, r.stderr)
        text = path.read_text(encoding="utf-8")
        self.assertTrue(text.startswith(shipped.rstrip("\n")))
        self.assertTrue(text.endswith(f"\ndotnet: {ref('runtime')}\n"))

    def test_an_image_named_by_a_tag_is_refused_and_the_file_is_left_as_it_was(self):
        path, r = self.pin("runtimes.yaml", "ghcr.io/example/dbdatakit-runtime:latest")
        self.assertNotEqual(0, r.returncode)
        self.assertEqual((REPO_ROOT / "DbDataSandbox/src/DbDataSandbox/runtimes.yaml").read_text(encoding="utf-8"), path.read_text(encoding="utf-8"))


if __name__ == "__main__":
    unittest.main()
