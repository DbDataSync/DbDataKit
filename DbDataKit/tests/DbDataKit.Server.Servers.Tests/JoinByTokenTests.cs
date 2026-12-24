using DbDataKit.Cli;
using DbDataKit.State;
using DbDataKit.Web.Trust;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using EngineNames = DbDataKit.Dialect.EngineNames;

namespace DbDataKit.Server.Servers.Tests;

/// <summary>
/// Servers join the console by the command it prints, with the real programs: a console in this process (its state on SQL Server or PostgreSQL,
/// where the join tokens are rows of the <c>trust</c> module), and a Gateway, a Runner and a Workspace started from their built output. Each runs
/// <c>pair</c> with the command <c>dbdatakit-console setup invite</c> printed and then starts; it joins at its start, the console lists it at the address and with
/// the certificate it reported, and the console's calls to it succeed through that pin. The same token used again is refused, and the server's start
/// fails at the join step saying so.
/// </summary>
public sealed class JoinByTokenTests
{
    public static TheoryData<string> Engines => [EngineNames.SqlServer, EngineNames.Postgres];

    private static string Workspace
    {
        get
        {
            var path = Path.Combine(Programs.RepositoryRoot, "DbDataWorkspace/src/DbDataWorkspace.Server", "bin", new DirectoryInfo(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory)).Parent!.Name, "net10.0", "dbdatakit-workspace.dll");
            Assert.True(File.Exists(path), $"{path} is not built. Build it first: dotnet build DbDataWorkspace/src/DbDataWorkspace.Server");
            return path;
        }
    }

    /// <summary>The port the console's listener for peers is bound on: a console started on port 0 binds it on a port of its own.</summary>
    internal static int PeersPort(WebApplication console) => console.Services.GetRequiredService<ConsolePeersListener>().Port;

    /// <summary>The address of the console's listener for peers, for <c>setup invite --peers-url</c>.</summary>
    internal static string PeersUrl(Uri consoleUrl, int peers) => new UriBuilder(consoleUrl.GetLeftPart(UriPartial.Authority)) { Port = peers }.Uri.GetLeftPart(UriPartial.Authority);

    /// <summary>What <c>setup invite</c> printed: the arguments of the <c>pair</c> command after the program's name.</summary>
    internal static async Task<string[]> InviteAsync(NounRouter console, string directory, Uri consoleUrl, int peers, string product)
    {
        var (output, error) = (new StringWriter(), new StringWriter());
        var exit = await console.RunAsync(["setup", "invite", product, "--url", consoleUrl.GetLeftPart(UriPartial.Authority), "--peers-url", PeersUrl(consoleUrl, peers), "--repo", directory], new CliContext(output, error, TextReader.Null));
        Assert.True(exit == 0, $"setup invite {product} exited {exit}:\n{output}\n{error}");
        var line = output.ToString().Split('\n').Select(l => l.Trim()).Single(l => l.StartsWith(ConsoleJoins.Products[product] + " pair ", StringComparison.Ordinal));
        return line.Split(' ', StringSplitOptions.RemoveEmptyEntries)[1..];
    }

    internal static async Task<RegisteredInstance> ListedAsync(InstanceRegistry registry, Func<RegisteredInstance, bool> which, RealProcess process)
    {
        var until = DateTime.UtcNow + TimeSpan.FromSeconds(90);
        while (DateTime.UtcNow < until)
        {
            if (registry.All().FirstOrDefault(which) is { } found) return found;
            await Task.Delay(250);
        }
        Assert.Fail($"The server was not listed by the console within 90 s:\n{process.Output}");
        return null!;
    }

    /// <summary>Waits until every kind <paramref name="server"/> lists trusts <paramref name="keyId"/> (the console's pass retries until the server holds the console as a client).</summary>
    private static async Task TrustedAsync(ConsoleRelay relay, RegisteredInstance server, string keyId, RealProcess process)
    {
        var said = "";
        for (var until = DateTime.UtcNow + TimeSpan.FromSeconds(90); DateTime.UtcNow < until; await Task.Delay(500))
        {
            var (status, body) = await relay.CallAsConsoleAsync(server, ServerRole.Viewer, HttpMethod.Get, "/api/v1/trust", null, default);
            said = $"{status} {body?.ToJsonString()}";
            if (status != 200 || body?["kinds"] is not System.Text.Json.Nodes.JsonArray kinds || kinds.Count == 0) continue;
            if (kinds.All(k => k!["keys"]!.AsArray().Any(key => (string?)key!["key_id"] == keyId && !(bool)key["revoked"]!))) return;
        }
        Assert.Fail($"{server.Name} did not trust the console's publisher key within 90 s; it answered {said}\n{process.Output}");
    }

    /// <summary>Publishes a version signed with the console's publisher key to the Runner, with signatures required there, as an administrator of the console through its relay.</summary>
    private static async Task SignedVersionVerifiesAsync(WebApplication console, ConsoleRelay relay, RegisteredInstance runner, ConsoleSigningKey key)
    {
        var person = console.Services.GetRequiredService<IUserAccounts>().CreateUser("Ana", null);
        using (var required = await relay.SendAsAsync(runner, person.Id, person.DisplayName, HttpMethod.Put, "api/v1/settings/require_signatures",
            System.Net.Http.Json.JsonContent.Create(new { value = true }), default))
            Assert.True(required.IsSuccessStatusCode, await required.Content.ReadAsStringAsync());
        var dll = System.Text.Encoding.UTF8.GetBytes("a stand-in assembly");
        var sha = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(dll));
        using (var upload = await relay.SendAsAsync(runner, person.Id, person.DisplayName, HttpMethod.Put, $"api/v1/artifacts/{sha}", new ByteArrayContent(dll), default))
            Assert.True(upload.IsSuccessStatusCode, await upload.Content.ReadAsStringAsync());
        const string manifest = "schema: package/1\nname: signed\nlaunch: { kind: assembly, assembly: DbDataKit.Runner.TestPackage.dll }\n"
            + "built_against: { dotnet: \"10.0\", jobs: \"1\", protocol: dbdatakit.runner.v1 }\ntasks:\n  - name: ok\n    entry: { type: T }\n";
        var signature = DbDataKit.State.Api.DefinitionSigning.Sign(key, "integration", "signed", manifest, [new ArtifactRef("DbDataKit.Runner.TestPackage.dll", sha, dll.Length, null)]);
        using var publish = await relay.SendAsAsync(runner, person.Id, person.DisplayName, HttpMethod.Put, "api/v1/definitions/integration/signed",
            System.Net.Http.Json.JsonContent.Create(new { manifest, channel = "dev", mode = "stage", artifacts = new[] { new { path = "DbDataKit.Runner.TestPackage.dll", sha256 = sha, size = dll.Length } }, signature }), default);
        var answer = System.Text.Json.Nodes.JsonNode.Parse(await publish.Content.ReadAsStringAsync());
        Assert.True(publish.IsSuccessStatusCode, answer?.ToJsonString());
        Assert.Equal("verified", (string?)answer!["signature"]);
    }

    [Theory, MemberData(nameof(Engines))]
    public async Task A_Gateway_a_Runner_and_a_Workspace_join_by_their_printed_commands_and_a_reused_token_is_refused(string engine)
    {
        var root = Path.Combine(Path.GetTempPath(), "ddk-e2e-joins-" + Guid.NewGuid().ToString("N")[..8]);
        Func<Task> drop = () => Task.CompletedTask;
        StateDatabase? stateOnEngine = null;
        var environment = new Dictionary<string, string>();
        (var connection, drop) = await ConsoleJoinsRunnerGroupTests.ProvisionAsync(engine);
        environment["DBDATAKIT_STATE_SERVER_ENGINE"] = engine;
        environment["DBDATAKIT_STATE_SERVER_CONNECTION"] = connection;

        var started = new List<RealProcess>();
        WebApplication? console = null;
        try
        {
            var consoleDirectory = Path.Combine(root, "console");
            var state = new StateSettings(engine, connection);
            console = TestConsole.Build(new ConsoleSettings(consoleDirectory, new Uri("https://localhost:0"), State: state), ConsoleHost.Certificate(consoleDirectory), _ => { }, webRoot: Path.Combine(consoleDirectory, "none"));
            await console.StartAsync();
            var consoleUrl = new Uri(new Uri(console.Urls.First()).GetLeftPart(UriPartial.Authority).Replace("localhost", "127.0.0.1", StringComparison.Ordinal));
            stateOnEngine = console.Services.GetRequiredService<StateDatabase>();
            Assert.Equal(engine == EngineNames.SqlServer ? StateEngineIds.SqlServer : StateEngineIds.Postgres, stateOnEngine.Dialect.Engine);
            var cli = ConsoleCli.Router(name => environment.GetValueOrDefault(name) ?? Environment.GetEnvironmentVariable(name));
            var registry = console.Services.GetRequiredService<InstanceRegistry>();
            var instances = console.Services.GetRequiredService<ConsoleInstances>();

            // the Runner: pair, then start; it joins at its start
            var runnerDirectory = Path.Combine(root, "runner");
            Directory.CreateDirectory(runnerDirectory);
            var runnerPair = await InviteAsync(cli, consoleDirectory, consoleUrl, JoinByTokenTests.PeersPort(console!), "runner");
            var said = await RealProcess.RunAsync(Programs.Runner, [.. runnerPair, "--repo", runnerDirectory]);
            Assert.Contains("Start the server to join: dbdatakit-runner server run --repo", said);
            var (runner, runnerUrl) = await RealProcess.StartRunnerAsync(Programs.Runner, runnerDirectory);
            started.Add(runner);
            var runnerListed = await ListedAsync(registry, i => i.Url.Port == runnerUrl.Port, runner);
            // the console lists the server before it answers the join; the server deletes its request once it has the answer
            for (var wait = 0; wait < 120 && File.Exists(Path.Combine(runnerDirectory, JoinRequestFile.FileName)); wait++) await Task.Delay(250);
            Assert.False(File.Exists(Path.Combine(runnerDirectory, JoinRequestFile.FileName)));

            // the Workspace
            var workspaceDirectory = Path.Combine(root, "workspace");
            Directory.CreateDirectory(workspaceDirectory);
            await RealProcess.RunAsync(Workspace, [.. await InviteAsync(cli, consoleDirectory, consoleUrl, JoinByTokenTests.PeersPort(console!), "workspace"), "--repo", workspaceDirectory]);
            var (workspace, workspaceUrl) = await RealProcess.StartOnFreePortsAsync(
                () => new Uri($"https://127.0.0.1:{Programs.FreePort()}"),
                url => RealProcess.Start(Workspace, ["server", "run", "--repo", workspaceDirectory, "--listen", url.AbsoluteUri.TrimEnd('/')]),
                url => new Uri(url, "/health"),
                TimeSpan.FromSeconds(90));
            started.Add(workspace);
            var workspaceListed = await ListedAsync(registry, i => i.Url.Port == workspaceUrl.Port, workspace);

            // the Gateway: the console calls it back on its management listener
            var gatewayDirectory = Path.Combine(root, "gateway");
            Directory.CreateDirectory(Path.Combine(gatewayDirectory, "config", "gateway"));
            File.WriteAllText(Path.Combine(gatewayDirectory, "config", "server.yaml"), "schemaVersion: 2\ntls: { mode: selfSigned }\n");
            File.WriteAllText(Path.Combine(gatewayDirectory, "config", "gateway", "auth.yaml"), "jwt:\n  signingKey: servers-e2e-signing-key-0123456789abcdef\n  audience: api://servers-e2e\n");
            await RealProcess.RunAsync(Programs.Gateway, [.. await InviteAsync(cli, consoleDirectory, consoleUrl, JoinByTokenTests.PeersPort(console!), "gateway"), "--repo", gatewayDirectory]);
            // the Gateway joins before its listeners start, on a listener that answers only the console's call back: it serves once that one has stopped
            var (gateway, management) = await RealProcess.StartGatewayAsync(gatewayDirectory, health: "/health");
            started.Add(gateway);
            var gatewayListed = await ListedAsync(registry, i => i.Url.Port == management.Port, gateway);

            // each listed with the address it reported and a suite certificate the console issued it, and the console's calls take only that certificate
            var suite = console.Services.GetRequiredService<ConsoleSuiteTrust>();
            foreach (var (listed, product) in new[] { (runnerListed, "dbdatakit-runner"), (workspaceListed, "dbdatakit-workspace"), (gatewayListed, "dbdatakit-gateway") })
            {
                Assert.Equal("127.0.0.1", listed.Url.Host);
                Assert.Contains(suite.CertificatesOf(listed.InstanceId), c => c.Name == listed.Peer && !c.Revoked);
                Assert.True(ServerRoles.Allows(listed.Ceiling, ServerRole.Admin));
                var status = await instances.StatusAsync(listed);
                Assert.True(status.Reachable, $"{product}: {status.Problem}");
                Assert.True(status.Ready, product);
                Assert.Equal(product, status.Product);
            }
            using (var held = new DbDataKit.Trust.SuiteTrustFolder(DbDataKit.Trust.SuiteTrustFolder.In(runnerDirectory), new DbDataKit.Trust.FileSuiteKeys(Path.Combine(root, "unused.pem"))).Certificate())
                Assert.Equal(runnerListed.Peer, DbDataKit.Trust.SuiteCertificates.NameOf(held!));

            // the Runner and the Gateway trust the console's publisher key for every kind they take, with no administrator adding it; a version the console signs verifies on the Runner
            var publisherKey = await console.Services.GetRequiredService<ConsolePublisherKeyStore>().GetOrCreateAsync();
            var relay = console.Services.GetRequiredService<ConsoleRelay>();
            foreach (var (listed, process) in new[] { (runnerListed, runner), (gatewayListed, gateway) })
                await TrustedAsync(relay, listed, publisherKey.Fingerprint, process);
            await SignedVersionVerifiesAsync(console, relay, runnerListed, publisherKey);

            // the Runner's command again, on another machine's folder: the token was used, so that start fails at the join step and says why
            var secondDirectory = Path.Combine(root, "runner-2");
            Directory.CreateDirectory(secondDirectory);
            await RealProcess.RunAsync(Programs.Runner, [.. runnerPair, "--repo", secondDirectory]);
            var (second, exited) = await RealProcess.StartUntilItEndsAsync(
                () => RealProcess.Start(Programs.Runner, ["server", "run", "--repo", secondDirectory, "--listen", $"https://127.0.0.1:{Programs.FreePort()}"]), TimeSpan.FromSeconds(90));
            started.Add(second);
            Assert.True(exited == 1, $"the second Runner exited {exited}:\n{second.Output}");
            Assert.Contains("join step", second.Output);
            Assert.Contains("already used", second.Output);
            var failure = File.ReadAllText(DbDataKit.Hosting.Startup.SuiteServices.Runner.FailureFileIn(Path.Combine(secondDirectory, "logs")));
            Assert.Contains("The join token was already used", failure);
            Assert.True(File.Exists(Path.Combine(secondDirectory, JoinRequestFile.FileName)));
            Assert.Equal(3, registry.All().Count);

            // the joins and the refusal are audited with the token's id, never its value
            var token = runnerPair[Array.IndexOf(runnerPair, "--token") + 1];
            var audit = console.Services.GetRequiredService<AuditLog>().Read(new AuditQuery(VerbPrefix: "server."));
            Assert.Equal(3, audit.Count(e => e.Entry.Verb == JoinService.AuditCommand && e.Entry.Outcome == AuditEvent.Ok));
            Assert.Contains(audit, e => e.Entry.Verb == JoinService.AuditCommand && e.Entry.Outcome == AuditEvent.Refused);
            Assert.Equal(3, audit.Count(e => e.Entry.Verb == ConsoleJoins.InviteVerb));
            Assert.DoesNotContain(token, string.Join('\n', audit.Select(e => e.Entry.Detail)));
            Assert.All(console.Services.GetRequiredService<ConsoleJoins>().Tokens.All(), t => Assert.NotNull(t.SpentAt));

            // the Runner, the Gateway and the Workspace join again with a new command, as the host service has them do when it makes their containers again at an
            // upgrade: each now serves the suite certificate it holds, and its join names that one, so the console's call back confirms it
            started.Remove(runner);
            await runner.DisposeAsync();
            await RealProcess.RunAsync(Programs.Runner, [.. await InviteAsync(cli, consoleDirectory, consoleUrl, JoinByTokenTests.PeersPort(console!), "runner"), "--repo", runnerDirectory]);
            (runner, _) = await RealProcess.StartRunnerAsync(Programs.Runner, runnerDirectory);
            started.Add(runner);
            for (var wait = 0; wait < 360 && File.Exists(Path.Combine(runnerDirectory, JoinRequestFile.FileName)); wait++) await Task.Delay(250);
            Assert.False(File.Exists(Path.Combine(runnerDirectory, JoinRequestFile.FileName)), runner.Output);
            started.Remove(gateway);
            await gateway.DisposeAsync();
            await RealProcess.RunAsync(Programs.Gateway, [.. await InviteAsync(cli, consoleDirectory, consoleUrl, JoinByTokenTests.PeersPort(console!), "gateway"), "--repo", gatewayDirectory]);
            (gateway, _) = await RealProcess.StartGatewayAsync(gatewayDirectory, health: "/health");
            started.Add(gateway);
            Assert.False(File.Exists(Path.Combine(gatewayDirectory, JoinRequestFile.FileName)), gateway.Output);
            started.Remove(workspace);
            await workspace.DisposeAsync();
            await RealProcess.RunAsync(Workspace, [.. await InviteAsync(cli, consoleDirectory, consoleUrl, JoinByTokenTests.PeersPort(console!), "workspace"), "--repo", workspaceDirectory]);
            (workspace, _) = await RealProcess.StartOnFreePortsAsync(
                () => new Uri($"https://127.0.0.1:{Programs.FreePort()}"),
                url => RealProcess.Start(Workspace, ["server", "run", "--repo", workspaceDirectory, "--listen", url.AbsoluteUri.TrimEnd('/')]),
                url => new Uri(url, "/health"),
                TimeSpan.FromSeconds(90));
            started.Add(workspace);
            for (var wait = 0; wait < 360 && File.Exists(Path.Combine(workspaceDirectory, JoinRequestFile.FileName)); wait++) await Task.Delay(250);
            Assert.False(File.Exists(Path.Combine(workspaceDirectory, JoinRequestFile.FileName)), workspace.Output);
            var rejoins = console.Services.GetRequiredService<AuditLog>().Read(new AuditQuery(VerbPrefix: "server."));
            Assert.Equal(6, rejoins.Count(e => e.Entry.Verb == JoinService.AuditCommand && e.Entry.Outcome == AuditEvent.Ok));
            Assert.All(console.Services.GetRequiredService<ConsoleJoins>().Tokens.All(), t => Assert.NotNull(t.SpentAt));
            Assert.Equal(3, registry.All().Count);
        }
        finally
        {
            if (console is not null) { await console.StopAsync(); await console.DisposeAsync(); }
            foreach (var process in started) await process.DisposeAsync();
            await drop();
            TestFolders.Delete(root);
        }
    }
}
