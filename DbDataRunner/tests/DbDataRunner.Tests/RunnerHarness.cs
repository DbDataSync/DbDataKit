using DbDataKit.Runner.Api;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using DbDataKit.Monitoring;
using DbDataKit.Runner;
using DbDataKit.State;
using DbDataKit.Testing.State;
using DbDataKit.Testing.Suite;
using DbDataKit.Runner.Client;
using DbDataKit.Web.Trust;
using DbDataRunner.Server;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace DbDataRunner.Tests;

/// <summary>
/// A real DbDataRunner server in a directory of its own (HTTPS on a free port, the real task host from the server project's build output, the task processes real), over a state on the run's engine (or the one the test names), with a console
/// admitting it and calling its management API the way a console does (<see cref="TestSuiteConsole"/>).
/// </summary>
public sealed class RunnerHarness : IAsyncDisposable
{
    private readonly TestStateDatabase? _database;
    private readonly TestSuiteConsole _console = new();
    private readonly List<string> _log = [];
    private HttpClient? _http;
    private WebApplication? _app;
    private readonly bool _ownsDirectory;

    /// <param name="staging">Whether this runner follows staged versions and activates them (R17). Off by default: the older tests drive the manual publish API and expect a staged version to stay staged until they activate it.</param>
    /// <param name="allowEveryVersion">Every version of every package runs unsandboxed, allowed by "test" (the tests of the sandbox rule turn it off).</param>
    /// <param name="sharedState">The state of another harness: a second runner of the same group.</param>
    public RunnerHarness(string? engine = null, TimeSpan? tick = null, TimeSpan? grace = null, IReadOnlyList<string>? channels = null, StateSettings? sharedState = null, string? directory = null, long? maxArtifactBytes = null, TimeSpan? lease = null, bool staging = false, Func<PackageManifest, string?>? stagingContracts = null, TimeSpan? activationMaxWait = null, bool allowEveryVersion = true, IReadOnlyList<string>? strayChannels = null)
    {
        // a short path: the socket's directory is in it, and a Unix socket's path has a small limit
        Directory = directory ?? System.IO.Directory.CreateTempSubdirectory("dbdr-").FullName;
        _ownsDirectory = directory is null;
        _database = sharedState is null ? TestStateDatabase.CreateFor(Directory, engine) : null;
        Settings = new RunnerSettings(Directory, new Uri("https://127.0.0.1:0"))
        {
            State = sharedState ?? _database!.ResolvedSettings,
            Tick = tick ?? TimeSpan.FromMilliseconds(100),
            CancellationGrace = grace ?? TimeSpan.FromSeconds(10),
            InstanceHeartbeat = TimeSpan.FromSeconds(1),
            Channels = channels ?? ["dev"],
            StrayChannels = strayChannels ?? [],
            TaskHostPath = ServerBuild.TaskHost,
            BuiltinDirectory = Path.Combine(ServerBuild.Directory, DbDataKit.Runner.BuiltInPackages.Folder),
            MaxArtifactBytes = maxArtifactBytes ?? RunnerPublishing.DefaultMaxArtifactBytes,
            Secrets = new DbDataKit.Secrets.SecretResolverChain([new DbDataKit.Secrets.EnvSecretProvider(k => k == "DBDATAKIT_SECRET_SHOP_HOOK" ? WebhookSecret : null)]),
            InstanceLeaseOverride = lease,
            Staging = staging,
            StagingContracts = stagingContracts,
            ActivationMaxWait = activationMaxWait ?? TimeSpan.FromMinutes(10),
            UnsandboxedAllowance = allowEveryVersion ? EveryVersion : null,
        };
        State = RunnerState.Open(Directory, Settings.State, null, Settings.Group);
        // the harness reads and writes the bindings in the runner's copy, as the server does
        DbDataKit.Runner.Api.RunnerConfigCopyApi.UseBindings(State, DbDataKit.Runner.Api.RunnerConfigCopyApi.Open(Settings.Volume));
    }

    /// <summary>The allowance the tests that are not about the sandbox give every version: the sample packages are author code that is not written for hosted connections, and run as they did before the sandbox.</summary>
    private static BindingGrant EveryVersion(string package, string channel, string version) => new("test", DateTimeOffset.UnixEpoch, "every version, for a test");

    /// <summary>The value of the secret <c>shop_hook</c> in the runner's secret store (what a signed webhook is signed with).</summary>
    public const string WebhookSecret = "s3cret-for-tests";

    public string Directory { get; }

    /// <summary>An environment for a command on this runner's directory: the state variables name the runner's state, every other name is unset.</summary>
    public Func<string, string?> StateVariables => name => name switch
    {
        SuiteEnvironment.StateEngineVariable => Settings.State.Engine,
        SuiteEnvironment.StateConnectionVariable => Settings.State.ConnectionString,
        _ => null,
    };

    /// <summary>The test database the runner's state is on; null when the harness shares another harness's state.</summary>
    public TestStateDatabase? Database => _database;

    /// <summary>The console the harness pairs as: what signs its tokens and, in a test of a DDL run, the control service's approval.</summary>
    public ConsoleIdentity Console => _console.Identity;

    /// <summary>The test's console, which admitted this runner.</summary>
    public TestSuiteConsole SuiteConsole => _console;

    /// <summary>The runner engine of the running server.</summary>
    public RunnerEngine Engine => _app!.Services.GetRequiredService<RunnerEngine>();

    public RunnerSettings Settings { get; set; }

    /// <summary>The running server's services (the telemetry test flushes its exporters through them).</summary>
    public IServiceProvider Services => _app!.Services;

    /// <summary>The runner's trust folder: its suite certificate and the policy it holds.</summary>
    public DbDataKit.Trust.SuiteTrustFolder TrustFolder => _app!.Services.GetRequiredService<SuiteTrustService>().Folder;

    public StateDatabase State { get; }

    public IReadOnlyList<string> Log => _log;

    public Uri Url { get; private set; } = null!;

    public string InstanceId => RunnerServer.InstanceId(State);

    public RunStore Runs => new(State, RunnerState.EngineService);

    public AuditLog Audit => new(State, RunnerState.ServiceId);

    /// <summary>The Runner's management audit in its state: each operation's call and each upgrade call, as the server recorded it.</summary>
    public IReadOnlyList<DbDataKit.Web.Trust.AuditEntry> ManagementAudit(int limit = 100) => DbDataKit.State.Api.StateAuditLog.Management(State, RunnerState.ServiceId).Read(limit);

    /// <summary>Puts the sample package into the runner's state, as <c>package install</c> does.</summary>
    public PackageInstalled Install(params PackageTask[] tasks)
    {
        var manifest = SamplePackage.WriteManifest(SamplePackage.Manifest(tasks));
        return RunnerPackageInstaller.Install(State, manifest, SamplePackage.Directory, "dev", "test");
    }

    /// <summary>A link to this runner for the person <paramref name="person"/> holding <paramref name="roles"/>, as the console's calls for a person are (what <see cref="RunnerPublishClient.ForLink"/> takes).</summary>
    public DbDataKit.State.IDefinitionsLink Link(ServerRole roles, string person = "ada") => _console.Link(Url, DbDataKit.Trust.SuiteKinds.Runner, Settings.Group, InstanceId, person, roles);

    public async Task StartAsync()
    {
        _app = RunnerServer.Build(Settings, RunnerServer.Certificate(Directory), _log.Add, State);
        // the runner is admitted as a join admits it, so it serves its suite certificate and takes the console's tokens
        await _console.AdmitAsync(_app.Services.GetRequiredService<SuiteTrustService>().Folder, DbDataKit.Trust.SuiteKinds.Runner, Settings.Group, InstanceId);
        await _app.StartAsync();
        Url = new Uri(_app.Urls.First());
    }

    /// <summary>Stops the server the way a service manager's stop does: the host's own graceful stop.</summary>
    public async Task StopAsync()
    {
        if (_app is null) return;
        await _app.StopAsync();
        await _app.DisposeAsync();
        _app = null;
    }

    private async Task<HttpClient> ClientAsync() =>
        _http ??= new HttpClient(await _console.HandlerAsync(DbDataKit.Trust.SuiteKinds.Runner, Settings.Group)) { BaseAddress = Url };

    /// <summary>A call as a person holding <paramref name="role"/> (the join allows up to an administrator). <paramref name="token"/> false sends none.</summary>
    public async Task<(HttpStatusCode Status, JsonNode? Body)> CallAsync(HttpMethod method, string path, ServerRole role, object? body = null, string subject = "ada", bool token = true)
    {
        var http = await ClientAsync();
        using var request = new HttpRequestMessage(method, path);
        if (token) request.Headers.TryAddWithoutValidation(ManagementAuthentication.TokenHeader, _console.Token(InstanceId, subject, role, char.ToUpperInvariant(subject[0]) + subject[1..]));
        if (body is not null) request.Content = JsonContent.Create(body);
        using var response = await http.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        return (response.StatusCode, text.Length == 0 ? null : JsonNode.Parse(text));
    }

    /// <summary>A POST of raw bytes with the headers given, with a token of <paramref name="role"/> or, when it is null, none (a sender that signs its body).</summary>
    public async Task<(HttpStatusCode Status, JsonNode? Body)> PostRawAsync(string path, byte[] body, IReadOnlyDictionary<string, string>? headers = null, ServerRole? role = null)
    {
        var http = await ClientAsync();
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new ByteArrayContent(body) };
        if (role is { } r) request.Headers.TryAddWithoutValidation(ManagementAuthentication.TokenHeader, _console.Token(InstanceId, "ada", r, "Ada"));
        foreach (var (name, value) in headers ?? new Dictionary<string, string>()) request.Headers.TryAddWithoutValidation(name, value);
        using var response = await http.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        return (response.StatusCode, text.Length == 0 ? null : JsonNode.Parse(text));
    }

    public Task<(HttpStatusCode Status, JsonNode? Body)> GetAsync(string path, ServerRole role = ServerRole.Viewer, string subject = "ada") => CallAsync(HttpMethod.Get, path, role, null, subject);

    public Task<(HttpStatusCode Status, JsonNode? Body)> PostAsync(string path, ServerRole role = ServerRole.Operator, object? body = null, string subject = "ada") => CallAsync(HttpMethod.Post, path, role, body, subject);

    /// <summary>Waits for <paramref name="condition"/> to hold, asking every 100 milliseconds; fails with <paramref name="what"/> and the server's log after <paramref name="seconds"/>.</summary>
    public async Task<T> WaitAsync<T>(Func<Task<T?>> probe, string what, int seconds = 60) where T : class
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < until)
        {
            if (await probe() is { } found) return found;
            await Task.Delay(100);
        }

        throw new TimeoutException($"Waited {seconds} seconds for {what}. The server said:\n{string.Join('\n', _log)}");
    }

    /// <summary>
    /// Waits until the scheduler's loop has ended <paramref name="ticks"/> more ticks, and the staging follower (when it runs) as many passes, than when it was called; with <paramref name="due"/>, the ticks
    /// are counted from that moment on (a schedule that would be due then). A test that says nothing happens waits for the loop to have looked, not for a length of time.
    /// </summary>
    public async Task TicksAsync(int ticks = 2, DateTimeOffset? due = null)
    {
        if (due is { } at)
            while (DateTimeOffset.UtcNow < at) await Task.Delay(at - DateTimeOffset.UtcNow);
        var (scheduler, staging) = (Engine.SchedulerTicks, Engine.StagingPasses);
        await WaitAsync(() => Task.FromResult(Engine.SchedulerTicks >= scheduler + ticks && (!Settings.Staging || Engine.StagingPasses >= staging + ticks) ? "ticked" : null),
            $"{ticks} more ticks of the scheduler (at {Engine.SchedulerTicks}, from {scheduler}) and passes of the staging follower (at {Engine.StagingPasses}, from {staging})");
    }

    /// <summary>The runs a client reads with <c>GET /api/v1/runs</c> and the query given.</summary>
    public async Task<JsonArray> RunsAsync(string query = "")
    {
        var (status, body) = await GetAsync("/api/v1/runs" + query);
        Assert.Equal(HttpStatusCode.OK, status);
        return body!["runs"]!.AsArray();
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
        _http?.Dispose();
        _console.Dispose();
        _database?.Dispose();
        if (_ownsDirectory)
            try { System.IO.Directory.Delete(Directory, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* temp */ }
    }
}

/// <summary>The build output of the server's own project, which the build wrote to <c>server-output.txt</c> in this project's output: where the task host is beside the program.</summary>
internal static class ServerBuild
{
    public static string Directory { get; } = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "server-output.txt")).Trim();

    public static string TaskHost { get; } = RunnerTaskHost.Require(null, Directory);
}
