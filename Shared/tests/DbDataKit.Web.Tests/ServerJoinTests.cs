using DbDataKit.Testing.State;
using DbDataKit.Cli;
using DbDataKit.State;
using DbDataKit.State.Tests;
using DbDataKit.Web.Trust;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Logging;
using Xunit;

namespace DbDataKit.Web.Tests;

/// <summary>
/// The console's join tokens as rows of the <c>trust</c> module, on every engine: a record reads back as it was written, a change to one token is made
/// once even when two are made at the same moment, and ended tokens go.
/// </summary>
public sealed class JoinTokenStoreTests : IDisposable
{
    private readonly TestStateDatabases _engines = new();
    private readonly TestClock _clock = new();

    public void Dispose() => _engines.Dispose();

    private StateJoinTokenStore Open(TestStateDatabase location) => new(location.Open([TrustModule.Module], new StateScope(Group: "console")));

    [Theory]
    [MemberData(nameof(TestEngines.Servers), MemberType = typeof(TestEngines))]
    public void A_token_reads_back_by_id_and_by_verifier_and_keeps_no_token(string engine)
    {
        var location = _engines.Create(engine);
        var store = Open(location);
        var minted = JoinTokens.Mint(new JoinScope("runner", ServerRole.Operator, "night"), "user-7", "Ada", clock: _clock);
        store.Add(minted.Record);

        var found = store.Find(minted.Record.Id)!;
        Assert.Equal((minted.Record.Verifier, "runner", "night", "user-7", "Ada", 0), (found.Verifier, found.Product, found.Group, found.MadeBy, found.MadeByName, found.Tries));
        Assert.True(ServerRoles.Allows(found.Ceiling, ServerRole.Operator));
        Assert.Equal(minted.Record.ExpiresAt.ToUnixTimeSeconds(), found.ExpiresAt.ToUnixTimeSeconds());
        Assert.Equal(minted.Record.Id, store.FindByVerifier(minted.Record.Verifier)!.Id);
        Assert.Null(store.FindByVerifier("nothing-like-it"));
        Assert.Single(store.All());
    }

    [Theory]
    [MemberData(nameof(TestEngines.Servers), MemberType = typeof(TestEngines))]
    public void Two_consoles_on_one_database_spend_a_token_once(string engine)
    {
        var location = _engines.Create(engine);
        var (a, b) = (Open(location), Open(location));
        var minted = JoinTokens.Mint(new JoinScope("gateway", ServerRole.Admin), "user-7", clock: _clock);
        a.Add(minted.Record);

        var spent = 0;
        Parallel.For(0, 8, i =>
        {
            (i % 2 == 0 ? a : b).Update(minted.Record.Id, r =>
            {
                if (r.SpentAt is not null) return r;
                Interlocked.Increment(ref spent);
                return r with { SpentAt = _clock.GetUtcNow() };
            });
        });

        // a change whose row moved under it is made again on what is there, so a later attempt sees the token spent
        Assert.True(spent >= 1);
        Assert.NotNull(b.Find(minted.Record.Id)!.SpentAt);
        var tries = a.Update(minted.Record.Id, r => r with { Tries = r.Tries + 1 })!;
        Assert.Equal(1, tries.Tries);
        Assert.Equal(1, b.Find(minted.Record.Id)!.Tries);
        Assert.Null(a.Update("jt-none", r => r));
    }

    [Theory]
    [MemberData(nameof(TestEngines.Servers), MemberType = typeof(TestEngines))]
    public void Tokens_that_ended_before_a_time_are_removed_and_waiting_ones_are_kept(string engine)
    {
        var store = Open(_engines.Create(engine));
        var spent = JoinTokens.Mint(new JoinScope("runner", ServerRole.Admin), "u", clock: _clock);
        var waiting = JoinTokens.Mint(new JoinScope("runner", ServerRole.Admin), "u", lifetime: TimeSpan.FromHours(24), clock: _clock);
        store.Add(spent.Record with { SpentAt = _clock.GetUtcNow() });
        store.Add(waiting.Record);

        Assert.Equal(1, store.RemoveEndedBefore(_clock.GetUtcNow().AddHours(1)));
        Assert.Equal(waiting.Record.Id, Assert.Single(store.All()).Id);
    }

    [Fact]
    public void The_module_keeps_its_conventions() => Assert.Empty(StateConventions.Violations(TrustModule.Module));
}

/// <summary>
/// The server's join step and the <c>pair</c> command: the command writes the request, the step joins the console it names over real HTTPS, keeps the
/// console as a paired client and its certificate's thumbprint, and deletes the request; a refused join keeps the request and says what the console said.
/// </summary>
public sealed class ServerJoinStepTests : IAsyncLifetime
{
    private readonly TestClock _clock = new() { Now = DateTimeOffset.UtcNow };
    private readonly MemoryJoinTokenStore _tokens = new();
    private readonly MemoryAudit _audit = new();
    private readonly PendingJoins _pending = new();
    private readonly ConsoleIdentity _console = new("console-test", ConsoleSigningKey.Generate());
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("server-join-");
    private DbDataKit.Trust.SuiteTrustFolder _trust = null!;
    private readonly DbDataKit.Trust.LocalSuiteIssuer _suite = new();
    private TestServer _consoleHost = null!, _serverHost = null!;
    private readonly List<JoinedServer> _joined = [];

    private CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _trust = new DbDataKit.Trust.SuiteTrustFolder(DbDataKit.Trust.SuiteTrustFolder.In(_folder.FullName), new DbDataKit.Trust.FileSuiteKeys(Path.Combine(_folder.FullName, "suite-key.pem")));
        _consoleHost = await TestServer.StartConsoleAsync(_suite, (app, holder) =>
            app.MapJoin(new JoinService(_console.Id, "Test console", _suite, _tokens, new HttpJoinCallback(TimeSpan.FromSeconds(10)), _audit, _clock),
                (server, _) => { lock (_joined) _joined.Add(server); return Task.CompletedTask; }));
        _serverHost = await TestServer.StartAsync((app, _) => app.MapJoinCallback(_pending));
    }

    public async ValueTask DisposeAsync()
    {
        await _consoleHost.DisposeAsync();
        await _serverHost.DisposeAsync();
        _folder.Delete(recursive: true);
        _suite.Dispose();
    }

    private string Mint()
    {
        var minted = JoinTokens.Mint(new JoinScope("runner", ServerRole.Operator), "user-7", "Ada", clock: _clock);
        _tokens.Add(minted.Record);
        return minted.Token;
    }

    private async Task<(int Exit, string Out, string Error)> Pair(params string[] args)
    {
        var (output, error) = (new StringWriter(), new StringWriter());
        var options = new PairCommandOptions("dbdatakit-runner", _ => _folder.FullName, _ => Task.FromResult(new ServiceRestartResult(false)));
        var router = new NounRouter("dbdatakit-runner", [JoinPairCommand.Create(options)]);
        var exit = await router.RunAsync(["pair", .. args], new CliContext(output, error, new StringReader(""), Ct));
        return (exit, output.ToString(), error.ToString());
    }

    private Task<JoinedConsole?> Step() => ServerJoin.RunAsync(_folder.FullName,
        () => new JoiningServer("runner", "runner-1", "Runner one", _serverHost.Url, _serverHost.Fingerprint, ConsoleSigningKey.Generate()),
        _pending, _trust, Ct, TimeSpan.FromSeconds(20));

    [Fact]
    public async Task The_printed_command_writes_the_request_and_the_step_joins_keeps_the_console_and_deletes_the_request()
    {
        var token = Mint();
        var (exit, output, error) = await Pair("--host", _consoleHost.Url.ToString(), "--token", token, "--suite-root", Thumbprints.Format(_suite.RootFingerprint));
        Assert.True(exit == 0, error);
        Assert.Contains("Start the server to join: dbdatakit-runner server run", output);
        Assert.True(File.Exists(ServerJoin.RequestPath(_folder.FullName)));

        var joined = await Step();

        // the server keeps the suite certificate the console issued it, of its kind, and the console it joined
        Assert.Equal(_console.Id, joined!.ConsoleId);
        Assert.True(ServerRoles.Allows(joined.Ceiling, ServerRole.Operator));
        using (var held = _trust.Certificate())
            Assert.Equal(DbDataKit.Trust.SuiteKinds.Runner, DbDataKit.Trust.SuiteCertificates.NameOf(held!)!.Kind);
        Assert.Equal(_consoleHost.Url.GetLeftPart(UriPartial.Authority), _trust.Console()!.GetLeftPart(UriPartial.Authority));
        Assert.False(File.Exists(ServerJoin.RequestPath(_folder.FullName)));
        Assert.Null(await Step());   // no request: nothing to join
        Assert.Equal("Runner one", Assert.Single(_joined).Name);   // with no --name the server gives its own
    }

    [Fact]
    public async Task The_name_the_command_is_given_is_the_name_the_console_lists_the_server_under()
    {
        var (exit, _, error) = await Pair("--host", _consoleHost.Url.ToString(), "--token", Mint(), "--suite-root", Thumbprints.Format(_suite.RootFingerprint), "--name", "Night runner");
        Assert.True(exit == 0, error);
        Assert.Equal("Night runner", JoinRequestFile.Read(ServerJoin.RequestPath(_folder.FullName))!.Name);

        await Step();

        Assert.Equal("Night runner", Assert.Single(_joined).Name);
    }

    [Fact]
    public async Task A_name_that_is_empty_too_long_or_has_a_control_character_is_refused_and_nothing_is_written()
    {
        foreach (var name in new[] { " ", new string('n', JoinRequestFile.MaxNameLength + 1), "night\nrunner" })
        {
            var (exit, _, error) = await Pair("--host", _consoleHost.Url.ToString(), "--token", Mint(), "--suite-root", Thumbprints.Format(_suite.RootFingerprint), "--name", name);
            Assert.Equal(CliExit.Usage, exit);
            Assert.Contains("cannot be used", error);
            Assert.False(File.Exists(ServerJoin.RequestPath(_folder.FullName)));
        }
    }

    private sealed class OutboundAudit : DbDataKit.Outbound.IOutboundAudit
    {
        public List<DbDataKit.Outbound.OutboundRefusal> Entries { get; } = [];
        public void Refused(DbDataKit.Outbound.OutboundRefusal refusal) { lock (Entries) Entries.Add(refusal); }
    }

    /// <summary>
    /// A server whose outbound list names nothing still joins: the console it joins is added to its list, and the join goes through its gate. At the next start, the console it joined is on the list again.
    /// </summary>
    [Fact]
    public async Task The_join_goes_through_the_gate_and_the_joined_console_is_on_the_list()
    {
        var token = Mint();
        await Pair("--host", _consoleHost.Url.ToString(), "--token", token, "--suite-root", Thumbprints.Format(_suite.RootFingerprint));
        var audit = new OutboundAudit();
        var gate = new DbDataKit.Outbound.OutboundGate(DbDataKit.Outbound.OutboundList.Nothing, "runner", audit);
        var console = new DbDataKit.Outbound.OutboundDestination("127.0.0.1", _consoleHost.Url.Port);

        var joined = await ServerJoin.RunAsync(_folder.FullName,
            () => new JoiningServer("runner", "runner-1", "Runner one", _serverHost.Url, _serverHost.Fingerprint, ConsoleSigningKey.Generate()),
            _pending, _trust, Ct, TimeSpan.FromSeconds(20), outbound: gate);

        Assert.NotNull(joined);
        Assert.Equal([new DbDataKit.Outbound.OutboundAddition(DbDataKit.Outbound.OutboundReasons.Console, console)], gate.Additions);
        Assert.Empty(audit.Entries);

        var next = new DbDataKit.Outbound.OutboundGate(DbDataKit.Outbound.OutboundList.Nothing, "runner");
        Assert.Null(await ServerJoin.RunAsync(_folder.FullName, () => throw new InvalidOperationException("no request, no join"), _pending, _trust, Ct, outbound: next));
        Assert.True(next.IsAllowed(console));
        Assert.False(next.IsAllowed(new DbDataKit.Outbound.OutboundDestination("127.0.0.1", 1)));
    }

    /// <summary>The group's list in its settings file: absent is every destination, an empty list is none, a wrong entry is refused and nothing is stored.</summary>
    [Fact]
    public void The_groups_list_is_kept_in_its_settings_file()
    {
        var file = new GroupConfigFile(new DbDataKit.Config.Git.LocalConfigCopy(_folder.FullName, ["group.yaml"]), "group.yaml", "group/1",
            new Dictionary<string, GroupConfigKind> { [DbDataKit.Outbound.OutboundSettings.Key] = GroupConfigKind.List });
        var store = new GroupOutboundList(file);
        var ada = new DbDataKit.Config.Git.GitAuthor("Ada", "ada@example.com");
        Assert.False(store.Load().Restricted);
        Assert.Equal(["https://api.nuget.org", "ssh://github.com"], store.Save(["https://api.nuget.org", " ssh://github.com "], ada).Entries);
        Assert.Equal(["https://api.nuget.org", "ssh://github.com"], store.Load().Entries);
        Assert.Empty(store.Save([], ada).Entries);
        Assert.True(store.Load().Restricted);
        var before = store.Text();
        Assert.Throws<DbDataKit.Outbound.OutboundSettingsException>(() => store.Save(["https://api.nuget.org/v3/index.json"], ada));
        Assert.Equal(before, store.Text());
        store.Save(null, ada);
        Assert.False(store.Load().Restricted);
        Assert.Throws<ArgumentNullException>(() => store.Save([]));
    }

    /// <summary>
    /// A server that joined serves its suite certificate from then on. Given a new join request, as the host service writes one for a container it made
    /// again at an upgrade, it joins again: the join names the certificate its listener presents, so the console's callback finds the one it pins.
    /// </summary>
    [Fact]
    public async Task A_server_that_holds_its_suite_certificate_joins_again_under_the_certificate_it_serves()
    {
        using var before = TestServer.SelfSigned();
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(o => o.Listen(System.Net.IPAddress.Loopback, 0, listen => listen.UseSuiteHttps(new SuiteListener(_trust, () => before))));
        await using var app = builder.Build();
        app.MapJoinCallback(_pending);
        await app.StartAsync(Ct);
        var address = new Uri(app.Urls.First());
        var beforeFingerprint = DbDataKit.Hosting.Certificates.CertificateFingerprint.Of(before);
        Task<JoinedConsole?> Join() => ServerJoin.RunAsync(_folder.FullName,
            () => new JoiningServer("runner", "runner-1", "Runner one", address, beforeFingerprint, ConsoleSigningKey.Generate()), _pending, _trust, Ct, TimeSpan.FromSeconds(20));

        await Pair("--host", _consoleHost.Url.ToString(), "--token", Mint(), "--suite-root", Thumbprints.Format(_suite.RootFingerprint));
        Assert.NotNull(await Join());
        string first;
        using (var held = _trust.Certificate()) first = DbDataKit.Hosting.Certificates.CertificateFingerprint.Of(held!);

        await Pair("--host", _consoleHost.Url.ToString(), "--token", Mint(), "--suite-root", Thumbprints.Format(_suite.RootFingerprint));
        Assert.NotNull(await Join());

        Assert.Equal([beforeFingerprint, first], _joined.Select(s => s.CertificateFingerprint));
        Assert.False(File.Exists(ServerJoin.RequestPath(_folder.FullName)));
        await app.StopAsync(Ct);
    }

    [Fact]
    public async Task A_spent_token_is_refused_the_request_stays_and_the_failure_names_the_console_and_its_answer()
    {
        var token = Mint();
        await Pair("--host", _consoleHost.Url.ToString(), "--token", token, "--suite-root", Thumbprints.Format(_suite.RootFingerprint));
        await Step();
        await Pair("--host", _consoleHost.Url.ToString(), "--token", token, "--suite-root", Thumbprints.Format(_suite.RootFingerprint));

        var refused = await Assert.ThrowsAsync<ServerJoinException>(() => Step());

        Assert.Equal(_consoleHost.Url.GetLeftPart(UriPartial.Authority), refused.Console);
        Assert.Contains("already used", refused.Answer);
        Assert.True(File.Exists(ServerJoin.RequestPath(_folder.FullName)));
        var failure = DbDataKit.Hosting.Startup.StartupStepException.JoinFailed(refused.Console, refused.Answer, refused.Message, refused);
        Assert.Equal(DbDataKit.Hosting.Startup.StartupStep.Join, failure.Step);
        Assert.Contains("answered: The join token was already used", failure.Message);
    }

    [Fact]
    public async Task What_the_server_cannot_keep_of_its_group_fails_the_step_and_the_spent_request_goes()
    {
        var token = Mint();
        await Pair("--host", _consoleHost.Url.ToString(), "--token", token, "--suite-root", Thumbprints.Format(_suite.RootFingerprint));

        var failed = await Assert.ThrowsAsync<ServerJoinException>(() => ServerJoin.RunAsync(_folder.FullName,
            () => new JoiningServer("runner", "runner-1", "Runner one", _serverHost.Url, _serverHost.Fingerprint, ConsoleSigningKey.Generate()),
            _pending, _trust, Ct, TimeSpan.FromSeconds(20), keep: _ => throw new InvalidOperationException("The group's values are protected with another key.")));

        Assert.Contains("accepted the join, but this server could not keep", failed.Message);
        Assert.Contains("another key", failed.Message);
        Assert.IsType<InvalidOperationException>(failed.InnerException);
        Assert.False(File.Exists(ServerJoin.RequestPath(_folder.FullName)));
        using (var held = _trust.Certificate()) Assert.Null(held);
    }

    [Fact]
    public async Task A_console_that_cannot_be_reached_fails_the_step_without_an_answer()
    {
        var token = Mint();
        await Pair("--host", "https://127.0.0.1:1", "--token", token, "--suite-root", Thumbprints.Format(_suite.RootFingerprint));
        var refused = await Assert.ThrowsAsync<ServerJoinException>(() => Step());
        Assert.Null(refused.Answer);
        var failure = DbDataKit.Hosting.Startup.StartupStepException.JoinFailed(refused.Console, refused.Answer, refused.Message, refused);
        Assert.Contains("could not be reached", failure.Message);
    }

    [Fact]
    public async Task The_command_reads_the_token_from_standard_input_and_refuses_what_is_not_a_command_the_console_printed()
    {
        var token = Mint();
        var (output, error) = (new StringWriter(), new StringWriter());
        var router = new NounRouter("dbdatakit-runner", [JoinPairCommand.Create(new PairCommandOptions("dbdatakit-runner", _ => _folder.FullName, _ => Task.FromResult(new ServiceRestartResult(false))))]);
        var exit = await router.RunAsync(["pair", "--host", _consoleHost.Url.ToString(), "--token", "-", "--suite-root", Thumbprints.Format(_suite.RootFingerprint)],
            new CliContext(output, error, new StringReader(token + "\n"), Ct));
        Assert.True(exit == 0, error.ToString());
        Assert.Equal(token, JoinRequestFile.Read(ServerJoin.RequestPath(_folder.FullName))!.Token);

        Assert.Equal(CliExit.Usage, (await Pair("--host", _consoleHost.Url.ToString(), "--token", "not-a-token", "--suite-root", Thumbprints.Format(_suite.RootFingerprint))).Exit);
        Assert.Equal(CliExit.Usage, (await Pair("--host", "http://console:7800", "--token", token, "--suite-root", Thumbprints.Format(_suite.RootFingerprint))).Exit);
        var (usage, _, said) = await Pair("--token", token);
        Assert.Equal(CliExit.Usage, usage);
        Assert.Contains("Usage: dbdatakit-runner pair --host", said);
    }

    [Fact]
    public async Task In_a_container_the_host_service_started_pair_is_refused_naming_dbdatakit_join_and_writes_nothing()
    {
        var token = Mint();
        var error = new StringWriter();
        var options = new PairCommandOptions("dbdatakit-runner", _ => _folder.FullName, _ => Task.FromResult(new ServiceRestartResult(false)))
        {
            Variable = name => name == DbDataKit.Secrets.Store.HostApiProtocol.VariableName ? "unix:/tmp/dbdatakit-host/host.sock" : null,
        };
        var router = new NounRouter("dbdatakit-runner", [JoinPairCommand.Create(options)]);
        var exit = await router.RunAsync(["pair", "--host", _consoleHost.Url.ToString(), "--token", token, "--suite-root", Thumbprints.Format(_suite.RootFingerprint)],
            new CliContext(new StringWriter(), error, new StringReader(""), Ct));
        Assert.Equal(CliExit.Usage, exit);
        Assert.Contains("does not run in a container the host service started", error.ToString());
        Assert.Contains("dbdatakit join", error.ToString());
        Assert.Null(JoinRequestFile.Read(ServerJoin.RequestPath(_folder.FullName)));
    }

    [Fact]
    public async Task A_restarted_service_that_does_not_join_in_time_is_reported_and_a_failed_restart_says_why()
    {
        var token = Mint();
        async Task<(int, string)> With(ServiceRestartResult restart)
        {
            var error = new StringWriter();
            var router = new NounRouter("dbdatakit-runner", [JoinPairCommand.Create(new PairCommandOptions("dbdatakit-runner", _ => _folder.FullName, _ => Task.FromResult(restart)) { JoinWait = TimeSpan.FromSeconds(1) })]);
            var exit = await router.RunAsync(["pair", "--host", _consoleHost.Url.ToString(), "--token", token, "--suite-root", Thumbprints.Format(_suite.RootFingerprint)],
                new CliContext(new StringWriter(), error, new StringReader(""), Ct));
            return (exit, error.ToString());
        }

        var (late, lateSaid) = await With(new ServiceRestartResult(true));
        Assert.Equal(CliExit.Failure, late);
        Assert.Contains("dbdatakit-runner service check", lateSaid);
        var (failed, failedSaid) = await With(new ServiceRestartResult(true, "access is denied."));
        Assert.Equal(CliExit.Failure, failed);
        Assert.Contains("access is denied.", failedSaid);
    }

    [Fact]
    public async Task With_no_restart_the_request_is_written_and_a_registered_service_is_not_restarted()
    {
        var token = Mint();
        var restarts = 0;
        var (output, error) = (new StringWriter(), new StringWriter());
        var context = new CliContext(output, error, new StringReader(""), Ct);
        var router = new NounRouter("dbdatakit-runner", [JoinPairCommand.Create(new PairCommandOptions("dbdatakit-runner", _ => _folder.FullName, _ =>
        {
            restarts++;
            return Task.FromResult(new ServiceRestartResult(true));
        }) { JoinWait = TimeSpan.FromSeconds(1) })]);

        var exit = await router.RunAsync(["pair", "--host", _consoleHost.Url.ToString(), "--token", token, "--suite-root", Thumbprints.Format(_suite.RootFingerprint),
            "--repo", _folder.FullName, "--no-restart"], context);

        Assert.True(exit == 0, error.ToString());
        Assert.Equal(0, restarts);
        Assert.Equal(token, JoinRequestFile.Read(ServerJoin.RequestPath(_folder.FullName))!.Token);
        Assert.False((bool)context.Data["restarted"]!);
        Assert.Contains($"Did not restart the service (--no-restart). Start the server to join: dbdatakit-runner server run --repo {_folder.FullName}", output.ToString());

        // the same command without the flag restarts the registered service
        await router.RunAsync(["pair", "--host", _consoleHost.Url.ToString(), "--token", token, "--suite-root", Thumbprints.Format(_suite.RootFingerprint)],
            new CliContext(new StringWriter(), new StringWriter(), new StringReader(""), Ct));
        Assert.Equal(1, restarts);
    }

    [Fact]
    public void A_server_listening_on_every_address_is_called_at_this_machine_s_name()
    {
        Assert.Equal(System.Net.Dns.GetHostName().ToLowerInvariant(), ServerJoin.AddressFor(new Uri("https://0.0.0.0:7841")).Host.ToLowerInvariant());
        Assert.Equal("https://runner1.example.com:7841/", ServerJoin.AddressFor(new Uri("https://runner1.example.com:7841/")).AbsoluteUri);
    }
}
