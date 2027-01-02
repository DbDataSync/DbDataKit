using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using DbDataKit.Host;
using DbDataKit.Secrets.Store;
using DbDataKit.State;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace DbDataKit.Server.Tests;

/// <summary>
/// The posture page's list of what the host service runs: a real console host asks a fake host API, served on a socket of the test's own as the relay
/// in the console's container serves it, for the health of every service, and lists each with its image's digest and why the host did not start it.
/// </summary>
public sealed class ConsoleHostServicesTests : IAsyncDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "ddk-host-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly CancellationTokenSource _stop = new();
    private WebApplication? _app;
    private HttpClient? _http;

    private const string RefusedFolder = "The gateway's host folder /var/lib/dbdatakit/services/gateway has mode 0777, which lets other accounts write in it";

    private static HostApi FakeHost() => new(_ => new byte[32])
    {
        Statuses = _ => Task.FromResult<IReadOnlyList<ServiceStatus>>(
        [
            new ServiceStatus("console", "c1", ServiceContainerState.Running, "healthy", null) { Image = "ghcr.io/example/dbdatakit-console@sha256:11aa" },
            new ServiceStatus("gateway", null, null, null, RefusedFolder) { Image = "ghcr.io/example/dbdatakit-gateway@sha256:22bb" },
            new ServiceStatus("runner", "c3", ServiceContainerState.Running, "unhealthy", null) { Image = "ghcr.io/example/dbdatakit-runner@sha256:33cc" },
            new ServiceStatus("workspace", "c4", ServiceContainerState.Exited, null, null) { Image = "ghcr.io/example/dbdatakit-workspace@sha256:44dd" },
        ]),
    };

    private string? _admin;

    private async Task<string> StartConsoleAsync(string? endpoint)
    {
        Directory.CreateDirectory(_directory);
        var settings = new ConsoleSettings(_directory, new Uri("https://localhost:0"));
        _app = TestConsole.Build(settings, ConsoleHost.Certificate(_directory), _ => { }, webRoot: _directory,
            configure: s => s.AddSingleton(new ConsoleHostServices(endpoint, TimeSpan.FromSeconds(5))));
        await _app.StartAsync();
        _http = new HttpClient(new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, _, _, _) => true, UseCookies = false }) { BaseAddress = new Uri(_app.Urls.First()) };
        var user = TestPeople.Create(_app.Services, "Viewer person", ConsoleRole.Viewer);
        var admin = _app.Services.GetRequiredService<IUserAccounts>().CreateUser("Admin person", null);
        _admin = _app.Services.GetRequiredService<ISessionStore>().Create(admin.Id).Id;
        return TestPeople.Session(_app.Services, user);
    }

    private async Task<(HttpStatusCode Status, JsonNode? Body)> GetAsync(string? session)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/host/services");
        if (session is not null) request.Headers.Add("Cookie", $"{ConsoleHost.Auth.SessionCookie}={session}");
        using var response = await _http!.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        return (response.StatusCode, text.Length > 0 && response.StatusCode == HttpStatusCode.OK ? JsonNode.Parse(text) : null);
    }

    [Fact]
    public async Task The_console_lists_the_services_its_host_runs_with_their_digests_and_a_refused_folder()
    {
        if (OperatingSystem.IsWindows()) return;   // the host's endpoint is a Unix socket in a Linux container
        var session = await StartConsoleAsync(Serve(FakeHost(), "console"));

        var (status, view) = await GetAsync(session);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.True(view!["underHost"]!.GetValue<bool>());
        Assert.Null(view["problem"]);
        var rows = view["services"]!.AsArray().Select(r => r!.AsObject()).ToDictionary(r => (string)r["service"]!);
        Assert.Equal(["console", "gateway", "runner", "workspace"], rows.Keys.Order());
        Assert.Equal("sha256:11aa", (string?)rows["console"]["digest"]);
        Assert.Equal("running", (string?)rows["console"]["status"]);
        Assert.Equal("ghcr.io/example/dbdatakit-gateway@sha256:22bb", (string?)rows["gateway"]["image"]);
        Assert.Equal("sha256:22bb", (string?)rows["gateway"]["digest"]);
        Assert.Equal("refused", (string?)rows["gateway"]["status"]);
        Assert.Equal(RefusedFolder, (string?)rows["gateway"]["problem"]);
        Assert.Equal("unhealthy", (string?)rows["runner"]["status"]);
        Assert.Equal("stopped", (string?)rows["workspace"]["status"]);
        Assert.Equal("exited", (string?)rows["workspace"]["containerState"]);
        // a person must be signed in to read it
        Assert.Equal(HttpStatusCode.Unauthorized, (await GetAsync(null)).Status);
    }

    [Fact]
    public async Task The_console_answers_its_host_s_links_beside_its_own_with_their_messages_for_an_administrator_only()
    {
        if (OperatingSystem.IsWindows()) return;   // the host's endpoint is a Unix socket in a Linux container
        var links = new DbDataKit.Monitoring.LinkBook();
        links.Failed(DbDataKit.Monitoring.LinkNames.Raft, "https://console-1.example.com:8200", DbDataKit.Monitoring.LinkFailure.Answer, "the autopilot says it is not healthy");
        var api = FakeHost();
        api.Links = () => links.Describe(DateTimeOffset.UtcNow, withMessages: true);
        var session = await StartConsoleAsync(Serve(api, "console"));

        async Task<JsonObject> LinkAsync(string who)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/links");
            request.Headers.Add("Cookie", $"{ConsoleHost.Auth.SessionCookie}={who}");
            using var response = await _http!.SendAsync(request);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var answer = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
            return answer["links"]!.AsArray().Select(l => l!.AsObject()).Single(l => (string?)l["link"] == "raft");
        }

        var seen = await LinkAsync(_admin!);
        Assert.Equal(("host: https://console-1.example.com:8200", "answer", "the autopilot says it is not healthy"), ((string?)seen["peer"], (string?)seen["reason"], (string?)seen["message"]));
        Assert.Null((await LinkAsync(session))["message"]);
    }

    [Fact]
    public async Task A_console_outside_a_host_says_so()
    {
        var session = await StartConsoleAsync(null);

        var (status, view) = await GetAsync(session);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.False(view!["underHost"]!.GetValue<bool>());
        Assert.Empty(view["services"]!.AsArray());
    }

    [Fact]
    public async Task A_host_that_reports_no_health_gives_its_reason_instead_of_an_error()
    {
        if (OperatingSystem.IsWindows()) return;
        var session = await StartConsoleAsync(Serve(new HostApi(_ => new byte[32]), "console"));

        var (status, view) = await GetAsync(session);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.True(view!["underHost"]!.GetValue<bool>());
        Assert.Contains("lists no services", (string?)view["problem"]);
        Assert.Empty(view["services"]!.AsArray());
    }

    private async Task<(HttpStatusCode Status, JsonNode? Body)> PostAsync(string path, string? session, object? body = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = System.Net.Http.Json.JsonContent.Create(body ?? new { }) };
        if (session is not null) request.Headers.Add("Cookie", $"{ConsoleHost.Auth.SessionCookie}={session}");
        using var response = await _http!.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        return (response.StatusCode, text.Length > 0 && text.StartsWith('{') ? JsonNode.Parse(text) : null);
    }

    [Fact]
    public async Task An_administrator_asks_the_host_for_a_release_and_sees_where_its_upgrades_stand()
    {
        if (!OperatingSystem.IsLinux()) return;   // the host service runs on Linux
        Directory.CreateDirectory(_directory);
        var hostFolder = Directory.CreateDirectory(Path.Combine(_directory, "host")).FullName;
        var settingsPath = Path.Combine(hostFolder, "host.yaml");
        const string old = "ghcr.io/example/dbdatakit-runner@sha256:1111111111111111111111111111111111111111111111111111111111111111";
        const string newer = "ghcr.io/example/dbdatakit-runner@sha256:2222222222222222222222222222222222222222222222222222222222222222";
        File.WriteAllText(settingsPath, $"schema: host/1\nfolders: {hostFolder}\nservices:\n  runner:\n    image: {old}\n" +
            "state:\n  engine: postgres\n  image: postgres@sha256:8888888888888888888888888888888888888888888888888888888888888888\n");
        var asked = new List<string>();
        var upgrades = new HostUpgrades(HostSettingsFile.Load(settingsPath), settingsPath, new NoImages())
        {
            Stopping = _stop.Token,
            // the host's fetch and its check against SHA256SUMS are the host's tests'; here the release is the one the console named
            Fetch = (_, version, _) =>
            {
                asked.Add(version);
                // the release's attestation names each of its images: the host's check of an attestation is the host's tests'
                return Task.FromResult(new ReleaseImages(version, new string('c', 40), new Dictionary<string, string> { ["runner"] = newer }, "runtime@sha256:" + new string('7', 64), "postgres@sha256:" + new string('8', 64), "egress@sha256:" + new string('9', 64))
                {
                    Attested = new HashSet<string>(["sha256:" + new string('2', 64), "sha256:" + new string('7', 64), "sha256:" + new string('8', 64), "sha256:" + new string('9', 64)], StringComparer.Ordinal),
                });
            },
        };
        var api = FakeHost();
        api.Upgrades = upgrades;
        var viewer = await StartConsoleAsync(Serve(api, "console"));

        var (_, before) = await GetAsync(viewer);
        Assert.True(before!["upgrade"]!["allowed"]!.GetValue<bool>());
        Assert.Null(before["upgrade"]!["wayBack"]);

        // a viewer may look, and only an administrator may ask
        Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync("/api/host/upgrade", viewer, new { version = "2026.12.20.900" })).Status);
        Assert.Empty(asked);

        var (status, accepted) = await PostAsync("/api/host/upgrade", _admin, new { version = "2026.12.20.900" });
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(["2026.12.20.900"], asked);
        Assert.Equal("release", (string?)accepted!["action"]);
        var change = Assert.Single(accepted["changes"]!.AsArray())!;
        Assert.Equal(old, (string?)change["before"]);
        Assert.Equal(newer, (string?)change["after"]);

        // the host pulls the images first: this machine holds none, so the upgrade ends there, before a service is stopped
        await upgrades.Settled;
        var (_, after) = await GetAsync(viewer);
        Assert.Null(after!["upgrade"]!["running"]);
        Assert.Contains("is not on this machine after the pull", (string?)after["upgrade"]!["last"]!["problem"]);
        Assert.Equal("release", (string?)after["upgrade"]!["last"]!["action"]);
        // the release's commit, with its page on GitHub, and whom the host trusts
        Assert.Equal(new string('c', 40), (string?)after["upgrade"]!["last"]!["commit"]);
        Assert.Equal($"https://github.com/DbDataSync/DbDataKit/commit/{new string('c', 40)}", (string?)after["upgrade"]!["last"]!["commitUrl"]);
        Assert.Equal("https://github.com/DbDataSync/DbDataKit/.github/workflows/suite-release.yml on refs/heads/main or refs/tags/dbdatakit/v*",
            (string?)after["upgrade"]!["trust"]!["signer"]);
        Assert.Empty(after["upgrade"]!["trust"]!["commits"]!.AsArray());

        var (refused, why) = await PostAsync("/api/host/rollback", _admin);
        Assert.Equal(HttpStatusCode.Conflict, refused);
        Assert.Contains("the host keeps no way back of an upgrade", (string?)why!["error"]);
        Assert.Equal(HttpStatusCode.Conflict, (await PostAsync("/api/host/upgrade", _admin, new { version = "not a version" })).Status);
    }

    [Fact]
    public async Task A_console_outside_a_host_is_refused_an_upgrade()
    {
        await StartConsoleAsync(null);

        var (status, body) = await PostAsync("/api/host/finish", _admin);

        Assert.Equal(HttpStatusCode.Conflict, status);
        Assert.Contains("does not run under the host service", (string?)body!["error"]);
    }

    [Fact]
    public void The_way_back_lists_each_image_the_upgrade_changed_and_the_last_upgrade_says_why_the_state_container_stayed()
    {
        var view = ConsoleHostServices.Upgrade(JsonNode.Parse("""
            {"allowed":true,"why":null,"release":{"version":"2026.12.20.900","commit":"abcd","commitUrl":"https://github.com/o/r/commit/abcd","byListedCommit":true},
             "trust":{"signer":"w on refs/heads/main","commits":[{"commit":"abcd","commitUrl":"https://github.com/o/r/commit/abcd"}]},
             "wayBack":{"release":"2026.12.20.900","commit":"abcd","commitUrl":"https://github.com/o/r/commit/abcd","taken":"2026-12-20T09:12:00.0000000+00:00","state":"dbdatakit_before_upgrade",
             "before":{"console":"c@sha256:1","runner":"r@sha256:1","state":"p@sha256:1"},"after":{"console":"c@sha256:1","runner":"r@sha256:2","state":"p@sha256:2"}},
             "running":null,"last":{"action":"release","version":"2026.12.20.900","finished":"2026-12-20T09:13:00Z","problem":null,"note":"The state container stays on p@sha256:1"}}
            """)!.AsObject());

        Assert.True(view.Allowed);
        Assert.Equal("2026.12.20.900", view.WayBack!.Release);
        Assert.Equal([new HostImageChange("runner", "r@sha256:1", "r@sha256:2"), new HostImageChange("state", "p@sha256:1", "p@sha256:2")], view.WayBack.Images);
        Assert.Equal(new DateTimeOffset(2026, 12, 20, 9, 12, 0, TimeSpan.Zero), view.WayBack.Taken);
        Assert.Null(view.Last!.Problem);
        Assert.Equal("The state container stays on p@sha256:1", view.Last.Note);
        Assert.Equal(new HostReleaseView("2026.12.20.900", "abcd", "https://github.com/o/r/commit/abcd", true), view.Release);
        Assert.Equal("abcd", view.WayBack.Commit);
        Assert.Equal("https://github.com/o/r/commit/abcd", Assert.Single(view.Trust!.Commits).CommitUrl);
    }

    // a container platform that holds no image and has no container
    private sealed class NoImages : IServiceContainers
    {
        public string Name => "fake";
        public Task<ServiceImage?> ImageAsync(string image, CancellationToken cancel) => Task.FromResult<ServiceImage?>(null);
        public Task PullAsync(string image, CancellationToken cancel) => Task.CompletedTask;
        public Task<IReadOnlyList<ServiceContainer>> ListAsync(string host, CancellationToken cancel) => Task.FromResult<IReadOnlyList<ServiceContainer>>([]);
        public Task<ServiceContainer?> FindAsync(string name, CancellationToken cancel) => Task.FromResult<ServiceContainer?>(null);
        public Task<string> CreateAsync(ServiceContainerSpec spec, CancellationToken cancel) => throw new InvalidOperationException("not expected");
        public Task StartAsync(string id, CancellationToken cancel) => throw new InvalidOperationException("not expected");
        public Task StopAsync(string id, int seconds, CancellationToken cancel) => throw new InvalidOperationException("not expected");
        public Task RemoveAsync(string id, CancellationToken cancel) => throw new InvalidOperationException("not expected");
        public Task<(int ExitCode, string Stdout, string Stderr)> ExecAsync(string id, IReadOnlyList<string> command, CancellationToken cancel) => throw new InvalidOperationException("not expected");
        public Task<(int ExitCode, string Stdout, string Stderr)> ExecAsync(string id, IReadOnlyList<string> command, ReadOnlyMemory<byte> input, CancellationToken cancel) => throw new InvalidOperationException("not expected");
        public Task<string> CreateAsync(StateContainerSpec spec, CancellationToken cancel) => throw new InvalidOperationException("not expected");
    }

    [Fact]
    public void A_row_takes_its_digest_from_the_image_and_one_word_from_its_state()
    {
        Assert.Equal(new HostServiceRow("state", "postgres@sha256:ab", "sha256:ab", "starting", "running", "starting", null),
            ConsoleHostServices.Row(new HostServiceHealth("state", "postgres@sha256:ab", "running", "starting", null)));
        Assert.Equal(new HostServiceRow("runner", "runner:latest", null, "not started", null, null, null),
            ConsoleHostServices.Row(new HostServiceHealth("runner", "runner:latest", null, null, null)));
        // a running image no release the host holds attests
        Assert.Equal("unreleased Runner build", ConsoleHostServices.Row(new HostServiceHealth("runner", "sha256:9", "running", null, null, "unreleased Runner build")).Build);
    }

    /// <summary>
    /// The console gives its host the outbound list of the Runner beside it, from runner.yaml of the Runner's configuration folder in the central repository: at once,
    /// not again while the list is the same, and again after it changes. A server the console calls at another machine's name is not beside it.
    /// </summary>
    [Fact]
    public async Task The_console_gives_its_host_the_list_of_the_Runner_beside_it_after_each_change()
    {
        if (OperatingSystem.IsWindows()) return;   // the host's endpoint is a Unix socket in a Linux container
        var given = new System.Collections.Concurrent.ConcurrentQueue<JsonObject>();
        var api = FakeHost();
        api.Outbound = (request, _) =>
        {
            given.Enqueue(request);
            return Task.FromResult(new JsonObject { ["outbound"] = new JsonObject { ["service"] = (string?)request["service"], ["changed"] = true, ["applied"] = true, ["note"] = null } });
        };
        var endpoint = Serve(api, "console");
        await StartConsoleAsync(endpoint);
        var registry = _app!.Services.GetRequiredService<ConsoleInstances>().Registry;
        var beside = TestJoins.Listed(registry, new Uri("https://runner:7840"), "runner-beside", "runner", DbDataKit.Trust.SuiteKinds.Runner, DbDataKit.Web.Trust.ServerRole.Admin);
        TestJoins.Listed(registry, new Uri("https://other.example.com:7840"), "runner-elsewhere", "far runner", DbDataKit.Trust.SuiteKinds.Runner, DbDataKit.Web.Trust.ServerRole.Admin);
        var repository = _app.Services.GetRequiredService<ConsoleConfigRepository>();
        void Write(string instance, string text)
        {
            var file = Path.Combine(repository.Directory, "servers", instance, "runner.yaml");
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, text);
            repository.Commit([file], "Set the outbound list");
        }
        Write(beside.InstanceId, "schema: runner/2\noutbound:\n  - https://api.example.com\n");
        Write("runner-elsewhere", "schema: runner/2\noutbound:\n  - https://far.example.com\n");
        var egress = new ConsoleHostEgress(_app.Services.GetRequiredService<ConsoleConfigDistribution>(), _app.Services.GetRequiredService<ConsoleInstances>(),
            _app.Services.GetRequiredService<Microsoft.Extensions.Logging.ILogger<ConsoleHostEgress>>(), endpoint);

        Assert.Single(await egress.GiveAsync(CancellationToken.None));
        var first = Assert.Single(given);
        Assert.Equal("runner", (string?)first["service"]);
        Assert.Equal(["https://api.example.com"], first["entries"]!.AsArray().Select(e => (string)e!));

        Assert.Empty(await egress.GiveAsync(CancellationToken.None));
        Write(beside.InstanceId, "schema: runner/2\noutbound:\n  - https://api.example.com\n  - tcp://host.internal:1433\n");
        Assert.Single(await egress.GiveAsync(CancellationToken.None));
        Assert.Equal(2, given.Last()["entries"]!.AsArray().Count);
        Assert.DoesNotContain(given, g => g.ToJsonString().Contains("far.example.com", StringComparison.Ordinal));

        // the Runner's list also names the OpenBao nodes of its group's zone: one on the machine the console's address names is this machine, at host.internal
        var trust = _app.Services.GetRequiredService<ConsoleSuiteTrust>();
        var console = _app.Services.GetRequiredService<ConsoleSettings>().Public.Host;
        Assert.Null(trust.SavePolicy($"schema: trust-policy/1\nzones:\n  - name: work\n    groups: [runner/main]\n    vault:\n      nodes:\n" +
            $"        - machine: vault-1.example.com\n        - machine: {console}\n        - machine: vault-3.example.com\n        - machine: vault-4.example.com\n          voter: false\n  - name: dmz\n    groups: [gateway/edge]\n    vault:\n      nodes: [{{machine: dmz.example.com}}]\n"));
        var withVaults = new ConsoleHostEgress(_app.Services.GetRequiredService<ConsoleConfigDistribution>(), _app.Services.GetRequiredService<ConsoleInstances>(),
            _app.Services.GetRequiredService<Microsoft.Extensions.Logging.ILogger<ConsoleHostEgress>>(), endpoint, trust: trust, settings: _app.Services.GetRequiredService<ConsoleSettings>());
        Assert.Equal(["https://api.example.com", "tcp://host.internal:1433", "https://vault-1.example.com:8200", "https://host.internal:8200", "https://vault-3.example.com:8200", "https://vault-4.example.com:8200"],
            withVaults.Lists()["runner"]);
        // a policy with no zones has its one zone's node where it names it: nowhere until setup names the console's machine
        Assert.Null(trust.SavePolicy("schema: trust-policy/1\n"));
        Assert.Equal(["https://api.example.com", "tcp://host.internal:1433"], withVaults.Lists()["runner"]);
        Assert.True(trust.NameDefaultVaultNode(console).Written);
        Assert.Equal(["https://api.example.com", "tcp://host.internal:1433", "https://host.internal:8200"], withVaults.Lists()["runner"]);
    }

    /// <summary>
    /// The host is given the Gateway's list from its configuration folder (<c>gateway/outbound.yaml</c>) and the console's own: <c>outbound.yml</c> of its repository with the servers it manages,
    /// leaving out a server beside it, which it reaches over the networks between them.
    /// </summary>
    [Fact]
    public async Task The_console_gives_its_host_the_Gateways_list_and_its_own_with_the_servers_it_manages()
    {
        if (OperatingSystem.IsWindows()) return;   // the host's endpoint is a Unix socket in a Linux container
        var given = new System.Collections.Concurrent.ConcurrentQueue<JsonObject>();
        var api = FakeHost();
        api.Outbound = (request, _) =>
        {
            given.Enqueue(request);
            return Task.FromResult(new JsonObject { ["outbound"] = new JsonObject { ["service"] = (string?)request["service"], ["changed"] = true, ["applied"] = true, ["note"] = null } });
        };
        var endpoint = Serve(api, "console");
        await StartConsoleAsync(endpoint);
        var registry = _app!.Services.GetRequiredService<ConsoleInstances>().Registry;
        var gateway = TestJoins.Listed(registry, new Uri("https://gateway:7820"), "gateway-beside", "gateway", DbDataKit.Trust.SuiteKinds.Gateway, DbDataKit.Web.Trust.ServerRole.Admin);
        TestJoins.Listed(registry, new Uri("https://far.example.com:7840"), "runner-elsewhere", "far runner", DbDataKit.Trust.SuiteKinds.Runner, DbDataKit.Web.Trust.ServerRole.Admin);
        var repository = _app.Services.GetRequiredService<ConsoleConfigRepository>();
        void Write(string path, string text)
        {
            var file = Path.Combine(repository.Directory, path);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, text);
            repository.Commit([file], "Set an outbound list");
        }
        Write(Path.Combine("servers", gateway.InstanceId, "gateway", "outbound.yaml"), "schema: gateway-outbound/1\noutbound:\n  - https://login.example.com\n");
        var own = _app.Services.GetRequiredService<ConsoleOutboundParts>();
        var egress = new ConsoleHostEgress(_app.Services.GetRequiredService<ConsoleConfigDistribution>(), _app.Services.GetRequiredService<ConsoleInstances>(),
            _app.Services.GetRequiredService<Microsoft.Extensions.Logging.ILogger<ConsoleHostEgress>>(), endpoint, own: own);

        // no outbound.yml: the console connects anywhere, and so does its container
        Assert.Equal(["https://login.example.com"], egress.Lists()["gateway"]);
        Assert.Null(egress.Lists()["console"]);

        Write("outbound.yml", "schema: console-outbound/1\noutbound:\n  - https://api.openai.com\n");
        own.Refresh.RefreshOnce();
        egress.KeepManaged();
        Assert.Equal(["https://api.openai.com", "tcp://far.example.com:7840"], egress.Lists()["console"]);
        own.Gate.Check(ConsoleOutbound.ServerCallOperation, "far.example.com", 7840);
        own.Gate.Check(ConsoleOutbound.ServerCallOperation, "gateway", 7820);
        Assert.Throws<DbDataKit.Outbound.OutboundRefusedException>(() => own.Gate.Check(ConsoleOutbound.ModelOperation, "api.example.com", 443));

        await egress.GiveAsync(CancellationToken.None);
        Assert.Contains(given, g => (string?)g["service"] == "gateway");
        Assert.Contains(given, g => (string?)g["service"] == "console" && g["entries"]!.AsArray().Count == 2);
        // the refusal is in the console's audit
        Assert.Contains(_app.Services.GetRequiredService<AuditLog>().Read(new AuditQuery(Verb: DbDataKit.Web.Trust.StateOutboundAudit.Verb)), r => r.Entry.TargetId == "api.example.com:443");
    }

    /// <summary>A line <c>outbound:</c> left in the console's <c>settings.yaml</c> stops the start, naming where the list is kept now.</summary>
    [Fact]
    public void An_outbound_line_left_in_settings_yaml_stops_the_start_naming_outbound_yml()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(Path.Combine(_directory, "settings.yaml"), "outbound:\n  - https://api.openai.com\n");
        var settings = new ConsoleSettings(_directory, new Uri("https://localhost:0"));
        var refused = Assert.ThrowsAny<Exception>(() => TestConsole.Build(settings, ConsoleHost.Certificate(_directory), _ => { }, webRoot: _directory));
        Assert.Contains("outbound.yml", refused.Message);
        Assert.Contains("settings.yaml", refused.Message);
    }

    // serves the host API on a socket of the test's own as the relay of the container of service does, and returns its endpoint
    private string Serve(HostApi api, string service)
    {
        Directory.CreateDirectory(_directory);
        var path = Path.Combine(_directory, "host.sock");
        var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        listener.Bind(new UnixDomainSocketEndPoint(path));
        listener.Listen();
        var cancel = _stop.Token;
        _ = Task.Run(async () =>
        {
            using (listener)
                while (true)
                {
                    Socket accepted;
                    try
                    {
                        accepted = await listener.AcceptAsync(cancel);
                    }
                    catch (Exception e) when (e is OperationCanceledException or SocketException or ObjectDisposedException)
                    {
                        return;
                    }
                    _ = Task.Run(async () =>
                    {
                        using var _ = accepted;
                        await using var socket = new NetworkStream(accepted, ownsSocket: false);
                        await using var host = api.Accept(service);
                        try
                        {
                            await Task.WhenAny(socket.CopyToAsync(host, cancel), host.CopyToAsync(socket, cancel));
                        }
                        catch (Exception e) when (e is IOException or OperationCanceledException)
                        {
                            // the client closed its end
                        }
                    });
                }
        });
        return "unix:" + path;
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        _http?.Dispose();
        if (_app is not null)
        {
            try { await _app.StopAsync(); } catch (ObjectDisposedException) { }
            await _app.DisposeAsync();
        }
        _stop.Dispose();
        TestFolders.Delete(_directory);
    }
}
