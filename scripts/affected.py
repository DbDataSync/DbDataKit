#!/usr/bin/env python3
"""What a change can break: the .NET projects, web packages and CI suites a pull request runs.

The workflow `Pull request` (.github/workflows/pull-request.yml) runs this first. It reads the files the pull request changes and works out:

  - the .NET projects whose own files changed, and every project that references them, directly or through others, from the `.csproj` files of
    DbDataKit.slnx (`ProjectReference`, `DbDataKitReference`, and the `.props`/`.targets` files a project imports);
  - the web packages under Shared/web whose files changed, and every package that depends on them, from each `package.json`;
  - for each suite (a product's CI workflow), whether it runs and which of its legs: the .NET build and unit tests (`dotnet`), the jobs that start
    engines or build images (`engines`, `own`), the Windows legs (`windows`), the web tests and browser stories (`web`), the pin downloads (`pins`).

The rules, in the order they apply to one changed file:

  1. Planning, documentation and Markdown (scripts/ci_paths.py, PRODUCT_IGNORE) and the files in TIER1_ONLY select nothing: tier 1 (the repository
     checks) covers them. Two exceptions, which select .NET builds and unit tests only, never engine jobs or Windows legs: a file a test project
     says it reads (a `TestReadsDoc` item of its `.csproj`, which scripts/check_test_doc_reads.py requires) makes that project affected, and a
     file a project compiles into its assembly (an `EmbeddedResource` item) makes that project and every project that references it affected.
  2. A file in EVERYTHING (the root build settings, the shared CI actions, this script's workflow) selects every suite with every leg.
  3. A file in a project's folder, or one a project reads (an item it includes from outside its folder, an imported file, READS below), makes that
     project changed. A build file (Directory.Build.props, global.json, a solution filter, ...) makes every project under its folder changed.
  4. A file under Shared/web makes its package changed (the workspace's own files: every package).
  5. A file in PATH_RULES selects the suites the rule names.
  6. Any other file under a suite's folder selects that suite with every leg but Windows; any other file anywhere selects everything. A file this
     script cannot place is never skipped.

A suite runs when one of its folders holds an affected project, when it builds an affected project by path (Suite.builds), or when it tests an affected
web package. Its engine jobs and image builds run only when its own files changed (a project in its folders, not one it only references), or when the
test environment (testenv/) changed. Its Windows legs run only when the change is Windows-sensitive and reaches the suite: a file in WINDOWS, or a
changed line with a platform mark (PLATFORM_LINE), in a project the suite builds or tests (or one they reference), in the suite's own folder or
workflow, or in a file every job reads. A change that selects everything for another reason (a root build file, this script) runs no Windows leg
unless it is Windows-sensitive too. The label `ci:full` selects everything, Windows legs included. Only the suites that test a program that runs
on Windows itself have Windows legs (Suite.windows): the host service, its front and the VM keeper, the ODBC proxy, and the shared libraries they
use. The shared suite's Windows leg tests only those libraries (--windows-tests).

  python3 -I scripts/affected.py --base origin/dev [--head HEAD] [--labels ci:full] [--github-output]
  python3 -I scripts/affected.py --files Shared/src/DbDataKit.Connections.Http/HttpConnection.cs
  python3 -I scripts/affected.py --base origin/dev --write-slnf Shared/DbDataKit.Shared.slnx Shared/affected.slnf
  python3 -I scripts/affected.py --windows-tests Shared/part.slnf Shared/part.slnf

It prints the answer as JSON; with --github-output it also writes `suites` (JSON) and `tier2` to $GITHUB_OUTPUT and a table to $GITHUB_STEP_SUMMARY.
Standard library only. Design: docs/ci-lessons.md#which-changes-start-which-workflow
"""
import argparse
import json
import os
import posixpath
import re
import subprocess
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import ci_paths  # noqa: E402  (PRODUCT_IGNORE and the glob matcher)

SOLUTION = "DbDataKit.slnx"
WEB_ROOT = "Shared/web/"
LEGS = ("dotnet", "own", "engines", "windows", "web", "pins")


class Suite:
    """One CI workflow a pull request can call. `folders`: the projects (and other files) it owns. `builds`: projects of other folders its jobs
    build by path. `web`: the web packages whose tests it runs. `windows`: it has Windows legs."""

    def __init__(self, workflow, folders=(), builds=(), web=(), windows=False):
        self.workflow, self.folders, self.builds, self.web, self.windows = workflow, tuple(folders), tuple(builds), tuple(web), windows


# The projects of Sync's engine and drivers under Shared/src, each with its tests under Shared/tests (DbDataKit.Sync.<name>.Tests).
SYNC_ENGINE_PROJECTS = ("Engine", "State", "Tracking", "Planning", "Verification", "Drivers.MsSql", "Drivers.Postgres", "Drivers.MySql",
                        "Drivers.Oracle", "Drivers.DuckDb", "Drivers.ArrowFlightSql", "Drivers.Jdbc")

SUITES = {
    "repo": Suite("repo-checks.yml"),
    "shared": Suite("shared-ci.yml", folders=["Shared/", "DbDataSandbox/", "DbDataHost/"], windows=True),
    "build": Suite("dbdatabuild-ci.yml", folders=["DbDataBuild/"]),
    "gateway": Suite("dbdatagateway-ci.yml", folders=["DbDataGateway/"]),
    # the console's servers and browser jobs start the other products from their built output; its Windows legs are the host service's in the
    # keeper's VM on Hyper-V (vm-hyperv, windows-host-hyperv, windows-host-scoop)
    "console": Suite("dbdatakit-ci.yml", folders=["DbDataKit/"], windows=True,
                 builds=["DbDataGateway/src/DbDataGateway.Server/DbDataGateway.Server.csproj",
                         "DbDataSync/src/DbDataSync.Cli/DbDataSync.Cli.csproj",
                         "DbDataRunner/src/DbDataRunner.Server/DbDataRunner.Server.csproj",
                         "DbDataBuild/src/DbDataBuild.Cli/DbDataBuild.Cli.csproj",
                         "DbDataStore/src/DbDataStore.Server/DbDataStore.Server.csproj",
                         "DbDataWorkspace/src/DbDataWorkspace.Server/DbDataWorkspace.Server.csproj"],
                 web=["console", "visuals", "workspace", "sync-ui", "data-grid", "store-ui", "semantic-client", "view-app", "views-sdk", "views-editor",
                      "shell", "admin", "gateway", "runner", "app-store"]),
    "runner": Suite("dbdatarunner-ci.yml", folders=["DbDataRunner/"]),
    "store": Suite("dbdatastore-ci.yml", folders=["DbDataStore/"]),
    # Sync's engine and drivers are shared libraries; their tests need Sync's test engines, which only Sync's jobs start
    "sync": Suite("dbdatasync-ci.yml", folders=["DbDataSync/"] + [f"Shared/{kind}/DbDataKit.Sync.{name}{suffix}/"
                                                               for name in SYNC_ENGINE_PROJECTS
                                                               for kind, suffix in (("src", ""), ("tests", ".Tests"))]
                  + ["Shared/tests/DbDataKit.Sync.TestSupport/"], web=["shell", "admin"]),
    "workspace": Suite("dbdataworkspace-ci.yml", folders=["DbDataWorkspace/"]),
    # the ODBC proxy's Windows install joins a console built from the same commit
    "odbcproxy": Suite("dbdataodbcproxy-ci.yml", folders=["DbDataOdbcProxy/"], builds=["DbDataKit/src/DbDataKit.Server/DbDataKit.Server.csproj"], windows=True),
    # install.ps1 in Windows PowerShell 5.1 and PowerShell 7
    "dist": Suite("dist-ci.yml", windows=True),
}

# Changed files that only tier 1 checks (beside PRODUCT_IGNORE): the repository's own scripts and their tests, and the workflows that no pull request
# runs (releases, branch upkeep, the scheduled runs, the wslc check started by hand).
TIER1_ONLY = [
    "scripts/*.py",
    "scripts/tests/**",
    "scripts/*.txt",
    "scripts/build-slot.sh",
    "scripts/session-start.sh",
    "scripts/dev-instance.sh",
    ".github/workflows/*-release.yml",
    ".github/workflows/dist-republish.yml",
    ".github/workflows/delete-*.yml",
    ".github/workflows/backup-branch-cleanup.yml",
    ".github/workflows/planning-wip.yml",
    ".github/workflows/dbdatasync-benchmarks.yml",
    ".github/workflows/dbdatabuild-conformance-full.yml",
    ".github/workflows/connection-conformance.yml",
    ".github/workflows/promotion.yml",
    ".github/workflows/sandbox-wslc.yml",
    ".github/workflows/pin-updates.yml",
    ".github/dependabot.yml",
    ".gitignore",
    ".gitattributes",
    "LICENSE",
]

# Changed files that select every suite with every leg: what every build or every CI job reads.
EVERYTHING = [
    "Directory.Build.props",
    "Directory.Build.targets",
    "Directory.Packages.props",
    "global.json",
    "nuget.config",
    "NuGet.config",
    ".editorconfig",
    "DbDataKit.slnx",
    ".github/actions/**",
    ".github/workflows/pull-request.yml",
    ".github/workflows/_changes.yml",
    "scripts/affected.py",
    "scripts/apt-install.sh",
    "duckdb.pin",
    "scripts/fetch-duckdb.*",
    "scripts/fetch-bun.sh",
    "bun.pin",
]

# The sandbox launcher's libraries, its program, its tests and the wslc probe, the runtime image of sandboxed runs, and the Runner's code and test
# of a task in the launcher's container: Windows-sensitive (WINDOWS) as a whole.
SANDBOX_WINDOWS = [
    "Shared/src/DbDataKit.Sandbox/**", "Shared/src/DbDataKit.Sandbox.Wslc/**", "Shared/src/DbDataKit.Sandbox.Relay/**", "Shared/tests/DbDataKit.Sandbox.Tests/**",
    "Shared/tests/DbDataKit.Sandbox.WslcProbe/**", "DbDataSandbox/**", "dist/images/Dockerfile.runtime", "Shared/src/DbDataKit.Runner/Execution/TaskExecutor.Sandbox.cs",
    "Shared/src/DbDataKit.Runner/Execution/SocketRelay.cs", "Shared/tests/DbDataKit.Runner.Execution.Tests/SandboxedTaskTests.cs",
    # the container spike's Windows program and the probe inside its images (its scripts and Dockerfiles are in the program's folder)
    "Shared/tests/DbDataKit.Containers.Spike/**", "Shared/tests/DbDataKit.Containers.Spike.Probe/**", "testenv/samba-ad/**",
]

# Changed files that select named suites, with the legs given (every leg when none is given).
PATH_RULES = [
    (["testenv/**"], {s: ("dotnet", "own", "engines") for s in ("shared", "build", "gateway", "console", "runner", "sync", "workspace")}),
    (["chromium.pin", "fonts.pin", "licenses/fonts/**", "scripts/fetch-chromium.*", "scripts/fetch-fonts.*"], {"shared": None, "repo": ("pins",)}),
    (["polyglot.pin", "scripts/fetch-polyglot.sh"],
     {"build": None, "shared": None, "runner": None, "workspace": None, "console": None, "repo": ("pins",)}),
    # the console's VM and Windows host checks give the keeper gVisor's pinned archive (the job `vm-inputs`), and the distribution tests bind the
    # host service's Scoop package to it
    (["DbDataSandbox/src/DbDataSandbox/gvisor.pin"], {"console": ("own",), "dist": None}),
    (["scripts/install-odbc.sh"], {"gateway": None, "shared": None}),
    (["scripts/web-install.sh"], {"console": ("web",)}),
    # the images of the services (dist/images): the console's `images` job builds them, and the host service starts them there
    (["dist/images/**", "licenses/native/**"], {"console": ("dotnet", "own", "engines"), "dist": None}),
    # the host service starts those images and joins the services in the same job (DbDataHost/tests/check-images.sh), and install.sh installs it
    # from a release made there (DbDataHost/tests/check-install.sh); the `vm` job boots the same images in a VM the keeper runs (DbDataHost/tests/check-vm.sh)
    (["DbDataHost/**", "Shared/src/DbDataKit.Host/**", "Shared/src/DbDataKit.VmKeeper/**", "dist/install.sh", "dist/dist.py", "dist/service-scripts.ps1", "dist/release_images.py", "dist/tests/fake_releases.py"],
     {"console": ("dotnet", "own", "engines")}),
    (["dist/**", "**/dist.json", "DbDataOdbcProxy/dist-*.json"], {"dist": None}),
    # the proxy's Scoop manifests are bound from these and installed by its Windows job
    (["dist/dist.py", "dist/service-scripts.ps1", "dist/tests/odbc-proxy-scoop-e2e.ps1", "DbDataOdbcProxy/dist-*.json"], {"odbcproxy": None}),
    ([".github/workflows/_shared.yml", ".github/workflows/shared-ci.yml"], {"shared": None}),
    # every suite's own workflow: the suite with every leg
] + [([f".github/workflows/{suite.workflow}"], {name: None}) for name, suite in SUITES.items()]

# Windows-sensitive code, whose change runs the Windows legs of the suites it reaches; everything else is tested on Linux in a pull request and on
# both systems in the full run. Windows hosting and installers, the sandbox's wslc and Windows code, the code that reads and writes configuration
# and secret files, child processes and their limits, and scripts that only Windows runs. SQLite is not among them: no service keeps its state in it,
# and its local, single-process uses are tested on Linux in a pull request and on both systems in the full run.
WINDOWS_PROJECTS = [
    "Hosting.WindowsService", "Hosting.Certificates.Windows", "Secrets.Windows", "Security.Acl",
    "Sandbox", "Sandbox.Wslc", "Sandbox.Relay",
    "Config", "Config.Yaml", "Config.Hosting",
    "Hosting.Children", "Runner.Limits", "Runner.TaskHost",
    "Update.Service", "Update.Updater",
    "Host.Front",  # the host's Windows front: HTTP.sys, Windows sign-in, the machine's certificates and firewall
    "VmKeeper",  # the VM keeper: its Ignition configuration and seed disk are what its Hyper-V backend boots, which only Windows runs
]
WINDOWS = [f"Shared/src/DbDataKit.{name}/**" for name in WINDOWS_PROJECTS] + [f"Shared/tests/DbDataKit.{name}.Tests/**" for name in WINDOWS_PROJECTS] + SANDBOX_WINDOWS + [
    "DbDataOdbcProxy/**",                                 # a Windows service only
    "dist/tests/**",
    "**.ps1",
    "**.psm1",
    "**.cmd",
    "**.bat",
]

# The programs that run on Windows itself: the host service (`dbdatakit`, with its front and the VM keeper) and the ODBC proxy's two programs, which
# are one project. The shared suite's Windows leg runs the test projects of the shared libraries they reference (windows_test_projects); every other
# service runs in a Linux container, on Windows in the keeper's VM.
WINDOWS_PROGRAMS = ["DbDataHost/src/DbDataHost/DbDataHost.csproj", "DbDataOdbcProxy/src/DbDataOdbcProxy/DbDataOdbcProxy.csproj"]

# Test projects only Linux jobs run: a platform mark in them runs no Windows leg.
LINUX_ONLY = [
    "DbDataKit/tests/DbDataKit.Server.Servers.Tests/**",  # the console's servers job
    "DbDataKit/tests/DbDataKit.Server.Web.Tests/**",      # the browser stories
]

# A changed line (added or removed) with one of these makes its file's change Windows-sensitive: an operating-system check or attribute, a native
# call, a path separator, a named pipe or mutex, the Windows registry or services; in an action, a Windows condition or
# a PowerShell shell. A workflow change is Windows-sensitive when a job it changes names a Windows runner, a Windows condition or a PowerShell
# shell.
PLATFORM_LINE = re.compile(
    r"OperatingSystem\.IsWindows|RuntimeInformation\.IsOSPlatform|OSPlatform\.Windows|SupportedOSPlatform|#if\s+WINDOWS|DllImport|LibraryImport"
    r"|FileShare\.|DirectorySeparatorChar|NamedPipe|\bMutex\b"
    r"|Microsoft\.Win32|RegistryKey|ServiceController|ProtectedData|DataProtectionScope|runner\.os\s*==\s*'Windows'|windows-(latest|20\d\d)|shell:\s*(pwsh|powershell|cmd)\b")

# Tests that read the sources of another folder (a scan, a list compared with a registry): a change there makes them changed.
READS = {
    "Shared/tests/DbDataKit.Sync.Drivers.Abstractions.Tests/DbDataKit.Sync.Drivers.Abstractions.Tests.csproj":
        ["Shared/src/DbDataKit.Sync.Drivers.MsSql/", "Shared/src/DbDataKit.Sync.Drivers.Postgres/", "Shared/src/DbDataKit.Sync.Engine/",
         "Shared/src/DbDataKit.Sync.Verification/", "Shared/src/DbDataKit.Sync.Scripting/"],
    "Shared/tests/DbDataKit.Transfer.Tests/DbDataKit.Transfer.Tests.csproj": ["DbDataBuild/src/"],
    "Shared/tests/DbDataKit.Connections.Descriptor.Tests/DbDataKit.Connections.Descriptor.Tests.csproj":
        ["DbDataGateway/src/DbDataGateway.Server/Data/GatewaySources.cs"],
}

# Files that are build settings of every project under their folder.
BUILD_FILES = re.compile(r"(^|/)(Directory\.Build\.props|Directory\.Build\.targets|Directory\.Packages\.props|global\.json|nuget\.config|"
                         r"NuGet\.config|\.editorconfig|[^/]+\.slnf|[^/]+\.slnx)$")


def _norm(path):
    path = posixpath.normpath(path.replace("\\", "/"))
    return "" if path == "." else path


def _under(path, prefix):
    """Whether `path` is the file `prefix` or lies in the folder `prefix` (with or without its trailing slash)."""
    prefix = prefix.rstrip("/")
    return path == prefix or path.startswith(prefix + "/")


def _matches(patterns, path):
    return ci_paths.matches(patterns, path)


# ---------------------------------------------------------------------------------------------------------------------------------------------
# The .NET projects and their references


ITEM_INCLUDE = re.compile(r"<(\w+)\s[^>]*?\bInclude\s*=\s*\"([^\"]+)\"", re.S)
IMPORT = re.compile(r"<Import\s[^>]*?\bProject\s*=\s*\"([^\"]+)\"", re.S)
PROPERTY = re.compile(r"<(\w+)(?:\s[^>]*)?>([^<]*)</\1>")
SKIPPED_ITEMS = {"PackageReference", "PackageVersion", "FrameworkReference", "Using", "InternalsVisibleTo", "AssemblyAttribute"}


# The repository root in a path after the MSBuild properties that name a folder are put in (MSBuildThisFileDirectory, DbDataKitRoot).
ROOTED = "<root>/"


def _substitute(value, props):
    for _ in range(5):
        new = re.sub(r"\$\((\w+)\)", lambda m: props.get(m.group(1), m.group(0)), value)
        if new == value:
            break
        value = new
    return value


def _resolve(value, base_dir, props):
    """A path an MSBuild file names, relative to the repository root, or None when it is not one (a property left unresolved, a package)."""
    value = _substitute(value.strip(), props)
    if "$(" in value or "@(" in value or "%(" in value or not value:
        return None
    value = value.replace("\\", "/")
    if value.startswith(ROOTED):
        joined = _norm(value[len(ROOTED):])
    elif value.startswith("/"):
        return None
    else:
        joined = _norm(posixpath.join(base_dir, value))
    if joined.startswith("..") or joined == "":
        return None
    return joined


def _static_prefix(path):
    """The part of a path before its first wildcard, as a folder or file prefix."""
    cut = re.split(r"[*?]", path, maxsplit=1)[0]
    if cut != path:
        cut = cut.rsplit("/", 1)[0] if "/" in cut else ""
    return cut.rstrip("/")


class Graph:
    """The projects of the solution: what each references and which files outside its folder it reads."""

    def __init__(self, root):
        self.root = root
        self.projects = self._solution_projects()
        self.references = {}
        self.inputs = {}
        self.doc_reads = {}     # test project -> the patterns of its TestReadsDoc items
        self.embedded = {}      # project -> the patterns of its EmbeddedResource items
        for project in self.projects:
            refs, inputs = self._read_project(project)
            self.references[project] = refs
            self.inputs[project] = inputs + READS.get(project, [])
        self.dirs = sorted(((posixpath.dirname(p), p) for p in self.projects), key=lambda d: -len(d[0]))
        self.referenced_by = {p: set() for p in self.projects}
        for project, refs in self.references.items():
            for ref in refs:
                if ref in self.referenced_by:
                    self.referenced_by[ref].add(project)

    def _solution_projects(self):
        path = os.path.join(self.root, SOLUTION)
        if not os.path.exists(path):
            return []
        with open(path, encoding="utf-8") as f:
            text = f.read()
        return sorted(_norm(p) for p in re.findall(r"<Project\s+Path=\"([^\"]+\.csproj)\"", text))

    def _text(self, rel):
        try:
            with open(os.path.join(self.root, rel), encoding="utf-8-sig") as f:
                return f.read()
        except OSError:
            return None

    def _read_msbuild(self, project_of, rel, project_dir, refs, inputs, seen):
        text = self._text(rel)
        if text is None or rel in seen:
            return
        seen.add(rel)
        text = re.sub(r"<!--.*?-->", "", text, flags=re.S)
        this_dir = posixpath.dirname(rel)
        props = {"MSBuildProjectDirectory": ROOTED + project_dir, "MSBuildThisFileDirectory": ROOTED + this_dir + "/", "DbDataKitRoot": ROOTED + "Shared/"}
        for name, value in PROPERTY.findall(text):
            if name not in props:
                props[name] = _substitute(value.strip(), props)
        for kind, value in ITEM_INCLUDE.findall(text):
            if kind in SKIPPED_ITEMS:
                continue
            if kind == "DbDataKitReference":
                for name in value.split(";"):
                    name = name.strip()
                    if name:
                        refs.add(f"Shared/src/DbDataKit.{name}/DbDataKit.{name}.csproj")
                continue
            for part in value.split(";"):
                path = _resolve(part, this_dir, props)
                if path is None:
                    continue
                if kind == "TestReadsDoc":
                    self.doc_reads.setdefault(project_of, []).append(path)
                    continue
                if kind == "EmbeddedResource":
                    self.embedded.setdefault(project_of, []).append(path)
                if kind == "ProjectReference" and path.endswith(".csproj"):
                    refs.add(path)
                elif not _under(path, project_dir):
                    prefix = _static_prefix(path)
                    if prefix:
                        inputs.add(prefix)
        for value in IMPORT.findall(text):
            path = _resolve(value, this_dir, props)
            if path and os.path.exists(os.path.join(self.root, path)):
                if not _under(path, project_dir):
                    inputs.add(path)
                self._read_msbuild(project_of, path, project_dir, refs, inputs, seen)

    def _read_project(self, project):
        refs, inputs = set(), set()
        self._read_msbuild(project, project, posixpath.dirname(project), refs, inputs, set())
        refs.discard(project)
        return sorted(refs), sorted(inputs)

    def owner(self, path):
        """The project whose folder holds the file, or None."""
        for folder, project in self.dirs:
            if _under(path, folder):
                return project
        return None

    def readers(self, path):
        """The projects that read the file from outside their folder."""
        return [p for p, inputs in self.inputs.items() if any(_under(path, i) for i in inputs)]

    def doc_readers(self, path):
        """The test projects that declare that they read the file (TestReadsDoc)."""
        return [p for p, patterns in self.doc_reads.items() if _matches(patterns, path)]

    def embedders(self, path):
        """The projects that compile the file into their assembly."""
        return [p for p, patterns in self.embedded.items() if _matches(patterns, path)]

    def under(self, folder):
        return [p for p in self.projects if _under(p, folder)] if folder else list(self.projects)

    def dependents(self, changed):
        """The changed projects and every project that references one of them, directly or through others."""
        out, stack = set(changed), list(changed)
        while stack:
            for parent in self.referenced_by.get(stack.pop(), ()):
                if parent not in out:
                    out.add(parent)
                    stack.append(parent)
        return out


# ---------------------------------------------------------------------------------------------------------------------------------------------
# The web packages


class WebPackages:
    def __init__(self, root):
        self.folders, self.depends = {}, {}
        base = os.path.join(root, WEB_ROOT)
        names = {}
        for folder in sorted(os.listdir(base)) if os.path.isdir(base) else []:
            path = os.path.join(base, folder, "package.json")
            if not os.path.isfile(path):
                continue
            with open(path, encoding="utf-8") as f:
                data = json.load(f)
            names[data.get("name", folder)] = folder
            self.folders[folder] = data
        for folder, data in self.folders.items():
            deps = set()
            for key in ("dependencies", "devDependencies", "peerDependencies", "optionalDependencies"):
                deps |= {names[d] for d in data.get(key, {}) if d in names}
            self.depends[folder] = deps

    def package(self, path):
        if not path.startswith(WEB_ROOT):
            return None
        rest = path[len(WEB_ROOT):]
        return rest.split("/", 1)[0] if "/" in rest and rest.split("/", 1)[0] in self.folders else None

    def dependents(self, changed):
        out, grew = set(changed), True
        while grew:
            grew = False
            for folder, deps in self.depends.items():
                if folder not in out and deps & out:
                    out.add(folder)
                    grew = True
        return out


# ---------------------------------------------------------------------------------------------------------------------------------------------
# The answer


def _suite_of(path):
    for name, suite in SUITES.items():
        if any(_under(path, f) for f in suite.folders):
            return name
    return None


def _file_text(root, path):
    try:
        with open(os.path.join(root, path), encoding="utf-8", errors="replace") as f:
            return f.read()
    except OSError:
        return ""


def windows_sensitive(path, lines, whole=False):
    """Why a changed file needs the Windows legs, or None: it is in WINDOWS, or one of its lines (its changed lines, or all of them when `whole`)
    has a platform mark (PLATFORM_LINE)."""
    if _matches(WINDOWS, path):
        return f"{path} is Windows-sensitive"
    if _matches(LINUX_ONLY, path):
        return None
    for line in lines:
        mark = PLATFORM_LINE.search(line)
        if mark:
            return f"{path} {'has' if whole else 'changes'} a line with {mark.group(0)}"
    return None


def affected(root, files, labels=(), changed_lines=None):
    """The answer for the changed files. `changed_lines` maps a file to its changed lines (added and removed, from the diff); a file it does not
    name is judged by its whole text, so a caller with no diff errs towards running the Windows legs."""
    graph, web = Graph(root), WebPackages(root)
    files = sorted({_norm(f) for f in files if f})
    changed_projects, changed_web, why = set(), set(), {}
    selected = {name: set() for name in SUITES}       # suite -> legs selected outright by a rule
    everything = None
    doc_projects = set()                                # projects whose tests a documentation change runs
    windows_projects, windows_suites, windows_all, windows_why = set(), set(), None, {}

    def select(suite, legs, reason):
        selected[suite] |= set(legs if legs is not None else LEGS) - ({"windows"} if legs is None else set())
        why.setdefault(suite, reason)

    tier2_files = []
    for path in files:
        for project in graph.doc_readers(path):
            doc_projects.add(project)
            suite = _suite_of(project)
            if suite:
                select(suite, ("dotnet",), f"{path} is read by the tests of {project}")
        if _matches(TIER1_ONLY, path):
            continue
        if ci_paths.matches(ci_paths.PRODUCT_IGNORE, path):
            doc_projects |= graph.dependents(set(graph.embedders(path)))
            continue
        tier2_files.append(path)
        # A changed workflow is judged by the whole of each job it changes: a changed step of a Windows job names no Windows runner on its own
        # line. A change outside every job (the triggers, the inputs) is judged by the whole workflow.
        whole = changed_lines is None or path not in changed_lines
        if whole:
            lines = _file_text(root, path).splitlines()
        elif path.startswith(".github/workflows/"):
            at = getattr(changed_lines, "at", {}).get(path)
            text = _file_text(root, path)
            lines = changed_lines[path] + (workflow_jobs_at(text, at) if at else text.splitlines())
            whole = True
        else:
            lines = changed_lines[path]
        sensitive = windows_sensitive(path, lines, whole)
        if _matches(EVERYTHING, path):
            everything = everything or f"{path} is read by every build or CI job"
            if sensitive:
                windows_all = windows_all or sensitive
            continue
        placed = False
        owner = graph.owner(path)
        if owner:
            changed_projects.add(owner)
            placed = True
        readers = graph.readers(path)
        if readers:
            changed_projects.update(readers)
            placed = True
        if sensitive:
            for project in ([owner] if owner else []) + readers:
                windows_projects.add(project)
                windows_why.setdefault(project, sensitive)
        if BUILD_FILES.search(path) and not owner:
            folder = posixpath.dirname(path)
            changed_projects.update(graph.under(folder))
            if sensitive:
                for project in graph.under(folder):
                    windows_projects.add(project)
                    windows_why.setdefault(project, sensitive)
            placed = True
        package = web.package(path)
        if package:
            changed_web.add(package)
            placed = True
        elif path.startswith(WEB_ROOT):
            changed_web.update(web.folders)
            placed = True
        for patterns, suites in PATH_RULES:
            if _matches(patterns, path):
                for suite, legs in suites.items():
                    select(suite, legs, f"{path} changed")
                    if sensitive:
                        windows_suites.add(suite)
                        windows_why.setdefault(suite, sensitive)
                placed = True
        suite = _suite_of(path)
        if sensitive and suite and not owner and not readers:
            windows_suites.add(suite)
            windows_why.setdefault(suite, sensitive)
        if not placed:
            if suite:
                select(suite, None, f"{path} changed and is in no project")
            else:
                everything = everything or f"{path} is in no project and no rule names it"
                if sensitive:
                    windows_all = windows_all or sensitive

    if "ci:full" in labels:
        everything = everything or "the pull request has the label ci:full"
        windows_all = windows_all or "the pull request has the label ci:full"

    compiled = graph.dependents(changed_projects)     # what the solution build must build again
    projects = compiled | doc_projects
    web_affected = web.dependents(changed_web)
    reach = {project: graph.dependents({project}) for project in sorted(windows_projects)}

    def windows_reason(name, suite):
        """Why the suite's Windows legs run, or None."""
        if windows_all:
            return windows_all
        if name in windows_suites:
            return windows_why[name]
        for project, reached in reach.items():
            if any(any(_under(p, f) for f in suite.folders) or p in suite.builds for p in reached):
                return windows_why[project]
        return None

    suites = {}
    for name, suite in SUITES.items():
        legs = dict.fromkeys(LEGS, False)
        reason = why.get(name)
        windows = windows_reason(name, suite)
        if everything:
            legs.update(dict.fromkeys(LEGS, True))
            legs["windows"] = bool(windows)
            reason = everything
        else:
            mine = [p for p in projects if any(_under(p, f) for f in suite.folders)]
            own = [p for p in changed_projects if any(_under(p, f) for f in suite.folders)]
            built = [p for p in suite.builds if p in projects]
            tested_web = [w for w in suite.web if w in web_affected]
            if mine or built:
                legs["dotnet"] = True
                reason = reason or f"{(mine or built)[0]} is affected"
            if own:
                legs["own"] = legs["engines"] = True
                reason = f"{own[0]} changed"
            if tested_web:
                legs["web"] = True
                reason = reason or f"the web package {tested_web[0]} is affected"
            if name == "console" and own:
                legs["web"] = True                    # the browser stories run when the console changed
            if name == "repo" and compiled:
                legs["dotnet"] = True                 # the whole solution builds
                reason = reason or "a .NET project is affected"
            for leg in selected[name]:
                legs[leg] = True
            if any(legs.values()):
                legs["windows"] = bool(windows)
                if legs["own"]:
                    legs["engines"] = True
        legs["run"] = name in ("repo",) or any(legs[leg] for leg in LEGS if leg != "windows")
        if not legs["run"] or not suite.windows:
            legs["windows"] = False
        legs["why"] = reason or ("tier 1: always" if name == "repo" else "nothing it builds or tests changed")
        legs["windows_why"] = windows if legs["windows"] else ("" if not legs["run"] else "it has no Windows leg" if not suite.windows
                                                               else "no Windows-sensitive change reaches it")
        suites[name] = legs

    return {
        "files": files,
        "tier2": bool(tier2_files) or bool(everything) or bool(doc_projects),
        "everything": everything,
        "windows": any(legs["windows"] for legs in suites.values()),
        "changed_projects": sorted(changed_projects),
        "projects": sorted(projects),
        "changed_web": sorted(changed_web),
        "web": sorted(web_affected),
        "suites": suites,
    }


def write_slnf(result, solution, out, root):
    """A solution filter of `solution` holding the affected projects it lists (all of them when everything is selected). Returns how many."""
    with open(os.path.join(root, solution), encoding="utf-8") as f:
        listed = [_norm(p) for p in re.findall(r"<Project\s+Path=\"([^\"]+\.csproj)\"", f.read())]
    base = posixpath.dirname(_norm(solution))
    wanted = set(result["projects"])
    chosen = [p for p in listed if result["everything"] or _norm(posixpath.join(base, p)) in wanted]
    rel_solution = posixpath.relpath(_norm(solution), posixpath.dirname(_norm(out)) or ".")
    with open(os.path.join(root, out), "w", encoding="utf-8") as f:
        json.dump({"solution": {"path": rel_solution, "projects": chosen}}, f, indent=2)
        f.write("\n")
    return len(chosen)


def windows_test_projects(graph):
    """The shared test projects the shared suite's Windows leg runs: `Shared/tests/DbDataKit.<name>.Tests` of each shared library
    `Shared/src/DbDataKit.<name>` that a program of WINDOWS_PROGRAMS references, directly or through others."""
    used, stack = set(WINDOWS_PROGRAMS), list(WINDOWS_PROGRAMS)
    while stack:
        for ref in graph.references.get(stack.pop(), ()):
            if ref not in used:
                used.add(ref)
                stack.append(ref)
    tests = set()
    for project in used:
        parts = project.split("/")
        if len(parts) == 4 and parts[:2] == ["Shared", "src"]:
            test = f"Shared/tests/{parts[2]}.Tests/{parts[2]}.Tests.csproj"
            if test in graph.references:
                tests.add(test)
    return sorted(tests)


def write_windows_slnf(root, source, out):
    """A solution filter of the projects of `source` (a solution filter) that the Windows leg runs (windows_test_projects). Returns them."""
    with open(os.path.join(root, source), encoding="utf-8-sig") as f:
        data = json.load(f)["solution"]
    base = posixpath.dirname(_norm(posixpath.join(posixpath.dirname(_norm(source)), _norm(data["path"]))))
    wanted = set(windows_test_projects(Graph(root)))
    chosen = [p for p in data["projects"] if _norm(posixpath.join(base, p)) in wanted]
    with open(os.path.join(root, out), "w", encoding="utf-8") as f:
        json.dump({"solution": {"path": data["path"], "projects": chosen}}, f, indent=2)
        f.write("\n")
    return chosen


def summary(result):
    lines = ["### What this pull request runs", ""]
    if not result["tier2"]:
        lines.append("Only the repository checks: every changed file is planning, documentation, Markdown or a repository script.")
        return "\n".join(lines) + "\n"
    lines += ["| Suite | Runs | .NET | Engines | Windows | Web | Why | Windows legs |", "| --- | --- | --- | --- | --- | --- | --- | --- |"]
    for name, legs in result["suites"].items():
        mark = lambda leg: "yes" if legs[leg] else "-"  # noqa: E731
        lines.append(f"| {name} | {mark('run')} | {mark('dotnet')} | {mark('engines')} | {mark('windows')} | {mark('web')} | {legs['why']} | "
                     f"{legs.get('windows_why', '')} |")
    lines += ["", f"Changed projects: {len(result['changed_projects'])}; affected: {len(result['projects'])}; "
                  f"affected web packages: {', '.join(result['web']) or 'none'}."]
    return "\n".join(lines) + "\n"


def changed_files(base, head):
    out = subprocess.run(["git", "diff", "--name-only", f"{base}...{head}"], check=True, capture_output=True, text=True).stdout
    return [line for line in out.splitlines() if line]


class ChangedLines(dict):
    """{file: [each added or removed line]} of a change; `at[file]` holds the line numbers in the new file where its hunks start or add lines."""

    def __init__(self, *args, **kwargs):
        super().__init__(*args, **kwargs)
        self.at = {}


HUNK = re.compile(r"^@@ -\d+(?:,\d+)? \+(\d+)(?:,(\d+))? @@")


def changed_lines_of(base, head, cwd=None, env=None):
    """The ChangedLines of the change, from `git diff -U0`; a file renamed or deleted keeps its lines under its new or old name."""
    out = subprocess.run(["git", "diff", "-U0", "--no-color", "--no-ext-diff", f"{base}...{head}"], check=True, capture_output=True,
                         text=True, errors="replace", cwd=cwd, env=env).stdout
    lines, current, old, number = ChangedLines(), None, None, 0
    for line in out.splitlines():
        if line.startswith("--- "):
            old = line[6:] if line.startswith("--- a/") else None
        elif line.startswith("+++ "):
            current = line[6:] if line.startswith("+++ b/") else old
            if current is not None:
                lines.setdefault(current, [])
                lines.at.setdefault(current, [])
        elif current is not None and line.startswith("@@"):
            m = HUNK.match(line)
            number = int(m.group(1)) if m else 0
            lines.at[current].append(max(number, 1))
        elif current is not None and line[:1] in ("+", "-"):
            lines[current].append(line[1:])
            if line[:1] == "+":
                lines.at[current].append(number)
                number += 1
    return lines


def workflow_jobs_at(text, numbers):
    """The lines of each job of a workflow that holds one of the line numbers (1-based); the whole text when one lies outside every job."""
    rows = text.split("\n")
    jobs_start = next((i for i, row in enumerate(rows) if re.match(r"^jobs:\s*$", row)), None)
    if jobs_start is None:
        return rows
    starts = [i for i in range(jobs_start + 1, len(rows)) if re.match(r"^  [A-Za-z0-9_-]+:\s*$", rows[i])]
    if not starts:
        return rows
    bounds = list(zip(starts, starts[1:] + [len(rows)]))
    picked = []
    for number in numbers:
        index = number - 1
        job = next(((a, b) for a, b in bounds if a <= index < b), None)
        if job is None:
            return rows
        if job not in picked:
            picked.append(job)
    return [row for a, b in picked for row in rows[a:b]]


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("--root", default=os.path.abspath(os.path.join(os.path.dirname(os.path.abspath(__file__)), "..")))
    parser.add_argument("--base", help="the commit to compare with (the pull request's base branch)")
    parser.add_argument("--head", default="HEAD")
    parser.add_argument("--files", nargs="*", help="the changed files, instead of --base")
    parser.add_argument("--labels", default="", help="the pull request's labels, comma-separated")
    parser.add_argument("--github-output", action="store_true", help="write suites and tier2 to $GITHUB_OUTPUT and a table to $GITHUB_STEP_SUMMARY")
    parser.add_argument("--write-slnf", nargs=2, metavar=("SOLUTION", "OUT"), help="write a solution filter of SOLUTION's affected projects")
    parser.add_argument("--windows-tests", nargs=2, metavar=("FILTER", "OUT"),
                        help="write a solution filter of the projects of FILTER that the shared suite's Windows leg runs, and stop")
    args = parser.parse_args(argv)
    if args.windows_tests:
        chosen = write_windows_slnf(args.root, args.windows_tests[0], args.windows_tests[1])
        print(f"{args.windows_tests[1]}: {len(chosen)} project(s), {len(chosen)} test project(s)")
        return 0
    if args.files is None and not args.base:
        parser.error("give --base or --files")
    files = args.files if args.files is not None else changed_files(args.base, args.head)
    lines = changed_lines_of(args.base, args.head) if args.files is None else None
    labels = [label.strip() for label in args.labels.split(",") if label.strip()]
    result = affected(args.root, files, labels, lines)
    if args.write_slnf:
        count = write_slnf(result, args.write_slnf[0], args.write_slnf[1], args.root)
        print(f"{args.write_slnf[1]}: {count} project(s) of {args.write_slnf[0]}")
        return 0
    print(json.dumps(result, indent=2))
    if args.github_output:
        with open(os.environ["GITHUB_OUTPUT"], "a", encoding="utf-8") as f:
            f.write(f"suites={json.dumps(result['suites'], separators=(',', ':'))}\n")
            f.write(f"tier2={'true' if result['tier2'] else 'false'}\n")
        if os.environ.get("GITHUB_STEP_SUMMARY"):
            with open(os.environ["GITHUB_STEP_SUMMARY"], "a", encoding="utf-8") as f:
                f.write(summary(result))
    return 0


if __name__ == "__main__":
    sys.exit(main())
