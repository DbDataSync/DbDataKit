"""scripts/dev-instance.sh prepare, run in a small copy of the repository's layout with fake builds: each step runs once, then only when an input changed."""
import os
import re
import shutil
import stat
import subprocess
import tempfile
import time
import unittest
from pathlib import Path

from gitenv import clean_env, run_git

ROOT = Path(__file__).resolve().parents[2]
SCRIPT = ROOT / "scripts" / "dev-instance.sh"

SERVICES = {
    "console": ("DbDataKit/src/DbDataKit.Server", "dbdatakit"),
    "workspace": ("DbDataWorkspace/src/DbDataWorkspace.Server", "dbdataworkspace"),
    "runner": ("DbDataRunner/src/DbDataRunner.Server", "dbdatarunner"),
    "gateway": ("DbDataGateway/src/DbDataGateway.Server", "dbdatagateway"),
}

# Each fake writes one line to the log and makes the output the real tool would.
FAKE_SLOT = """#!/usr/bin/env bash
echo "slot pool=${DBDATAKIT_BUILD_POOL:-} $(basename "$1")" >> "$FAKE_LOG"
exec "$@"
"""
FAKE_WEB_INSTALL = """#!/usr/bin/env bash
set -e
echo "web-install" >> "$FAKE_LOG"
mkdir -p "$(dirname "$0")/../Shared/web/node_modules"
"""
FAKE_FETCH_DUCKDB = """#!/usr/bin/env bash
set -e
echo "fetch-duckdb" >> "$FAKE_LOG"
mkdir -p "$(dirname "$0")/../.duckdb/linux-x64"
"""
FAKE_NPM = """#!/usr/bin/env bash
set -e
echo "npm $* in $(basename "$PWD")" >> "$FAKE_LOG"
[ -n "${FAKE_FAIL_NPM:-}" ] && exit 3
mkdir -p console/dist && echo built > console/dist/index.html
"""
FAKE_DOTNET = """#!/usr/bin/env bash
set -e
project="$2"
name="$(sed -n 's:.*<AssemblyName>\\(.*\\)</AssemblyName>.*:\\1:p' "$project")"
echo "dotnet $1 $name $* reuse=${MSBUILDDISABLENODEREUSE:-} skipjdbc=${DBDATAKIT_TEST_SKIP_JDBC:-}" >> "$FAKE_LOG"
mkdir -p "$(dirname "$project")/bin/Debug/net10.0"
echo built > "$(dirname "$project")/bin/Debug/net10.0/$name.dll"
"""


def write(path: Path, text: str, executable: bool = False) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(text, encoding="utf-8")
    if executable:
        path.chmod(path.stat().st_mode | stat.S_IXUSR | stat.S_IXGRP | stat.S_IXOTH)


@unittest.skipUnless(shutil.which("bash") and shutil.which("git") and shutil.which("flock"), "bash, git and flock are needed")
class Prepare(unittest.TestCase):
    def setUp(self):
        self.work = Path(tempfile.mkdtemp())
        self.addCleanup(shutil.rmtree, self.work, True)
        self.repo = self.work / "repo"
        self.log = self.work / "log"
        bin_dir = self.work / "bin"
        write(self.repo / "scripts" / "dev-instance.sh", SCRIPT.read_text(encoding="utf-8"), executable=True)
        write(self.repo / "scripts" / "build-slot.sh", FAKE_SLOT, executable=True)
        write(self.repo / "scripts" / "web-install.sh", FAKE_WEB_INSTALL, executable=True)
        write(self.repo / "scripts" / "fetch-duckdb.sh", FAKE_FETCH_DUCKDB, executable=True)
        write(bin_dir / "npm", FAKE_NPM, executable=True)
        write(bin_dir / "dotnet", FAKE_DOTNET, executable=True)
        write(self.repo / ".gitignore", "bin/\nobj/\nnode_modules/\ndist/\n.dev/\n.duckdb/\n")
        for name in ("Directory.Build.props", "Directory.Packages.props", "global.json", "chromium.pin", "duckdb.pin"):
            write(self.repo / name, name + "\n")
        write(self.repo / "Shared" / "web" / "package.json", "{}\n")
        write(self.repo / "Shared" / "web" / "package-lock.json", "{}\n")
        write(self.repo / "Shared" / "web" / "console" / "package.json", "{}\n")
        write(self.repo / "Shared" / "web" / "console" / "src" / "main.ts", "export {}\n")
        write(self.repo / "Shared" / "src" / "DbDataKit.Web" / "Web.cs", "class Web {}\n")
        for project, assembly in SERVICES.values():
            product = project.split("/")[0]
            write(self.repo / product / "Directory.Build.props", "<Project />\n")
            write(self.repo / project / (Path(project).name + ".csproj"), f"<Project><AssemblyName>{assembly}</AssemblyName></Project>\n")
            write(self.repo / project / "Program.cs", "class Program {}\n")
        run_git(self.repo, "init", "-q")
        run_git(self.repo, "add", "-A")
        self.env = clean_env({"PATH": f"{bin_dir}{os.pathsep}{os.environ['PATH']}", "FAKE_LOG": str(self.log)})

    def prepare(self, *args, env=None):
        """Runs prepare; the result and the steps it ran (the lines of the fake log), and empties the log."""
        result = subprocess.run(["bash", str(self.repo / "scripts" / "dev-instance.sh"), "prepare", *args], capture_output=True, text=True,
                                env=env or self.env, timeout=120)
        ran = self.log.read_text(encoding="utf-8").splitlines() if self.log.exists() else []
        self.log.unlink(missing_ok=True)
        return result, ran

    def built(self, ran):
        return sorted(line.split()[2] for line in ran if line.startswith("dotnet "))

    def touch(self, rel):
        path = self.repo / rel
        time.sleep(0.01)
        os.utime(path, None)

    def test_the_first_prepare_runs_every_step_through_a_build_slot_and_the_second_runs_nothing(self):
        result, ran = self.prepare()
        self.assertEqual(0, result.returncode, result.stderr)
        self.assertIn("web-install", ran)
        self.assertTrue(any(line.startswith("npm run build -w @dbdatakit/console in web") for line in ran), ran)
        self.assertEqual(["dbdatagateway", "dbdatakit", "dbdatarunner", "dbdataworkspace"], self.built(ran))
        self.assertLess(ran.index("fetch-duckdb"), next(i for i, line in enumerate(ran) if line.startswith("dotnet build dbdatagateway")))
        slots = [line for line in ran if line.startswith("slot ")]
        self.assertEqual(["slot pool=node web-install.sh", "slot pool=node npm"] + ["slot pool= dotnet"] * 4, slots)
        for line in ran:
            if line.startswith("dotnet "):
                self.assertIn("-p:UseSharedCompilation=false", line)
                self.assertIn("reuse=1 skipjdbc=true", line)

        result, ran = self.prepare()
        self.assertEqual(0, result.returncode, result.stderr)
        self.assertEqual([], ran)
        self.assertEqual("", result.stdout + result.stderr, "a prepare with nothing to do prints nothing")

    def test_a_changed_shared_library_rebuilds_the_four_services_and_not_the_web_app(self):
        self.prepare()
        self.touch("Shared/src/DbDataKit.Web/Web.cs")
        _, ran = self.prepare()
        self.assertEqual(["dbdatagateway", "dbdatakit", "dbdatarunner", "dbdataworkspace"], self.built(ran))
        self.assertNotIn("web-install", ran)
        self.assertFalse(any(line.startswith("npm") for line in ran), ran)

    def test_a_changed_duckdb_pin_fetches_the_engine_and_rebuilds_every_service(self):
        """duckdb.pin is one of the root pins libraries embed, so the four builds see it too."""
        self.prepare()
        self.touch("duckdb.pin")
        _, ran = self.prepare()
        self.assertIn("fetch-duckdb", ran)
        self.assertEqual(["dbdatagateway", "dbdatakit", "dbdatarunner", "dbdataworkspace"], self.built(ran))
        _, ran = self.prepare("workspace")
        self.assertEqual([], ran)

    def test_a_changed_product_file_rebuilds_that_service_only(self):
        self.prepare()
        self.touch("DbDataRunner/src/DbDataRunner.Server/Program.cs")
        _, ran = self.prepare()
        self.assertEqual(["dbdatarunner"], self.built(ran))
        self.touch("DbDataGateway/Directory.Build.props")
        _, ran = self.prepare()
        self.assertEqual(["dbdatagateway"], self.built(ran))

    def test_a_changed_web_source_rebuilds_the_web_app_and_a_changed_lock_file_installs_again(self):
        self.prepare()
        self.touch("Shared/web/console/src/main.ts")
        _, ran = self.prepare()
        self.assertEqual(1, len([line for line in ran if line.startswith("npm ")]), ran)
        self.assertNotIn("web-install", ran)
        self.assertEqual([], self.built(ran))
        self.touch("Shared/web/package-lock.json")
        _, ran = self.prepare()
        self.assertIn("web-install", ran)
        self.assertEqual(1, len([line for line in ran if line.startswith("npm ")]), ran)

    def test_a_deleted_or_added_input_runs_the_step_again(self):
        self.prepare()
        (self.repo / "DbDataWorkspace/src/DbDataWorkspace.Server/Program.cs").unlink()
        _, ran = self.prepare()
        self.assertEqual(["dbdataworkspace"], self.built(ran))
        write(self.repo / "DbDataWorkspace/src/DbDataWorkspace.Server/New.cs", "class New {}\n")
        _, ran = self.prepare()
        self.assertEqual(["dbdataworkspace"], self.built(ran))

    def test_outputs_and_ignored_files_are_not_inputs(self):
        self.prepare()
        write(self.repo / "DbDataKit/src/DbDataKit.Server/obj/generated.cs", "x\n")
        write(self.repo / "Shared/web/node_modules/.tmp/app.tsbuildinfo", "x\n")
        _, ran = self.prepare()
        self.assertEqual([], ran)

    def test_a_missing_output_builds_again(self):
        self.prepare()
        shutil.rmtree(self.repo / "DbDataKit/src/DbDataKit.Server/bin")
        shutil.rmtree(self.repo / "Shared/web/console/dist")
        _, ran = self.prepare()
        self.assertEqual(["dbdatakit"], self.built(ran))
        self.assertEqual(1, len([line for line in ran if line.startswith("npm ")]), ran)
        self.assertNotIn("web-install", ran)

    def test_named_services_build_only_those_and_the_console_brings_its_web_app(self):
        _, ran = self.prepare("workspace")
        self.assertEqual(["slot pool= dotnet", "dotnet build dbdataworkspace"], [" ".join(line.split()[:3]) for line in ran])
        _, ran = self.prepare("console")
        self.assertIn("web-install", ran)
        self.assertEqual(["dbdatakit"], self.built(ran))

    def test_a_failed_step_ends_its_service_the_others_build_and_it_runs_again_next_time(self):
        result, ran = self.prepare(env={**self.env, "FAKE_FAIL_NPM": "1"})
        self.assertEqual(1, result.returncode)
        self.assertIn("web-console failed (exit 3)", result.stderr)
        self.assertIn("prepare failed for: console", result.stderr)
        self.assertEqual(["dbdatagateway", "dbdatarunner", "dbdataworkspace"], self.built(ran), "the console's server is not built after its web app failed")
        _, ran = self.prepare()
        self.assertEqual(1, len([line for line in ran if line.startswith("npm ")]), ran)
        self.assertNotIn("web-install", ran)
        self.assertEqual(["dbdatakit"], self.built(ran))

    def test_an_unknown_service_or_command_prints_the_usage(self):
        for args in (["prepare", "store"], ["build"], []):
            with self.subTest(args):
                result = subprocess.run(["bash", str(self.repo / "scripts" / "dev-instance.sh"), *args], capture_output=True, text=True, env=self.env)
                self.assertEqual(2, result.returncode)
                self.assertIn("usage: scripts/dev-instance.sh prepare", result.stderr)


class TheServicesMatchTheRepository(unittest.TestCase):
    """The script names each service's project, program and output folder; they must be the repository's."""

    def test_each_service_project_builds_the_program_the_script_expects(self):
        text = SCRIPT.read_text(encoding="utf-8")
        tfm = re.search(r"<TargetFramework>([^<]+)</TargetFramework>", (ROOT / "Directory.Build.props").read_text(encoding="utf-8")).group(1)
        self.assertIn(f"TFM={tfm}", text)
        for service, (project, assembly) in SERVICES.items():
            with self.subTest(service):
                product = project.split("/")[0]
                self.assertRegex(text, rf'{service}\)\s+echo "{re.escape(project)} {assembly} {product}"')
                csproj = ROOT / project / (Path(project).name + ".csproj")
                self.assertIn(f"<AssemblyName>{assembly}</AssemblyName>", csproj.read_text(encoding="utf-8"))

    def test_a_service_references_only_its_own_product_and_shared(self):
        """The inputs of a service's build are its product's src and Shared/src; a reference outside them would leave changes unseen."""
        for service, (project, _) in SERVICES.items():
            with self.subTest(service):
                product = project.split("/")[0]
                seen, todo = set(), [ROOT / project / (Path(project).name + ".csproj")]
                while todo:
                    path = todo.pop().resolve()
                    if path in seen:
                        continue
                    seen.add(path)
                    rel = path.relative_to(ROOT).as_posix()
                    self.assertTrue(rel.startswith((f"{product}/src/", "Shared/src/")), f"{service} references {rel}")
                    text = path.read_text(encoding="utf-8")
                    for include in re.findall(r'<ProjectReference[^>]*Include="([^"$]+)"', text):
                        todo.append(path.parent / include.replace("\\", "/"))
                    for name in re.findall(r'<DbDataKitReference[^>]*Include="([^"]+)"', text):
                        todo.append(ROOT / "Shared" / "src" / f"DbDataKit.{name}" / f"DbDataKit.{name}.csproj")
                    for name in re.findall(r'Include="\$\(DbDataKitRoot\)src[\\/](DbDataKit\.[^\\/"]+)[\\/]', text):
                        todo.append(ROOT / "Shared" / "src" / name / f"{name}.csproj")


if __name__ == "__main__":
    unittest.main()
