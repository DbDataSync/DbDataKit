using DbDataKit.Cli;
using DbDataKit.Hosting.Startup;
using DbDataKit.State;
using DbDataKit.Web.Auth;
using DbDataKit.Web.Trust;
using Microsoft.Extensions.Time.Testing;

namespace DbDataKit.Server.Tests;

/// <summary>
/// The servers a console's settings list (<c>setup.servers</c>): the console writes each one's join request into the server's folder at its start,
/// once per server, and again only when the server's last token ended unused. A section that cannot be used is refused naming the file.
/// </summary>
public sealed class ConsoleSetupServersTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("dbdk-setup-servers-").FullName;

    private string Settings => Path.Combine(_directory, "settings.yaml");

    private string Join => Path.Combine(_directory, "join");

    private string FailureFile => SuiteServices.Console.FailureFileIn(SuiteServices.LogsRootFor(SuiteServices.Console, _directory));

    public void Dispose()
    {
        TestFolders.Delete(_directory);
    }

    [Fact]
    public void The_servers_are_read_from_the_setup_section()
    {
        Assert.Empty(ConsoleSetupServers.Read(Settings));
        File.WriteAllText(Settings, "listen: https://0.0.0.0:7800\n");
        Assert.Empty(ConsoleSetupServers.Read(Settings));

        File.WriteAllText(Settings, $"setup:\n  link_lifetime_hours: 6\n  servers:\n    - server: gateway\n      folder: {Join}/gateway/\n    - server: runner\n      folder: {Join}/runner\n      group: night\n");
        Assert.Equal(
            [new ConsoleSetupServers.JoiningServer("gateway", $"{Join}/gateway"), new ConsoleSetupServers.JoiningServer("runner", $"{Join}/runner", "night")],
            ConsoleSetupServers.Read(Settings));
    }

    [Theory]
    [InlineData("setup:\n  servers: gateway\n", "setup.servers is a list of servers")]
    [InlineData("setup:\n  servers:\n    - gateway\n", "has server and folder")]
    [InlineData("setup:\n  servers:\n    - server: store\n      folder: /join/store\n", "'store' is not a server that joins the console")]
    [InlineData("setup:\n  servers:\n    - server: gateway\n", "names no folder")]
    [InlineData("setup:\n  servers:\n    - server: gateway\n      folder: join/gateway\n", "is not a full path")]
    [InlineData("setup:\n  servers:\n    - server: gateway\n      folder: /join/gateway\n      role: admin\n", "role is not a setting of an entry of setup.servers")]
    [InlineData("setup:\n  servers:\n    - server: gateway\n      folder: /join/a\n    - server: runner\n      folder: /join/a\n", "is named by two entries")]
    public void A_section_that_cannot_be_used_is_refused_naming_the_file(string text, string message)
    {
        if (OperatingSystem.IsWindows()) text = text.Replace("/join/", "C:/join/", StringComparison.Ordinal);
        File.WriteAllText(Settings, text);
        var refused = Assert.Throws<InvalidOperationException>(() => ConsoleSetupServers.Read(Settings));
        Assert.Contains(Settings, refused.Message);
        Assert.Contains(message, refused.Message);
    }

    [Fact]
    public async Task A_listed_server_gets_one_request_until_its_token_ends_unused()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.Parse("2026-12-10T10:00:00Z", System.Globalization.CultureInfo.InvariantCulture));
        var state = TestConsole.StateOf(_directory);
        using var issuer = new DbDataKit.Trust.LocalSuiteIssuer();
        var joins = new ConsoleJoins(state, clock: clock, suite: issuer);
        var certificate = ConsoleHost.Certificate(_directory);
        var fingerprint = DbDataKit.Hosting.Certificates.CertificateFingerprint.Of(certificate);
        var gateway = new ConsoleSetupServers.JoiningServer("gateway", Path.Combine(Join, "gateway"));
        var runner = new ConsoleSetupServers.JoiningServer("runner", Path.Combine(Join, "runner"), "night");
        var console = new Uri("https://console:7800");

        // the first start: a request for each server, with an admin token for its server, audited as the console's own
        var written = await ConsoleSetupServers.WriteRequestsAsync([gateway, runner], joins, console, fingerprint, clock);
        Assert.Equal([ServerJoin.RequestPath(gateway.Folder), ServerJoin.RequestPath(runner.Folder)], written);
        var request = JoinRequestFile.Read(written[0])!;
        Assert.Equal(("https://console:7800", fingerprint, (Uri?)null), (request.Console.GetLeftPart(UriPartial.Authority), request.SuiteRoot, request.Address));
        var tokens = joins.Tokens.All();
        Assert.Equal(["gateway", "runner"], tokens.Select(t => t.Product).Order());
        Assert.All(tokens, t => Assert.True(ServerRoles.Allows(t.Ceiling, ServerRole.Admin)));
        Assert.Equal("night", tokens.Single(t => t.Product == "runner").Group);
        Assert.Equal(JoinTokens.VerifierFor(request.Token), tokens.Single(t => t.Product == "gateway").Verifier);
        var audit = new AuditLog(state, ConsoleState.ServiceId).Read(new AuditQuery(VerbPrefix: ConsoleJoins.InviteVerb));
        Assert.Equal(2, audit.Count);
        Assert.All(audit, a => Assert.DoesNotContain(request.Token, a.Entry.Detail));
        if (!OperatingSystem.IsWindows()) Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(written[0]));

        // a start while the tokens wait writes nothing, even when a server took its request already
        File.Delete(written[0]);
        Assert.Empty(await ConsoleSetupServers.WriteRequestsAsync([gateway, runner], joins, console, fingerprint, clock));
        Assert.False(File.Exists(written[0]));

        // the Gateway joined (its token is spent) and the Runner's token was cancelled on the Add a server screen: neither gets another
        joins.Tokens.Update(tokens.Single(t => t.Product == "gateway").Id, t => t with { SpentAt = clock.GetUtcNow() });
        await joins.CancelAsync(tokens.Single(t => t.Product == "runner").Id);
        clock.Advance(TimeSpan.FromHours(1));
        Assert.Empty(await ConsoleSetupServers.WriteRequestsAsync([gateway, runner], joins, console, fingerprint, clock));

        // a server whose token ended unused gets a new request at the next start, replacing the one that ended
        var workspace = new ConsoleSetupServers.JoiningServer("workspace", Path.Combine(Join, "workspace"));
        var first = Assert.Single(await ConsoleSetupServers.WriteRequestsAsync([workspace], joins, console, fingerprint, clock));
        var ended = JoinRequestFile.Read(first)!.Token;
        clock.Advance(JoinTokens.DefaultLifetime + TimeSpan.FromMinutes(1));
        Assert.Single(await ConsoleSetupServers.WriteRequestsAsync([gateway, runner, workspace], joins, console, fingerprint, clock));
        Assert.NotEqual(ended, JoinRequestFile.Read(first)!.Token);
    }

    [Fact]
    public async Task The_console_s_start_writes_the_requests_and_a_section_that_cannot_be_used_fails_the_join_step()
    {
        var folder = Path.Combine(Join, "gateway");
        // the setup link's setting sits in the same section
        File.WriteAllText(Settings, $"setup:\n  link_lifetime_hours: 6\n  servers:\n    - server: gateway\n      folder: {folder}\n");
        var (exit, output, peers) = await StartAndStop();
        Assert.Equal(0, exit);
        var path = ServerJoin.RequestPath(folder);
        Assert.Contains($"Wrote the join request {path}", output);
        var request = JoinRequestFile.Read(path)!;
        // the peer joins at the console's listener for peers, pinned to the suite's root
        Assert.Equal($"https://127.0.0.1:{peers}", request.Console.GetLeftPart(UriPartial.Authority));
        var status = new CliContext(TextWriter.Null, TextWriter.Null, TextReader.Null);
        Assert.Equal(0, await ConsoleCli.Router(TestConsole.Environment(_directory)).RunAsync(["trust", "status", "--repo", _directory], status));
        Assert.Equal((string)status.Data["root"]!, Thumbprints.Format(request.SuiteRoot));

        // the next start leaves the waiting request as it is
        (exit, output, _) = await StartAndStop();
        Assert.Equal(0, exit);
        Assert.DoesNotContain("Wrote the join request", output);
        Assert.Equal(request.Token, JoinRequestFile.Read(path)!.Token);

        File.WriteAllText(Settings, "setup:\n  servers:\n    - server: store\n      folder: /join/store\n");
        string failure;
        for (var attempt = 1; ; attempt++)
        {
            exit = await ConsoleCli.Router(TestConsole.Environment(_directory)).RunAsync(["server", "run", "--repo", _directory, "--listen", $"https://127.0.0.1:{TestPorts.Free()}",
                "--peers-listen", $"https://127.0.0.1:{TestPorts.Free()}"], new CliContext(TextWriter.Null, TextWriter.Null, TextReader.Null));
            Assert.NotEqual(0, exit);
            failure = File.ReadAllText(FailureFile);
            // a port another program took in the meantime fails the step before: try again on new ports
            if (attempt < TestPorts.Attempts && failure.Contains("failed at the ports step", StringComparison.Ordinal)) continue;
            break;
        }
        Assert.Contains("failed at the join step", failure);
        Assert.Contains("'store' is not a server that joins the console", failure);
    }

    /// <summary>
    /// Starts <c>server run</c> on two ports from <see cref="TestPorts.Free"/>, waits until it serves, stops it, and returns its exit code, what it
    /// wrote and the port of its listener for peers. A port another program took in the meantime fails the ports step: the run is tried again
    /// on new ports, up to <see cref="TestPorts.Attempts"/> times.
    /// </summary>
    private async Task<(int Exit, string Output, int Peers)> StartAndStop()
    {
        for (var attempt = 1; ; attempt++)
        {
            var peers = TestPorts.Free();
            var written = new StringWriter();
            var output = TextWriter.Synchronized(written);
            using var stop = new CancellationTokenSource();
            var run = ConsoleCli.Router(TestConsole.Environment(_directory)).RunAsync(["server", "run", "--repo", _directory, "--listen", $"https://127.0.0.1:{TestPorts.Free()}",
                "--peers-listen", $"https://127.0.0.1:{peers}"], new CliContext(output, TextWriter.Null, TextReader.Null, stop.Token));
            var until = DateTime.UtcNow + TimeSpan.FromSeconds(60);
            while (!run.IsCompleted && DateTime.UtcNow < until && !Text().Contains("The console is on", StringComparison.Ordinal)) await Task.Delay(100);
            var failure = File.Exists(FailureFile) ? File.ReadAllText(FailureFile) : "";
            if (run.IsCompleted && attempt < TestPorts.Attempts && failure.Contains("failed at the ports step", StringComparison.Ordinal))
            {
                File.Delete(FailureFile);
                continue;
            }
            Assert.False(run.IsCompleted, "the server stopped instead of serving: " + Text() + failure);
            stop.Cancel();
            return (await run, Text(), peers);

            string Text()
            {
                lock (output) return written.ToString();
            }
        }
    }
}
