using System.Net;
using System.Text.Json.Nodes;
using DbDataKit.Authoring.Server;
using DbDataKit.Runner;
using DbDataKit.Web.Trust;

namespace DbDataWorkspace.Tests;

/// <summary>
/// The <c>integration</c> kind (plan 27a IX20, docs/integrations.md): a new project is a manifest, a job class and a test; a draft, csx or compiled, is checked and built in the server's process with the shared package build, which
/// starts no program and runs none of the integration's code (its tests included); the packages are restored through the server's outbound gate; the package is what the console deploys to a Runner.
/// </summary>
[Collection(ServerCollection.Name)]
public sealed class WorkspaceIntegrationKindTests
{
    private const string Project = "orders-pull";

    private static async Task<string> DraftAsync(WorkspaceHarness server)
    {
        Assert.Equal(HttpStatusCode.Created, (await server.AsAdmin(HttpMethod.Post, "/api/v1/workspaces", new JsonObject { ["id"] = Project, ["kind"] = "integration", ["title"] = "Orders pull" }.ToJsonString())).Response.StatusCode);
        return (string)(await server.AsAda(HttpMethod.Post, $"/api/v1/workspaces/{Project}/drafts", """{"name":"draft"}""")).Body!["id"]!;
    }

    private static async Task<JsonNode> CheckAsync(WorkspaceHarness server, string id) => (await server.AsAda(HttpMethod.Get, $"/api/v1/workspaces/{Project}/drafts/{id}/projects/{Project}/check")).Body!;

    private static async Task Put(WorkspaceHarness server, string id, string path, string content) =>
        Assert.True((await server.AsAda(HttpMethod.Put, $"/api/v1/workspaces/{Project}/drafts/{id}/files/{path}", new JsonObject { ["content"] = content }.ToJsonString())).Response.IsSuccessStatusCode);

    private static async Task<string> Read(WorkspaceHarness server, string id, string path) =>
        (string)(await server.AsAda(HttpMethod.Get, $"/api/v1/workspaces/{Project}/drafts/{id}/files/{path}")).Body!["content"]!;

    private static async Task<JsonNode> BuildAsync(WorkspaceHarness server, string workspace, bool expectSuccess)
    {
        var made = await server.AsAda(HttpMethod.Post, $"/api/v1/workspaces/{Project}/drafts/{workspace}/projects/{Project}/builds");
        Assert.Equal(HttpStatusCode.Accepted, made.Response.StatusCode);
        var build = (string)made.Body!["id"]!;
        for (var i = 0; i < 300; i++)
        {
            var detail = (await server.AsAda(HttpMethod.Get, $"/api/v1/workspaces/{Project}/drafts/{workspace}/projects/{Project}/builds/{build}")).Body!;
            var status = (string)detail["build"]!["status"]!;
            if (status is "succeeded" or "failed") { Assert.Equal(expectSuccess ? "succeeded" : "failed", status); detail["id"] = build; return detail; }
            await Task.Delay(100);
        }
        throw new TimeoutException("the build did not finish");
    }

    [Fact]
    public async Task With_no_sandbox_at_refuse_the_tests_do_not_run_and_the_answer_names_the_setting()
    {
        var root = Directory.CreateTempSubdirectory("ddw-sandbox-").FullName;
        await using var server = await WorkspaceHarness.StartAsync(sandbox: new DbDataKit.Sandbox.SandboxServiceSettings(DbDataKit.Sandbox.SandboxMissing.Refuse, Path.Combine(root, "none.sock"), root));
        var id = await DraftAsync(server);

        var run = (await server.AsAda(HttpMethod.Post, $"/api/v1/workspaces/{Project}/drafts/{id}/projects/{Project}/tests")).Body!;

        Assert.True((string)run["isolation"]! == "refused", run.ToJsonString());
        Assert.False((bool)run["ok"]!);
        Assert.Empty(run["tests"]!.AsArray());
        Assert.Contains("sandbox.missing: allow", (string)run["message"]!);
        Assert.DoesNotContain(server.Audit(), e => e.Command == IntegrationTests.UnsandboxedAuditCommand);
    }

    [Fact]
    public async Task With_no_sandbox_at_allow_the_tests_run_in_the_server_labelled_and_the_run_is_in_the_audit()
    {
        await using var server = await WorkspaceHarness.StartAsync();
        var id = await DraftAsync(server);

        var run = (await server.AsAda(HttpMethod.Post, $"/api/v1/workspaces/{Project}/drafts/{id}/projects/{Project}/tests")).Body!;

        Assert.Equal("unsandboxed-allowed", (string)run["isolation"]!);
        Assert.True((bool)run["ok"]!, run.ToJsonString());
        var test = Assert.Single(run["tests"]!.AsArray())!;
        Assert.Equal("tests/hello.csx", (string)test["file"]!);
        Assert.True((bool)test["passed"]!);
        var entry = Assert.Single(server.Audit(), e => e.Command == IntegrationTests.UnsandboxedAuditCommand);
        Assert.Equal($"{Project}/{id}", entry.Target);
    }

    [Fact]
    public async Task Only_an_integrations_tests_run()
    {
        await using var server = await WorkspaceHarness.StartAsync();
        Assert.Equal(HttpStatusCode.Created, (await server.AsAdmin(HttpMethod.Post, "/api/v1/workspaces", """{"id":"site","kind":"app"}""")).Response.StatusCode);
        var id = (string)(await server.AsAda(HttpMethod.Post, "/api/v1/workspaces/site/drafts", """{"name":"draft"}""")).Body!["id"]!;

        var refused = await server.AsAda(HttpMethod.Post, $"/api/v1/workspaces/site/drafts/{id}/projects/site/tests");

        Assert.Equal(HttpStatusCode.Conflict, refused.Response.StatusCode);
        Assert.Contains("only a Build or an integration project's tests run here", (string)refused.Body!["error"]!);
    }

    [Fact]
    public async Task A_new_integration_project_is_a_manifest_a_job_class_and_a_test_and_its_manifest_is_one_the_runner_reads()
    {
        await using var server = await WorkspaceHarness.StartAsync();
        var id = await DraftAsync(server);

        var files = (await server.AsAda(HttpMethod.Get, $"/api/v1/workspaces/{Project}/drafts/{id}/files")).Body!["files"]!.AsArray().Select(f => (string)f!["path"]!).ToList();
        Assert.Contains("package.yaml", files);
        Assert.Contains("src/hello.csx", files);
        Assert.Contains("tests/hello.csx", files);
        Assert.Contains("bin/", await Read(server, id, ".gitignore"));
        Assert.Contains("Orders pull", await Read(server, id, "README.md"));
        var manifest = PackageManifestReader.Read(await Read(server, id, "package.yaml"));
        Assert.Equal("orders-pull", manifest.Name);
        Assert.Equal("bin/orders-pull.dll", manifest.Launch.Assembly);
        Assert.Equal(["hello"], manifest.Tasks.Select(t => t.Name));
        Assert.Contains("[RunnerTask(\"hello\")]", await Read(server, id, "src/hello.csx"));

        var check = await CheckAsync(server, id);
        Assert.Equal("integration", (string)check["kind"]!);
        Assert.True((bool)check["ok"]!, check.ToJsonString());
        Assert.DoesNotContain("package.lock", (await server.AsAda(HttpMethod.Get, $"/api/v1/workspaces/{Project}/drafts/{id}/files")).Body!.ToJsonString());   // a check writes nothing into the draft
    }

    [Fact]
    public async Task A_source_that_does_not_compile_is_a_finding_with_its_file_and_line_and_the_build_fails()
    {
        await using var server = await WorkspaceHarness.StartAsync();
        var id = await DraftAsync(server);
        await Put(server, id, "src/hello.csx", "namespace Integration;\n// broken\nclass X {\n");

        var finding = (await CheckAsync(server, id))["diagnostics"]!.AsArray().First(d => (string)d!["severity"]! == "error")!;
        Assert.Equal("src/hello.csx", (string)finding["file"]!);
        Assert.Equal(3, (int)finding["line"]!);

        var build = await BuildAsync(server, id, expectSuccess: false);
        Assert.Contains("src/hello.csx", build.ToJsonString());
    }

    /// <summary>
    /// A job class whose constructors write a file and a test script that writes one: the check and the build compile them and run neither, so no file is written on the server, and the build says where the tests run.
    /// </summary>
    [Fact]
    public async Task The_check_and_the_build_run_none_of_the_integrations_code_and_its_tests_are_not_run_here()
    {
        await using var server = await WorkspaceHarness.StartAsync();
        var id = await DraftAsync(server);
        var marker = Path.Combine(Path.GetTempPath(), "ddw-int-ran-" + Guid.NewGuid().ToString("N"));
        var path = marker.Replace("\\", "\\\\");
        await Put(server, id, "src/hello.csx", $$"""
            namespace Integration;

            public static class HelloCounters { public static readonly Counter Greetings = new("greetings"); }

            [RunnerTask("hello")]
            public sealed class Hello : RunnerJob<NoInput, NoProgress, NoSlots>
            {
                static Hello() => File.WriteAllText("{{path}}.static", "ran");
                public Hello() => File.WriteAllText("{{path}}.instance", "ran");
                protected override Task RunAsync(CancellationToken ct) => Task.CompletedTask;
            }
            """);
        await Put(server, id, "tests/hello.csx", $"System.IO.File.WriteAllText(\"{path}.test\", \"ran\");\n");

        Assert.True((bool)(await CheckAsync(server, id))["ok"]!);
        var build = await BuildAsync(server, id, expectSuccess: true);
        var info = build["result"]!["info"]!;
        Assert.Equal("orders-pull", (string)info["package"]!);
        Assert.Equal("hello", (string)info["tasks"]!);
        Assert.Equal("csx", (string)info["language"]!);
        Assert.Equal(IntegrationProjectKind.TestsRunApart, (string)info["tests"]!);
        Assert.Empty(Directory.EnumerateFiles(Path.GetDirectoryName(marker)!, Path.GetFileName(marker) + "*"));
    }

    [Fact]
    public async Task A_compiled_project_is_built_in_the_servers_process_from_its_cs_files_with_no_sdk()
    {
        await using var server = await WorkspaceHarness.StartAsync();
        var id = await DraftAsync(server);
        // the template's src/hello.csx stays: a project with a project file compiles its .cs files only
        await Put(server, id, "src/Orders.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <Nullable>enable</Nullable>
                <ImplicitUsings>enable</ImplicitUsings>
              </PropertyGroup>
              <ItemGroup>
                <PackageReference Include="DbDataKit.Jobs" Version="1.0.0" />
                <Using Include="DbDataKit.Jobs" />
              </ItemGroup>
            </Project>
            """);
        // C# 14, the language of .NET 10: an extension block and the field keyword
        await Put(server, id, "src/Hello.cs", """
            namespace Orders;

            public static class Words
            {
                extension(string text) { public int Twice => text.Length * 2; }
            }

            [RunnerTask("hello")]
            public sealed class Hello : RunnerJob<NoInput, NoProgress, NoSlots>
            {
                public string Name { get; set => field = value.Trim(); } = "orders";
                protected override Task RunAsync(CancellationToken ct) => Task.FromResult(Name.Twice);
            }
            """);
        await Put(server, id, "package.yaml", (await Read(server, id, "package.yaml")).Replace("bin/orders-pull.dll", "bin/Orders.dll").Replace("Integration.Hello", "Orders.Hello"));
        var check = await CheckAsync(server, id);
        Assert.True((bool)check["ok"]!, check.ToJsonString());

        var build = await BuildAsync(server, id, expectSuccess: true);
        var info = build["result"]!["info"]!;
        Assert.Equal("compiled", (string)info["language"]!);
        Assert.Equal("hello", (string)info["tasks"]!);
    }

    [Fact]
    public async Task A_project_file_that_needs_msbuild_is_refused_naming_the_element_and_its_line()
    {
        await using var server = await WorkspaceHarness.StartAsync();
        var id = await DraftAsync(server);
        await Put(server, id, "src/Orders.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>\n  <Target Name=\"Stamp\" BeforeTargets=\"Build\" />\n</Project>\n");
        var finding = (await CheckAsync(server, id))["diagnostics"]!.AsArray().First(d => (string)d!["severity"]! == "error")!;
        Assert.Equal("DBD-INT-PROJECT", (string)finding["code"]!);
        Assert.Equal("src/Orders.csproj", (string)finding["file"]!);
        Assert.Equal(3, (int)finding["line"]!);
        Assert.Contains("<Target> needs MSBuild", (string)finding["message"]!);
    }

    /// <summary>A package of the draft comes from nuget.org, which the server's outbound list does not hold: the restore is refused by the gate before anything connects, the check says so, and the refusal is audited.</summary>
    [Fact]
    public async Task A_package_from_a_source_not_on_the_outbound_list_is_refused_at_the_restore_and_audited()
    {
        await using var server = await WorkspaceHarness.StartAsync(outbound: ["ssh://github.com"]);
        var id = await DraftAsync(server);
        await Put(server, id, "src/hello.csx", "#r \"nuget: Humanizer.Core, 2.14.1\"\n" + await Read(server, id, "src/hello.csx"));

        var finding = (await CheckAsync(server, id))["diagnostics"]!.AsArray().First(d => (string)d!["severity"]! == "error")!;
        Assert.Equal("DBD-INT-RESTORE", (string)finding["code"]!);
        Assert.Contains("nuget.restore", (string)finding["message"]!);
        Assert.Contains(server.Audit(), e => e.Command == DbDataWorkspace.Server.WorkspaceOutbound.AuditCommand && e.Outcome == "refused: " + DbDataKit.Outbound.OutboundReasons.NuGetRestoreOperation);
    }

    /// <summary>A dependency of the draft's downloaded-dependencies.yaml comes from a host the server's outbound list does not hold: the download is refused by the gate before anything connects, the check names the dependency at its line, and the refusal is audited as its own operation.</summary>
    [Fact]
    public async Task A_downloaded_dependency_from_a_host_not_on_the_outbound_list_is_refused_at_its_line_and_audited()
    {
        await using var server = await WorkspaceHarness.StartAsync(outbound: ["ssh://github.com"]);
        var id = await DraftAsync(server);
        await Put(server, id, "downloaded-dependencies.yaml", $"schema: downloaded-dependencies/1\ndependencies:\n  - name: fontconfig\n    url: https://downloads.example.org/fontconfig.tar.gz\n    sha256: {new string('a', 64)}\n");

        var finding = (await CheckAsync(server, id))["diagnostics"]!.AsArray().First(d => (string)d!["severity"]! == "error")!;
        Assert.Equal("DBD-INT-DOWNLOAD", (string)finding["code"]!);
        Assert.Equal("downloaded-dependencies.yaml", (string)finding["file"]!);
        Assert.Equal(3, (int)finding["line"]!);
        Assert.Contains("The downloaded dependency fontconfig could not be downloaded from https://downloads.example.org/fontconfig.tar.gz", (string)finding["message"]!);
        Assert.Contains(server.Audit(), e => e.Command == DbDataWorkspace.Server.WorkspaceOutbound.AuditCommand && e.Outcome == "refused: " + DbDataKit.Outbound.OutboundReasons.DependencyDownloadOperation);
    }

    [Fact]
    public async Task An_integration_whose_package_brings_native_libraries_is_built_for_the_runners_platform_with_the_natives_beside_its_assemblies()
    {
        // a folder feed with a package of natives only, for two platforms; the Workspace is set to the Runners' platform, which is not the machine's on a Linux test run
        var feed = Directory.CreateTempSubdirectory("ddw-native-feed-").FullName;
        try
        {
            var folder = Directory.CreateDirectory(Path.Combine(feed, "probe.native", "1.0.0")).FullName;
            var nuspec = "<?xml version=\"1.0\"?><package xmlns=\"http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd\"><metadata><id>Probe.Native</id><version>1.0.0</version><authors>t</authors><description>t</description></metadata></package>";
            var nupkg = Path.Combine(folder, "probe.native.1.0.0.nupkg");
            using (var zip = System.IO.Compression.ZipFile.Open(nupkg, System.IO.Compression.ZipArchiveMode.Create))
                foreach (var (path, text) in new[] { ("Probe.Native.nuspec", nuspec), ("runtimes/win-x64/native/probe_native.dll", "windows"), ("runtimes/linux-x64/native/libprobe_native.so", "linux") })
                    using (var entry = new StreamWriter(zip.CreateEntry(path).Open())) entry.Write(text);
            File.WriteAllText(Path.Combine(folder, "probe.native.nuspec"), nuspec);
            File.WriteAllText(nupkg + ".sha512", DbDataKit.Scripting.PackageStore.HashOf(nupkg));

            await using var server = await WorkspaceHarness.StartAsync(integrationSources: [feed], runnerPlatform: "win-x64");
            var id = await DraftAsync(server);
            await Put(server, id, "src/hello.csx", "#r \"nuget: Probe.Native, 1.0.0\"\n" + await Read(server, id, "src/hello.csx"));
            var build = await BuildAsync(server, id, expectSuccess: true);

            var builds = $"/api/v1/workspaces/{Project}/drafts/{id}/projects/{Project}/builds/{(string)build["id"]!}";
            var item = Assert.Single((await server.AsAda(HttpMethod.Get, builds + "/contents")).Body!["items"]!.AsArray())!;
            var files = item["files"]!.AsArray().Select(f => ((string)f!["path"]!, (string)f["sha256"]!)).ToList();
            Assert.Contains(files, f => f.Item1.EndsWith("files/bin/probe_native.dll", StringComparison.Ordinal));
            Assert.DoesNotContain(files, f => f.Item1.EndsWith("libprobe_native.so", StringComparison.Ordinal));
            var manifest = files.Single(f => f.Item1.EndsWith("package.yaml", StringComparison.Ordinal));
            var (response, _) = await server.Send("ada", ServerRole.Viewer, HttpMethod.Get, builds + "/files/" + manifest.Item2);
            Assert.Contains("platform: win-x64", await response.Content.ReadAsStringAsync());
        }
        finally
        {
            Directory.Delete(feed, recursive: true);
        }
    }

    [Fact]
    public async Task A_built_integration_is_one_package_for_a_runner_that_the_console_reads_from_its_contents()
    {
        await using var server = await WorkspaceHarness.StartAsync();
        var id = await DraftAsync(server);
        var build = await BuildAsync(server, id, expectSuccess: true);

        var contents = (await server.AsAda(HttpMethod.Get, $"/api/v1/workspaces/{Project}/drafts/{id}/projects/{Project}/builds/{(string)build["id"]!}/contents")).Body!;
        var item = Assert.Single(contents["items"]!.AsArray())!;
        Assert.Equal(("runner", "package"), ((string)item["product"]!, (string)item["what"]!));
        Assert.Contains(item["files"]!.AsArray(), f => ((string)f!["path"]!).EndsWith("bin/orders-pull.dll", StringComparison.Ordinal));
    }
}
