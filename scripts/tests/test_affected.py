import json
import os
import re
import shutil
import sys
import tempfile
import unittest

sys.path.insert(0, os.path.join(os.path.dirname(__file__), ".."))
import affected  # noqa: E402

REPO = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
WORKFLOWS = os.path.join(REPO, ".github", "workflows")


def runs(result):
    return {name for name, legs in result["suites"].items() if legs["run"]}


class TheRepositoryTests(unittest.TestCase):
    """The rules on the repository as it is."""

    @classmethod
    def setUpClass(cls):
        cls.http = affected.affected(REPO, ["Shared/src/DbDataKit.Connections.Http/HttpConnections.cs"])

    def test_a_shared_library_selects_the_projects_that_reference_it(self):
        projects = self.http["projects"]
        self.assertEqual(["Shared/src/DbDataKit.Connections.Http/DbDataKit.Connections.Http.csproj"], self.http["changed_projects"])
        self.assertIn("Shared/src/DbDataKit.Jobs.Http/DbDataKit.Jobs.Http.csproj", projects)      # DbDataKit.Jobs
        self.assertIn("DbDataKit/src/DbDataKit.Server/DbDataKit.Server.csproj", projects)                     # the console
        self.assertIn("DbDataGateway/src/DbDataGateway.Server/DbDataGateway.Server.csproj", projects)         # the Gateway
        for suite in ("shared", "console", "gateway", "runner"):
            self.assertTrue(self.http["suites"][suite]["run"], suite)
            self.assertTrue(self.http["suites"][suite]["dotnet"], suite)

    def test_engine_tests_run_only_for_the_projects_whose_own_files_changed(self):
        suites = self.http["suites"]
        self.assertTrue(suites["shared"]["engines"])
        for suite in ("console", "gateway", "runner", "sync", "workspace", "build"):
            self.assertFalse(suites[suite]["engines"], suite)      # no SQL Server, Oracle or MySQL container for Sync's engine tests
            self.assertFalse(suites[suite]["own"], suite)
        self.assertTrue(suites["store"]["run"])                    # the Store reads vault: secrets through the HTTP client
        self.assertFalse(suites["store"]["engines"])
        self.assertFalse(any(legs["windows"] for legs in suites.values()))
        self.assertFalse(suites["dist"]["run"])

    def test_documentation_and_planning_select_tier_1_only(self):
        result = affected.affected(REPO, ["docs/ci-lessons.md", "planning/CI.md", "DbDataKit/docs/order.txt", "Shared/README.md",
                                          "scripts/check_plans.py", "scripts/tests/test_check_plans.py", ".github/workflows/suite-release.yml"])
        self.assertFalse(result["tier2"])
        self.assertEqual({"repo"}, runs(result))
        self.assertFalse(any(result["suites"]["repo"][leg] for leg in affected.LEGS))

    def test_the_data_of_the_repository_checks_selects_tier_1_only(self):
        # a planning change that lowers a check's baseline (fewer quoted names) must not run a product suite
        for f in ["scripts/kit_name_baseline.txt", "scripts/old_plan_refs_baseline.txt", "scripts/branches-to-delete.txt"]:
            result = affected.affected(REPO, [f, "planning/CI.md"])
            self.assertFalse(result["tier2"], f)
            self.assertEqual({"repo"}, runs(result), f)

    def test_a_web_package_selects_its_dependents_and_the_browser_stories_and_no_dotnet(self):
        result = affected.affected(REPO, ["Shared/web/sync-ui/src/RefreshPanel.tsx"])
        self.assertIn("sync-ui", result["web"])
        self.assertIn("console", result["web"])
        self.assertEqual([], result["projects"])
        self.assertEqual({"repo", "console"}, runs(result))
        console = result["suites"]["console"]
        self.assertTrue(console["web"])
        self.assertFalse(console["dotnet"] or console["engines"] or console["windows"])

    def test_a_windows_specific_project_runs_the_windows_legs(self):
        result = affected.affected(REPO, ["Shared/src/DbDataKit.Hosting.WindowsService/WindowsServiceHost.cs"])
        self.assertTrue(result["windows"])
        self.assertTrue(result["suites"]["shared"]["windows"])
        self.assertFalse(result["suites"]["dist"]["windows"])

    def test_a_product_workflow_runs_its_suite_with_every_leg(self):
        result = affected.affected(REPO, [".github/workflows/dbdatarunner-ci.yml"])
        runner = result["suites"]["runner"]
        self.assertTrue(runner["dotnet"] and runner["engines"] and runner["own"])
        self.assertEqual({"repo", "runner"}, runs(result))

    def test_a_distribution_test_script_runs_the_distribution_files_with_their_windows_leg(self):
        result = affected.affected(REPO, ["dist/tests/odbc-proxy-scoop-e2e.ps1"])
        self.assertIn("dist", runs(result))
        self.assertTrue(result["suites"]["dist"]["windows"])

    def test_the_host_service_runs_the_console_s_image_job_and_its_own_suite(self):
        for path in ("DbDataHost/tests/check-images.sh", "Shared/src/DbDataKit.Host/ServiceJoins.cs", "Shared/src/DbDataKit.VmKeeper/os-images.json"):
            result = affected.affected(REPO, [path])
            self.assertTrue(result["suites"]["console"]["own"], path)   # the images job starts the images with the host
        self.assertTrue(result["suites"]["shared"]["run"])             # the library's own tests

    def test_a_pinned_download_selects_the_console_s_jobs_that_read_it(self):
        gvisor = affected.affected(REPO, ["DbDataSandbox/src/DbDataSandbox/gvisor.pin"])
        self.assertTrue(gvisor["suites"]["console"]["own"])            # the jobs vm-inputs, vm and the Windows host checks
        self.assertTrue(gvisor["suites"]["console"]["windows"])
        self.assertIn("dist", runs(gvisor))                            # the tests that bind the host's Scoop package read the pin
        polyglot = affected.affected(REPO, ["polyglot.pin"])
        for leg in ("own", "engines", "web"):                          # the images, servers and playwright jobs fetch the library
            self.assertTrue(polyglot["suites"]["console"][leg], leg)

    def test_the_test_environment_starts_the_engines_and_no_windows_leg(self):
        result = affected.affected(REPO, ["testenv/docker-compose.yml"])
        for suite in ("shared", "sync", "gateway", "build"):
            self.assertTrue(result["suites"][suite]["engines"], suite)
            self.assertFalse(result["suites"][suite]["windows"], suite)

    def test_root_build_settings_select_everything_but_the_windows_legs(self):
        bump = {"Directory.Packages.props": ['    <PackageVersion Include="Npgsql" Version="9.0.3" />', '    <PackageVersion Include="Npgsql" Version="9.0.4" />']}
        result = affected.affected(REPO, ["Directory.Packages.props"], changed_lines=bump)
        self.assertTrue(result["everything"])
        self.assertEqual(set(affected.SUITES), runs(result))
        self.assertFalse(any(legs["windows"] for legs in result["suites"].values()))

    def test_a_root_change_to_a_windows_sensitive_line_runs_every_windows_leg(self):
        bump = {"Directory.Packages.props": ['    <PackageVersion Include="System.Security.Cryptography.ProtectedData" Version="10.0.1" />']}
        result = affected.affected(REPO, ["Directory.Packages.props"], changed_lines=bump)
        self.assertTrue(all(legs["run"] for legs in result["suites"].values()))
        self.assertEqual({name for name, suite in affected.SUITES.items() if suite.windows},
                         {name for name, legs in result["suites"].items() if legs["windows"]})

    def test_the_label_ci_full_selects_everything_with_the_windows_legs(self):
        result = affected.affected(REPO, ["docs/ci-lessons.md"], labels=["ci:full"])
        self.assertTrue(result["tier2"])
        self.assertIn("ci:full", result["everything"])
        self.assertTrue(all(legs["run"] and legs["windows"] == affected.SUITES[name].windows for name, legs in result["suites"].items()))

    def test_only_the_suites_of_programs_that_run_on_windows_have_windows_legs(self):
        self.assertEqual({"shared", "console", "odbcproxy", "dist"}, {name for name, suite in affected.SUITES.items() if suite.windows})
        path = "DbDataGateway/src/DbDataGateway.Server/Program.cs"
        result = affected.affected(REPO, [path], changed_lines={path: ["        if (OperatingSystem.IsWindows())"]})
        self.assertTrue(result["suites"]["gateway"]["run"])
        self.assertFalse(result["suites"]["gateway"]["windows"])
        self.assertEqual("it has no Windows leg", result["suites"]["gateway"]["windows_why"])

    def test_a_platform_check_runs_the_windows_legs_of_the_suites_that_build_the_code_only(self):
        path = "Shared/src/DbDataKit.Hosting/ServiceHost.cs"
        result = affected.affected(REPO, [path], changed_lines={path: ["        if (OperatingSystem.IsWindows())"]})
        self.assertTrue(result["suites"]["shared"]["windows"])
        self.assertIn("OperatingSystem.IsWindows", result["suites"]["shared"]["windows_why"])
        self.assertTrue(result["suites"]["odbcproxy"]["windows"])  # the ODBC proxy references the library
        self.assertFalse(result["suites"]["sync"]["windows"])
        quiet = affected.affected(REPO, [path], changed_lines={path: ["        var port = 5000;"]})
        self.assertFalse(quiet["windows"])

    def test_the_windows_leg_of_the_shared_suite_tests_the_libraries_of_the_programs_that_run_on_windows(self):
        tests = affected.windows_test_projects(affected.Graph(REPO))
        for name in ("Secrets.Windows", "Security.Acl", "Hosting.WindowsService", "Hosting", "Host.Front", "VmKeeper", "OdbcProxy"):
            self.assertIn(f"Shared/tests/DbDataKit.{name}.Tests/DbDataKit.{name}.Tests.csproj", tests)
        for name in ("Views", "Runner", "Authoring"):
            self.assertNotIn(f"Shared/tests/DbDataKit.{name}.Tests/DbDataKit.{name}.Tests.csproj", tests)

    def test_a_platform_check_in_a_test_project_only_linux_runs_runs_no_windows_leg(self):
        path = "DbDataKit/tests/DbDataKit.Server.Servers.Tests/SyncOnRunner.cs"
        result = affected.affected(REPO, [path], changed_lines={path: ['        var exe = OperatingSystem.IsWindows() ? "a.exe" : "a";']})
        self.assertTrue(result["suites"]["console"]["run"])
        self.assertFalse(result["windows"])

    def test_windows_sensitive_libraries_run_the_windows_legs_of_their_dependents(self):
        for path in ("Shared/src/DbDataKit.Config.Yaml/YamlConfig.cs", "Shared/src/DbDataKit.Hosting.Children/JobObject.cs",
                     "Shared/src/DbDataKit.Runner.Limits/JobObject.cs", "Shared/src/DbDataKit.Sandbox.Wslc/Session.cs"):
            result = affected.affected(REPO, [path], changed_lines={path: ["// a comment"]})
            self.assertTrue(result["suites"]["shared"]["windows"], path)
            self.assertIn("Windows-sensitive", result["suites"]["shared"]["windows_why"], path)

    def test_the_sandbox_files_run_the_windows_legs_and_no_suite_calls_the_wslc_check(self):
        relay = "Shared/src/DbDataKit.Runner/Execution/SocketRelay.cs"
        result = affected.affected(REPO, [relay], changed_lines={relay: ["// a comment"]})
        self.assertTrue(result["suites"]["shared"]["windows"])
        self.assertNotIn("sandbox-wslc", result["suites"])
        # wslc is paused: its check runs only when started by hand, and a change to it runs only tier 1
        wslc = ".github/workflows/sandbox-wslc.yml"
        self.assertFalse(affected.affected(REPO, [wslc])["tier2"])

    def test_a_change_to_a_workflows_windows_job_runs_its_suites_windows_leg_and_a_change_to_its_linux_job_does_not(self):
        path = ".github/workflows/dbdataodbcproxy-ci.yml"
        with open(os.path.join(REPO, path), encoding="utf-8") as f:
            rows = f.read().split("\n")
        windows_job = next(i for i, row in enumerate(rows) if row == "  scoop-windows:") + 1
        linux_job = next(i for i, row in enumerate(rows) if row == "  test:") + 1

        def change(at):
            lines = affected.ChangedLines({path: ["      - run: echo changed"]})
            lines.at[path] = [at + 3]
            return affected.affected(REPO, [path], changed_lines=lines)

        self.assertTrue(change(windows_job)["suites"]["odbcproxy"]["windows"])
        self.assertFalse(change(windows_job)["suites"]["sync"]["windows"])
        self.assertFalse(change(linux_job)["suites"]["odbcproxy"]["windows"])
        # with no line numbers, the whole workflow counts
        self.assertTrue(affected.affected(REPO, [path], changed_lines={path: ["    timeout-minutes: 15"]})["suites"]["odbcproxy"]["windows"])

    def test_a_workflow_with_no_windows_job_runs_no_windows_leg(self):
        path = ".github/workflows/pull-request.yml"
        self.assertFalse(affected.affected(REPO, [path], changed_lines={path: ["    timeout-minutes: 5"]})["windows"])

    def test_a_change_to_sqlite_code_runs_no_windows_leg(self):
        path = "Shared/src/DbDataKit.State/SqliteStateDialect.cs"
        result = affected.affected(REPO, [path], changed_lines={path: ["        using var connection = new SqliteConnection(text);"]})
        self.assertTrue(result["suites"]["shared"]["run"])
        self.assertFalse(result["windows"])

    def test_with_no_diff_a_file_is_judged_by_its_whole_text(self):
        # Directory.Packages.props names System.Security.Cryptography.ProtectedData, so without its changed lines every Windows leg runs
        result = affected.affected(REPO, ["Directory.Packages.props"])
        self.assertTrue(result["suites"]["shared"]["windows"])

    def test_a_test_that_reads_another_products_sources_runs_when_they_change(self):
        result = affected.affected(REPO, ["DbDataGateway/src/DbDataGateway.Server/Data/GatewaySources.cs"])
        self.assertIn("Shared/tests/DbDataKit.Connections.Descriptor.Tests/DbDataKit.Connections.Descriptor.Tests.csproj", result["projects"])
        self.assertTrue(result["suites"]["shared"]["run"])

    def test_a_document_a_test_reads_runs_that_suites_unit_tests_only(self):
        result = affected.affected(REPO, ["docs/backup-and-recovery.md"], changed_lines={"docs/backup-and-recovery.md": ["OperatingSystem.IsWindows"]})
        self.assertEqual(["Shared/tests/DbDataKit.Recovery.Tests/DbDataKit.Recovery.Tests.csproj"], result["projects"])
        self.assertEqual({"repo", "shared"}, runs(result))
        shared = result["suites"]["shared"]
        self.assertEqual((True, False, False, False), (shared["dotnet"], shared["own"], shared["engines"], shared["windows"]))
        self.assertFalse(result["suites"]["repo"]["dotnet"])
        self.assertTrue(result["tier2"])

    def test_a_source_file_several_test_projects_compile_changes_each_of_them(self):
        result = affected.affected(REPO, ["Shared/tests/DbDataKit.Sync.TestSupport/TestEngines.cs"])
        self.assertIn("DbDataSync/tests/DbDataSync.Cli.Tests/DbDataSync.Cli.Tests.csproj", result["changed_projects"])
        self.assertIsNone(result["everything"])
        self.assertTrue(result["suites"]["sync"]["engines"])

    def test_every_project_of_the_solution_is_read(self):
        graph = affected.Graph(REPO)
        self.assertGreater(len(graph.projects), 100)
        missing = sorted({r for refs in graph.references.values() for r in refs if r not in graph.references})
        self.assertEqual([], missing, "a reference that is not a project of DbDataKit.slnx")


class RulesTests(unittest.TestCase):
    """The rules on a small tree of their own."""

    FILES = {
        "DbDataKit.slnx": "<Solution>\n" + "".join(f'  <Project Path="{p}" />\n' for p in [
            "Shared/src/DbDataKit.A/DbDataKit.A.csproj", "Shared/src/DbDataKit.B/DbDataKit.B.csproj",
            "Shared/tests/DbDataKit.B.Tests/DbDataKit.B.Tests.csproj", "DbDataSync/src/DbDataSync.Core/DbDataSync.Core.csproj",
            "DbDataGateway/src/DbDataGateway.Server/DbDataGateway.Server.csproj", "DbDataRunner/src/DbDataRunner.Server/DbDataRunner.Server.csproj",
            "DbDataSandbox/src/DbDataSandbox/DbDataSandbox.csproj",
            "DbDataRunner/tests/DbDataRunner.Tests/DbDataRunner.Tests.csproj", "Shared/src/DbDataKit.C/DbDataKit.C.csproj", "DbDataOdbcProxy/src/DbDataOdbcProxy/DbDataOdbcProxy.csproj"]) + "</Solution>\n",
        "Shared/DbDataKit.Shared.slnx": "<Solution>\n  <Project Path=\"src/DbDataKit.A/DbDataKit.A.csproj\" />\n"
                                        "  <Project Path=\"src/DbDataKit.B/DbDataKit.B.csproj\" />\n"
                                        "  <Project Path=\"tests/DbDataKit.B.Tests/DbDataKit.B.Tests.csproj\" />\n</Solution>\n",
        "Shared/src/DbDataKit.A/DbDataKit.A.csproj": "<Project>\n  <ItemGroup>\n    <EmbeddedResource Include=\"..\\..\\web\\visuals\\schemas\\*.json\" />\n"
                                                     "    <PackageReference Include=\"Npgsql\" />\n  </ItemGroup>\n</Project>\n",
        "Shared/src/DbDataKit.A/A.cs": "",
        "Shared/src/DbDataKit.B/DbDataKit.B.csproj": "<Project>\n  <ItemGroup>\n    <ProjectReference Include=\"..\\DbDataKit.A\\DbDataKit.A.csproj\" />\n"
                                                     "  </ItemGroup>\n</Project>\n",
        "Shared/tests/DbDataKit.B.Tests/DbDataKit.B.Tests.csproj": "<Project>\n  <ItemGroup>\n    <ProjectReference Include=\"..\\..\\src\\DbDataKit.B\\DbDataKit.B.csproj\" />\n"
                                                                    "  </ItemGroup>\n</Project>\n",
        # a product references a shared library by its short name
        "DbDataSync/src/DbDataSync.Core/DbDataSync.Core.csproj": "<Project>\n  <ItemGroup>\n    <DbDataKitReference Include=\"B\" />  <!-- <DbDataKitReference Include=\"Gone\" /> -->\n"
                                                                 "  </ItemGroup>\n</Project>\n",
        "DbDataSync/Directory.Build.props": "<Project />\n",
        "DbDataGateway/src/DbDataGateway.Server/DbDataGateway.Server.csproj": "<Project>\n  <ItemGroup>\n    <ProjectReference Include=\"$(DbDataKitRoot)src\\DbDataKit.A\\DbDataKit.A.csproj\" />\n"
                                                                             "  </ItemGroup>\n</Project>\n",
        # a program that runs on Windows itself, whose folder is Windows-sensitive as a whole
        "DbDataOdbcProxy/src/DbDataOdbcProxy/DbDataOdbcProxy.csproj": "<Project>\n  <ItemGroup>\n    <DbDataKitReference Include=\"B\" />\n  </ItemGroup>\n</Project>\n",
        "DbDataOdbcProxy/src/DbDataOdbcProxy/Proxy.cs": "",
        # an imported file holds a reference
        "DbDataRunner/src/DbDataRunner.Server/DbDataRunner.Server.csproj": "<Project>\n  <Import Project=\"..\\..\\..\\DbDataSandbox\\beside.targets\" />\n</Project>\n",
        "DbDataSandbox/beside.targets": "<Project>\n  <PropertyGroup>\n    <_Sandbox>$(MSBuildThisFileDirectory)src/DbDataSandbox/DbDataSandbox.csproj</_Sandbox>\n"
                                        "  </PropertyGroup>\n  <ItemGroup>\n    <ProjectReference Include=\"$(_Sandbox)\" />\n  </ItemGroup>\n</Project>\n",
        "DbDataSandbox/src/DbDataSandbox/DbDataSandbox.csproj": "<Project />\n",
        "DbDataSandbox/src/DbDataSandbox/Program.cs": "",
        # a test project that reads documentation, and a project that compiles a Markdown file in
        "DbDataRunner/tests/DbDataRunner.Tests/DbDataRunner.Tests.csproj": "<Project>\n  <ItemGroup>\n    <TestReadsDoc Include=\"..\\..\\docs\\*.md\" />\n"
                                                                          "  </ItemGroup>\n</Project>\n",
        "Shared/src/DbDataKit.C/DbDataKit.C.csproj": "<Project>\n  <ItemGroup>\n    <EmbeddedResource Include=\"templates\\**\\*\" />\n  </ItemGroup>\n</Project>\n",
        "Shared/web/package.json": json.dumps({"workspaces": ["shell", "admin", "visuals"]}),
        "Shared/web/shell/package.json": json.dumps({"name": "@dbdatakit/shell"}),
        "Shared/web/admin/package.json": json.dumps({"name": "@dbdatakit/admin", "dependencies": {"@dbdatakit/shell": "*", "react": "*"}}),
        "Shared/web/visuals/package.json": json.dumps({"name": "@dbdatakit/visuals"}),
    }

    def setUp(self):
        self.root = tempfile.mkdtemp()
        for rel, text in self.FILES.items():
            path = os.path.join(self.root, rel)
            os.makedirs(os.path.dirname(path), exist_ok=True)
            with open(path, "w", encoding="utf-8") as f:
                f.write(text)

    def tearDown(self):
        shutil.rmtree(self.root)

    def run_on(self, *files, labels=()):
        return affected.affected(self.root, files, labels)

    def test_references_are_followed_through_other_projects(self):
        result = self.run_on("Shared/src/DbDataKit.A/A.cs")
        self.assertEqual(sorted(["Shared/src/DbDataKit.A/DbDataKit.A.csproj", "Shared/src/DbDataKit.B/DbDataKit.B.csproj",
                                 "Shared/tests/DbDataKit.B.Tests/DbDataKit.B.Tests.csproj", "DbDataSync/src/DbDataSync.Core/DbDataSync.Core.csproj",
                                 "DbDataGateway/src/DbDataGateway.Server/DbDataGateway.Server.csproj",
                                 "DbDataOdbcProxy/src/DbDataOdbcProxy/DbDataOdbcProxy.csproj"]), result["projects"])
        self.assertTrue(result["suites"]["sync"]["dotnet"])
        self.assertFalse(result["suites"]["sync"]["engines"])
        self.assertFalse(result["suites"]["runner"]["run"])

    def test_a_reference_in_a_comment_is_not_one(self):
        self.assertEqual(["Shared/src/DbDataKit.B/DbDataKit.B.csproj"], affected.Graph(self.root).references["DbDataSync/src/DbDataSync.Core/DbDataSync.Core.csproj"])

    def test_a_reference_in_an_imported_file_counts_and_the_file_is_an_input(self):
        result = self.run_on("DbDataSandbox/src/DbDataSandbox/Program.cs")
        self.assertIn("DbDataRunner/src/DbDataRunner.Server/DbDataRunner.Server.csproj", result["projects"])
        self.assertTrue(result["suites"]["runner"]["dotnet"])
        result = self.run_on("DbDataSandbox/beside.targets")
        self.assertIn("DbDataRunner/src/DbDataRunner.Server/DbDataRunner.Server.csproj", result["changed_projects"])

    def test_a_file_a_project_includes_from_outside_its_folder_changes_it(self):
        result = self.run_on("Shared/web/visuals/schemas/view.schema.json")
        self.assertIn("Shared/src/DbDataKit.A/DbDataKit.A.csproj", result["changed_projects"])
        self.assertIn("visuals", result["changed_web"])

    def test_a_document_a_test_project_says_it_reads_runs_that_project(self):
        result = self.run_on("DbDataRunner/docs/schedule.md")
        self.assertEqual(["DbDataRunner/tests/DbDataRunner.Tests/DbDataRunner.Tests.csproj"], result["projects"])
        self.assertEqual([], result["changed_projects"])
        runner = result["suites"]["runner"]
        self.assertEqual((True, False, False), (runner["dotnet"], runner["engines"], runner["windows"]))
        self.assertEqual({"repo", "runner"}, runs(result))
        self.assertEqual({"repo"}, runs(self.run_on("DbDataRunner/notes.md")))

    def test_markdown_a_project_compiles_in_runs_the_unit_tests_of_what_references_it(self):
        result = self.run_on("Shared/src/DbDataKit.C/templates/new/README.md")
        self.assertEqual(["Shared/src/DbDataKit.C/DbDataKit.C.csproj"], result["projects"])
        self.assertTrue(result["suites"]["shared"]["dotnet"])
        self.assertFalse(result["suites"]["shared"]["engines"])

    def test_a_build_file_changes_every_project_under_its_folder(self):
        result = self.run_on("DbDataSync/Directory.Build.props")
        self.assertEqual(["DbDataSync/src/DbDataSync.Core/DbDataSync.Core.csproj"], result["changed_projects"])
        self.assertTrue(result["suites"]["sync"]["engines"])

    def test_web_packages_select_their_dependents(self):
        result = self.run_on("Shared/web/shell/src/a.ts")
        self.assertEqual(["admin", "shell"], result["web"])
        self.assertTrue(result["suites"]["sync"]["web"])
        self.assertFalse(result["suites"]["sync"]["dotnet"])
        self.assertEqual(["admin", "shell", "visuals"], self.run_on("Shared/web/package-lock.json")["web"])

    def test_a_windows_file_runs_the_windows_legs_of_its_suite(self):
        result = self.run_on("DbDataOdbcProxy/src/DbDataOdbcProxy/Proxy.cs")
        proxy = result["suites"]["odbcproxy"]
        self.assertTrue(proxy["run"] and proxy["windows"] and proxy["engines"])

    def test_a_file_no_rule_places_selects_everything(self):
        result = self.run_on("somewhere/new.txt")
        self.assertIn("somewhere/new.txt", result["everything"])
        self.assertTrue(all(legs["run"] for legs in result["suites"].values()))
        self.assertFalse(result["windows"])

    def test_the_changed_lines_come_from_the_diff_of_each_file(self):
        sys.path.insert(0, os.path.dirname(__file__))
        from gitenv import clean_env, run_git
        from pathlib import Path
        repo = Path(self.root)
        run_git(repo, "init", "-q")
        run_git(repo, "add", "-A")
        run_git(repo, "-c", "user.name=t", "-c", "user.email=t@example.invalid", "commit", "-qm", "base")
        with open(os.path.join(self.root, "Shared/src/DbDataKit.A/A.cs"), "w", encoding="utf-8") as f:
            f.write("class A { bool W => OperatingSystem.IsWindows(); }\n")
        os.remove(os.path.join(self.root, "DbDataOdbcProxy/src/DbDataOdbcProxy/Proxy.cs"))
        run_git(repo, "add", "-A")
        run_git(repo, "-c", "user.name=t", "-c", "user.email=t@example.invalid", "commit", "-qm", "change")
        lines = affected.changed_lines_of("HEAD~1", "HEAD", cwd=self.root, env=clean_env())
        self.assertEqual(["class A { bool W => OperatingSystem.IsWindows(); }"], lines["Shared/src/DbDataKit.A/A.cs"])
        self.assertIn(1, lines.at["Shared/src/DbDataKit.A/A.cs"])
        result = affected.affected(self.root, ["Shared/src/DbDataKit.A/A.cs", "DbDataOdbcProxy/src/DbDataOdbcProxy/Proxy.cs"], changed_lines=lines)
        self.assertTrue(result["suites"]["odbcproxy"]["windows"])

    def test_a_file_of_a_suite_outside_its_projects_selects_that_suite(self):
        result = self.run_on("DbDataSync/tests/fixtures/a.yaml")
        self.assertIsNone(result["everything"])
        self.assertTrue(result["suites"]["sync"]["engines"])
        self.assertFalse(result["suites"]["sync"]["windows"])
        self.assertFalse(result["suites"]["gateway"]["run"])

    def test_the_windows_filter_keeps_the_test_projects_of_the_libraries_a_windows_program_uses(self):
        with open(os.path.join(self.root, "Shared/part.slnf"), "w", encoding="utf-8") as f:
            json.dump({"solution": {"path": "DbDataKit.Shared.slnx", "projects": [
                "src/DbDataKit.A/DbDataKit.A.csproj", "src/DbDataKit.B/DbDataKit.B.csproj", "tests/DbDataKit.B.Tests/DbDataKit.B.Tests.csproj"]}}, f)
        chosen = affected.write_windows_slnf(self.root, "Shared/part.slnf", "Shared/part.slnf")
        self.assertEqual(["tests/DbDataKit.B.Tests/DbDataKit.B.Tests.csproj"], chosen)
        with open(os.path.join(self.root, "Shared/part.slnf"), encoding="utf-8") as f:
            self.assertEqual({"path": "DbDataKit.Shared.slnx", "projects": chosen}, json.load(f)["solution"])

    def test_the_solution_filter_lists_the_affected_projects_of_one_solution(self):
        result = self.run_on("Shared/src/DbDataKit.B/B.cs")
        count = affected.write_slnf(result, "Shared/DbDataKit.Shared.slnx", "Shared/affected.slnf", self.root)
        self.assertEqual(2, count)
        with open(os.path.join(self.root, "Shared/affected.slnf"), encoding="utf-8") as f:
            data = json.load(f)
        self.assertEqual({"solution": {"path": "DbDataKit.Shared.slnx",
                                       "projects": ["src/DbDataKit.B/DbDataKit.B.csproj", "tests/DbDataKit.B.Tests/DbDataKit.B.Tests.csproj"]}}, data)
        self.assertEqual(0, affected.write_slnf(self.run_on("DbDataSandbox/src/DbDataSandbox/Program.cs"), "Shared/DbDataKit.Shared.slnx",
                                                "Shared/affected.slnf", self.root))

    def test_the_command_writes_the_answer_for_a_workflow(self):
        out = os.path.join(self.root, "out.txt")
        summary = os.path.join(self.root, "summary.md")
        os.environ["GITHUB_OUTPUT"], os.environ["GITHUB_STEP_SUMMARY"] = out, summary
        try:
            with open(os.devnull, "w") as quiet:
                stdout, sys.stdout = sys.stdout, quiet
                try:
                    affected.main(["--root", self.root, "--files", "Shared/src/DbDataKit.A/A.cs", "--github-output"])
                finally:
                    sys.stdout = stdout
        finally:
            del os.environ["GITHUB_OUTPUT"], os.environ["GITHUB_STEP_SUMMARY"]
        with open(out, encoding="utf-8") as f:
            lines = dict(line.rstrip("\n").split("=", 1) for line in f)
        self.assertEqual("true", lines["tier2"])
        self.assertTrue(json.loads(lines["suites"])["gateway"]["run"])
        with open(summary, encoding="utf-8") as f:
            self.assertIn("| gateway | yes | yes |", f.read())


class WorkflowTests(unittest.TestCase):
    def read(self, name):
        with open(os.path.join(WORKFLOWS, name), encoding="utf-8") as f:
            return f.read()

    def test_only_the_pull_request_workflow_starts_on_a_pull_request(self):
        # delete-merged-branch.yml acts on a pull request that closed; it tests nothing
        allowed = {"pull-request.yml", "delete-merged-branch.yml"}
        for name in sorted(os.listdir(WORKFLOWS)):
            if name.endswith(".yml") and name not in allowed:
                self.assertNotRegex(self.read(name), r"(?m)^  pull_request(_target)?:", name)
        self.assertRegex(self.read("pull-request.yml"), r"(?m)^  pull_request:\n    branches: \[dev\]\n")

    def test_the_pull_request_workflow_calls_every_suite_with_its_selection(self):
        text = self.read("pull-request.yml")
        for name, suite in affected.SUITES.items():
            key = f"['{name}']" if "-" in name else f".{name}"
            block = re.search(rf"(?ms)^  {re.escape('checks' if name == 'repo' else name)}:\n(.*?)(?=^  \S|\Z)", text)
            self.assertIsNotNone(block, name)
            self.assertIn(f"uses: ./.github/workflows/{suite.workflow}", block.group(1), name)
            self.assertIn(f"fromJSON(needs.affected.outputs.suites){key}", block.group(1), name)
            called = self.read(suite.workflow)
            self.assertRegex(called, r"(?ms)^  workflow_call:\n    inputs:\n      selection:", suite.workflow)
        self.assertIn("uses: ./.github/workflows/planning-wip.yml", text)
        self.assertRegex(self.read("planning-wip.yml"), r"(?m)^  workflow_call:")

    def test_the_product_suites_hand_the_selection_to_their_changes_job(self):
        for name, suite in affected.SUITES.items():
            text = self.read(suite.workflow)
            if "_changes.yml" in text:
                self.assertIn("      selection: ${{ inputs.selection }}\n", text, suite.workflow)


class DpapiMark(unittest.TestCase):
    def test_a_dpapi_call_in_the_gateway_runs_its_windows_leg(self):
        line = "        var bytes = ProtectedData.Protect(data, null, DataProtectionScope.LocalMachine);"
        self.assertTrue(affected.PLATFORM_LINE.search(line))


if __name__ == "__main__":
    unittest.main()
