using DbDataKit.Testing.State;
using DbDataKit.Web.Trust;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using DbDataKit.Config.Git;
using DbDataKit.Outbound;
using DbDataWorkspace.Server;
using LibGit2Sharp;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace DbDataWorkspace.Tests;

/// <summary>
/// The Workspace server's outbound list (the <c>outbound:</c> setting of <c>workspace.yaml</c> in its copy of the console's configuration): a package source and a project's git remote are listed, so a package source answers through the
/// server's gate and a git fetch works; a call to a Runner's address is refused before it connects and written to the management audit with the destination and the operation, never the path.
/// </summary>
[Collection(ServerCollection.Name)]
public sealed class WorkspaceOutboundTests
{
    private const string RunnerAddress = "https://runner.internal:7840/api/v1/runs?channel=prod";

    [Fact]
    public async Task A_call_to_a_Runner_is_refused_and_audited()
    {
        await using var server = await WorkspaceHarness.StartAsync(outbound: ["https://api.nuget.org", "ssh://github.com"]);
        using var http = new HttpClient(server.Outbound.CreateHttpHandler("runner.call", NoProxy()));

        var failure = await Assert.ThrowsAsync<HttpRequestException>(() => http.GetAsync(RunnerAddress));
        var refused = Assert.IsType<OutboundRefusedException>(failure.InnerException);
        Assert.Equal("workspace", refused.Service);
        Assert.Equal(new OutboundDestination("runner.internal", 7840), refused.Destination);
        Assert.Throws<OutboundRefusedException>(() => server.Outbound.Check("runner.call", new Uri(RunnerAddress)));

        var audited = server.Audit().Where(e => e.Command == WorkspaceOutbound.AuditCommand).ToList();
        Assert.Equal(2, audited.Count);
        Assert.All(audited, e =>
        {
            Assert.Equal("runner.internal:7840", e.Target);
            Assert.Equal("refused: runner.call", e.Outcome);
            Assert.Equal("dbdatakit-workspace", e.UserId);
        });
        // the address's path is never in the audit, and the audit is in the state: no file is written
        Assert.DoesNotContain(audited, e => e.Target!.Contains("/api/v1/runs", StringComparison.Ordinal) || e.Outcome.Contains("/api/v1/runs", StringComparison.Ordinal));
        Assert.False(File.Exists(Path.Combine(server.Directory, "management-audit.log")));
    }

    /// <summary>The console's page of the Workspace reads the list and changes it on the management API; the change is committed to workspace.yaml of the server's copy, in the person's name, and used at once.</summary>
    [Fact]
    public async Task The_list_is_read_and_changed_on_the_management_API()
    {
        await using var server = await WorkspaceHarness.StartAsync(outbound: ["https://api.nuget.org"]);

        var (read, body) = await server.AsAda(HttpMethod.Get, "/api/v1/outbound");
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        Assert.Equal(["https://api.nuget.org"], body!["entries"]!.AsArray().Select(e => (string)e!));

        var (refused, _) = await server.AsAda(HttpMethod.Put, "/api/v1/outbound", """{"entries": ["ssh://github.com"]}""");
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);

        var (changed, after) = await server.AsAdmin(HttpMethod.Put, "/api/v1/outbound", """{"entries": ["https://api.nuget.org", "ssh://github.com"]}""");
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        Assert.Equal(2, after!["entries"]!.AsArray().Count);
        server.Outbound.CheckGitRemote("git.fetch", "git@github.com:org/repo.git");
        var copy = WorkspaceConfig.Copy(server.Settings.Volume);
        Assert.Equal(["https://api.nuget.org", "ssh://github.com"], new DbDataKit.Web.Trust.GroupOutboundList(WorkspaceConfig.Open(copy)).Load().Entries);
        Assert.Contains("ssh://github.com", File.ReadAllText(Path.Combine(server.Settings.Volume, WorkspaceConfig.FileName)));
        Assert.Contains(copy.Recorded(), c => c.Paths.Contains(WorkspaceConfig.FileName));
        Assert.Contains(server.Audit(), e => e.Command == DbDataKit.Web.Trust.OutboundApi.SetVerb && e.Outcome == "ok" && e.UserId == "root");
    }

    /// <summary>
    /// The console sends the server's part of its repository: a workspace.yaml with a list is applied and used at once; a file that does not read, or one the
    /// server's part does not hold, is refused with the file and the line named, and the copy keeps what it had.
    /// </summary>
    [Fact]
    public async Task The_console_sends_the_server_s_part_and_a_wrong_file_is_refused()
    {
        await using var server = await WorkspaceHarness.StartAsync();
        Assert.False(server.Outbound.List.Restricted);

        async Task<string> Part(string file, string text, string commit)
        {
            var (read, status) = await server.AsAdmin(HttpMethod.Get, DbDataKit.Config.Git.ConfigCopyApi.Route);
            Assert.Equal(HttpStatusCode.OK, read.StatusCode);
            var files = new Dictionary<string, string> { [file] = text };
            return new System.Text.Json.Nodes.JsonObject
            {
                ["commit"] = commit, ["digest"] = DbDataKit.Config.Git.LocalConfigCopy.Digest(files), ["basis"] = (string)status!["local_digest"]!, ["from"] = "console-1",
                ["files"] = new System.Text.Json.Nodes.JsonObject([.. files.Select(f => KeyValuePair.Create(f.Key, (System.Text.Json.Nodes.JsonNode?)f.Value))]),
            }.ToJsonString();
        }

        var part = await Part(WorkspaceConfig.FileName, "schema: workspace/1\noutbound:\n  - https://api.nuget.org\n", new string('a', 40));
        var (applied, _) = await server.AsAdmin(HttpMethod.Put, DbDataKit.Config.Git.ConfigCopyApi.Route, part);
        Assert.Equal(HttpStatusCode.OK, applied.StatusCode);
        Assert.True(server.Outbound.List.Restricted);
        Assert.Throws<OutboundRefusedException>(() => server.Outbound.Check("runner.call", new Uri(RunnerAddress)));

        var before = File.ReadAllText(Path.Combine(server.Settings.Volume, WorkspaceConfig.FileName));
        foreach (var (file, text, expected) in new[]
        {
            (WorkspaceConfig.FileName, "schema: workspace/1\nrequire_signatures: true\n", "require_signatures"),
            (WorkspaceConfig.FileName, "schema: workspace/1\noutbound:\n  - https://api.nuget.org/v3/index.json\n", "https://api.nuget.org/v3/index.json"),
            (WorkspaceConfig.FileName, "schema: runner/2\n", "workspace/1"),
            ("runner.yaml", "schema: runner/2\n", "runner.yaml"),
        })
        {
            var (refused, body) = await server.AsAdmin(HttpMethod.Put, DbDataKit.Config.Git.ConfigCopyApi.Route, await Part(file, text, new string('b', 40)));
            Assert.False(refused.IsSuccessStatusCode, $"{file}: {text}");
            Assert.Contains(expected, (string?)body!["error"]);
        }
        Assert.Equal(before, File.ReadAllText(Path.Combine(server.Settings.Volume, WorkspaceConfig.FileName)));

        var (forbidden, _) = await server.AsAda(HttpMethod.Put, DbDataKit.Config.Git.ConfigCopyApi.Route, part);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        Assert.Contains(server.Audit(), e => e.Command == DbDataKit.Config.Git.ConfigCopyApi.ApplyVerb && e.Outcome == "ok");
    }

    /// <summary>A list an earlier release kept in the server's state is removed from it at the start and logged with its value; the server reads only its copy.</summary>
    [Fact]
    public void A_list_left_in_the_state_is_removed_and_logged()
    {
        using var state = TestStateDatabase.Create();
        var directory = Directory.CreateTempSubdirectory("ddw-outbound-").FullName;
        try
        {
            var settings = new DbDataKit.Web.Trust.GroupSettings(WorkspaceState.Open(directory, state.ResolvedSettings));
            settings.Put(DbDataKit.Web.Trust.GroupOutboundList.Setting, """{"entries":["https://api.nuget.org"]}""");
            var log = new List<string>();
            using var app = WorkspaceServer.Build(new WorkspaceSettings(directory, new Uri("https://127.0.0.1:0")) { State = state.ResolvedSettings }, WorkspaceServer.Certificate(directory), log.Add);
            Assert.Null(settings.Get(DbDataKit.Web.Trust.GroupOutboundList.Setting));
            Assert.Contains(log, l => l.Contains("https://api.nuget.org", StringComparison.Ordinal) && l.Contains(WorkspaceConfig.FileName, StringComparison.Ordinal));
        }
        finally
        {
            try { Directory.Delete(directory, true); } catch (IOException) { }
        }
    }

    [Fact]
    public async Task A_server_without_a_list_connects_anywhere_and_a_line_left_in_server_yaml_stops_the_start()
    {
        await using (var open = await WorkspaceHarness.StartAsync())
        {
            Assert.False(open.Outbound.List.Restricted);
            open.Outbound.Check("runner.call", new Uri(RunnerAddress));
        }

        using var state = TestStateDatabase.Create();
        var directory = Directory.CreateTempSubdirectory("ddw-outbound-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(directory, "server.yaml"), "outbound:\n  - https://api.nuget.org\n");
            var failure = Assert.Throws<OutboundSettingsException>(() => WorkspaceServer.Build(new WorkspaceSettings(directory, new Uri("https://127.0.0.1:0")) { State = state.ResolvedSettings }, WorkspaceServer.Certificate(directory), _ => { }));
            Assert.Contains("server.yaml", failure.Message);
            Assert.Contains("dbdatakit-workspace outbound set", failure.Message);
        }
        finally
        {
            try { Directory.Delete(directory, true); } catch (IOException) { }
        }
    }

    /// <summary>A NuGet feed on this machine, listed by its address: its service index and a package's versions are read through the server's gate, the way a restore starts.</summary>
    [Fact]
    public async Task A_listed_package_source_answers_through_the_gate()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var feed = builder.Build();
        feed.MapGet("/v3/index.json", (HttpContext context) => Results.Json(new
        {
            version = "3.0.0",
            resources = new[] { new Dictionary<string, string> { ["@id"] = $"{context.Request.Scheme}://{context.Request.Host}/v3-flatcontainer/", ["@type"] = "PackageBaseAddress/3.0.0" } },
        }));
        feed.MapGet("/v3-flatcontainer/{id}/index.json", (string id) => Results.Json(new { versions = new[] { "1.0.0", "1.1.0" } }));
        await feed.StartAsync();
        var address = new Uri(feed.Urls.First());

        await using var server = await WorkspaceHarness.StartAsync(outbound: [$"http://127.0.0.1:{address.Port}", "ssh://github.com"]);
        using var http = new HttpClient(server.Outbound.CreateHttpHandler("package.fetch", NoProxy()));

        var index = await http.GetStringAsync(new Uri(address, "/v3/index.json"));
        Assert.Contains("PackageBaseAddress/3.0.0", index);
        Assert.Contains("1.1.0", await http.GetStringAsync(new Uri(address, "/v3-flatcontainer/newtonsoft.json/index.json")));
        Assert.DoesNotContain(server.Audit(), e => e.Command == WorkspaceOutbound.AuditCommand);
    }

    /// <summary>
    /// A project's remote served by <c>git daemon</c> on this machine and listed as <c>git://127.0.0.1:port</c>: the server's gate passes it, and a clone and then a fetch of a new commit work;
    /// the same repository at an address that is not listed is refused before anything connects. Linux only: the daemon is the fixture, and the gate's check is the same code on Windows.
    /// </summary>
    [Fact]
    public async Task A_git_fetch_from_a_listed_remote_works_and_an_unlisted_remote_is_refused()
    {
        if (OperatingSystem.IsWindows()) Assert.Skip("git daemon is the fixture of this test; it is run on Linux.");
        var root = Directory.CreateTempSubdirectory("ddw-outbound-git-").FullName;
        Process? daemon = null;
        try
        {
            var work = Path.Combine(root, "work");
            Repository.Init(work);
            File.WriteAllText(Path.Combine(work, "README.md"), "first\n");
            var who = new Signature("Ada", "ada@example.com", DateTimeOffset.UtcNow);
            using (var repo = new Repository(work))
            {
                Commands.Stage(repo, "*");
                repo.Commit("first", who, who);
            }
            var served = Path.Combine(root, "served");
            Directory.CreateDirectory(served);
            Repository.Clone(work, Path.Combine(served, "project.git"), new CloneOptions { IsBare = true });

            var port = TestPorts.Free();
            daemon = Process.Start(new ProcessStartInfo("git", ["daemon", "--reuseaddr", "--export-all", "--listen=127.0.0.1", $"--port={port}", $"--base-path={served}", served])
            {
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                UseShellExecute = false,
            })!;
            await WaitForPortAsync(port);

            await using var server = await WorkspaceHarness.StartAsync(outbound: ["https://api.nuget.org", $"git://127.0.0.1:{port}"]);
            var remote = $"git://127.0.0.1:{port}/project.git";
            var clone = Path.Combine(root, "clone");

            server.Outbound.CheckGitRemote("git.fetch", remote);
            Assert.True(GitRemote.CloneOrUpdate(remote, null, clone).Cloned);

            File.WriteAllText(Path.Combine(work, "README.md"), "second\n");
            using (var repo = new Repository(work))
            {
                Commands.Stage(repo, "*");
                repo.Commit("second", who, who);
                repo.Network.Remotes.Add("served", Path.Combine(served, "project.git"));
                repo.Network.Push(repo.Network.Remotes["served"], $"{repo.Head.CanonicalName}:{repo.Head.CanonicalName}");
            }
            server.Outbound.CheckGitRemote("git.fetch", remote);
            var fetched = GitRemote.CloneOrUpdate(remote, null, clone);
            Assert.False(fetched.Cloned);
            Assert.Equal("second\n", File.ReadAllText(Path.Combine(clone, "README.md")).ReplaceLineEndings("\n"));

            var refused = Assert.Throws<OutboundRefusedException>(() => server.Outbound.CheckGitRemote("git.fetch", $"git://localhost:{port}/project.git"));
            Assert.Equal(new OutboundDestination("localhost", port), refused.Destination);
            Assert.Contains(server.Audit(), e => e.Command == WorkspaceOutbound.AuditCommand && e.Target == $"localhost:{port}" && e.Outcome == "refused: git.fetch");
        }
        finally
        {
            if (daemon is not null)
            {
                try { daemon.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                await daemon.WaitForExitAsync();
                daemon.Dispose();
            }
            foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
            try { Directory.Delete(root, true); } catch (IOException) { }
        }
    }

    /// <summary>A handler that connects directly: behind a proxy (a machine's HTTPS_PROXY) the gate checks the proxy's address, which is not what these tests are about.</summary>
    private static SocketsHttpHandler NoProxy() => new() { UseProxy = false };

    private static async Task WaitForPortAsync(int port)
    {
        var until = DateTime.UtcNow.AddSeconds(20);
        while (true)
        {
            try
            {
                using var client = new TcpClient();
                await client.ConnectAsync(IPAddress.Loopback, port);
                return;
            }
            catch (SocketException) when (DateTime.UtcNow < until) { await Task.Delay(100); }
        }
    }
}
