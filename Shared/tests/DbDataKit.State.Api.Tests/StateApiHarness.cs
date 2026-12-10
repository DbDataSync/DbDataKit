using System.Text.Json.Nodes;
using DbDataKit.Secrets;
using DbDataKit.State.Cli;
using DbDataKit.Web.Trust;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using DbDataKit.Testing.State;

namespace DbDataKit.State.Api.Tests;

/// <summary>An audit that keeps what it was given.</summary>
public sealed class MemoryAudit : IAuditLog
{
    private readonly List<AuditEntry> _entries = [];

    public IReadOnlyList<AuditEntry> Entries { get { lock (_entries) return [.. _entries]; } }

    public void Append(AuditEntry entry) { lock (_entries) _entries.Add(entry); }

    public IReadOnlyList<AuditEntry> Read(int limit = 100) => Entries;
}

/// <summary>
/// What the state API's tests share: the password their logins are given, the engines their theories run on and the modules they install. Each
/// test's databases come from the test state library (<see cref="TestStateDatabases"/>).
/// </summary>
public static class StateApiData
{
    public const string Password = "Pl@nted_Secret_Pw9";

    /// <summary>The variable a connection's password refers to as <c>env:STATE_TEST_PASSWORD</c>.</summary>
    public const string PasswordVariable = "STATE_TEST_PASSWORD";

    public static TheoryData<string> Engines => [.. TestEngines.AllIds];

    public static StateModule Module(string name, int migrations = 2) => new(name, StateScopeKind.Install,
        [.. new[] { "CREATE TABLE {table:item} (id {{key}} PRIMARY KEY, label {{text}} NULL);", "CREATE TABLE {table:extra} (id {{key}} PRIMARY KEY);" }.Take(migrations)]);

    public static string EngineName(string engine) => TestEngines.For(engine).Setting;

    /// <summary>The connection string of <paramref name="db"/> with the password written as the reference <c>env:STATE_TEST_PASSWORD</c>.</summary>
    public static string WithPasswordReference(TestStateDatabase db) => db.ConnectionWith(password: "env:" + PasswordVariable);
}

/// <summary>
/// A host with the shared state endpoints and maintenance middleware in front of two stand-in endpoints (<c>/work</c>, and <c>/slow</c> which waits until the test lets it go). Who is calling is the <c>X-Role</c> header
/// (<c>viewer</c>, <c>admin</c> or none) and <c>X-User</c>, in place of a console's token.
/// </summary>
public sealed class StateApiHost : IAsyncDisposable
{
    private readonly WebApplication _app;
    private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _slowStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public StateApiHost(StateManagementOptions options, IMaintenanceGate gate)
    {
        Audit = (MemoryAudit)options.Audit;
        Gate = gate;
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseTestServer();
        _app = builder.Build();
        _app.UseMaintenance(gate, context => RoleOf(context) == "admin");
        _app.MapState(new StateManagement(options), context =>
        {
            var role = RoleOf(context);
            var user = context.Request.Headers["X-User"].FirstOrDefault() ?? "anonymous";
            return StateCaller.FromSession(user, user, needed => role switch
            {
                "admin" => true,
                "viewer" => needed == ServerRole.Viewer,
                _ => false,
            });
        });
        _app.MapGet("/work", () => "done");
        _app.MapGet("/slow", async () =>
        {
            _slowStarted.TrySetResult();
            await _release.Task;
            return "slow done";
        });
        _app.MapGet("/health", () => "ok");
        _app.StartAsync().GetAwaiter().GetResult();
        Client = _app.GetTestClient();
    }

    public MemoryAudit Audit { get; }

    public IMaintenanceGate Gate { get; }

    public HttpClient Client { get; }

    public Task SlowStarted => _slowStarted.Task;

    public void ReleaseSlow() => _release.TrySetResult();

    private static string? RoleOf(HttpContext context) => context.Request.Headers["X-Role"].FirstOrDefault();

    public HttpRequestMessage Request(HttpMethod method, string path, string? role, string user = "alice", string? json = null)
    {
        var request = new HttpRequestMessage(method, path);
        if (role is not null) request.Headers.Add("X-Role", role);
        request.Headers.Add("X-User", user);
        if (json is not null) request.Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json");
        return request;
    }

    public async Task<(HttpResponseMessage Response, string Text)> SendAsync(HttpMethod method, string path, string? role, string user = "alice", string? json = null)
    {
        var response = await Client.SendAsync(Request(method, path, role, user, json));
        return (response, await response.Content.ReadAsStringAsync());
    }

    public static JsonNode Parse(string text) => JsonNode.Parse(text)!;

    public async ValueTask DisposeAsync()
    {
        _release.TrySetResult();
        Client.Dispose();
        await _app.DisposeAsync();
    }

    /// <summary>The options of a product over <paramref name="db"/>: the settings name its engine and connection as written; <paramref name="resolver"/> looks up the references in it.</summary>
    public static StateManagementOptions Options(TestStateDatabase db, IReadOnlyList<StateModule> modules, string? connection = null, Func<ISecretResolver?>? resolver = null, IMaintenanceGate? gate = null, IInstanceDirectory? instances = null, MemoryAudit? audit = null, string settingsFile = "settings.yaml", bool move = false, Func<DbDataKit.State.Engines.Snapshots.MoveOptions, DbDataKit.State.Engines.Snapshots.MoveOptions>? tuneMove = null) =>
        Options(db.EngineId, db.RealConnection, modules, connection, resolver, gate, instances, audit, settingsFile, move, tuneMove);

    /// <summary>The options of a product whose settings name <paramref name="engine"/> and, on a server, <paramref name="connection"/> (else <paramref name="target"/>); on SQLite <paramref name="target"/> is the file.</summary>
    public static StateManagementOptions Options(string engine, string target, IReadOnlyList<StateModule> modules, string? connection = null, Func<ISecretResolver?>? resolver = null, IMaintenanceGate? gate = null, IInstanceDirectory? instances = null, MemoryAudit? audit = null, string settingsFile = "settings.yaml", bool move = false, Func<DbDataKit.State.Engines.Snapshots.MoveOptions, DbDataKit.State.Engines.Snapshots.MoveOptions>? tuneMove = null) =>
        new("testproduct", "testtool", "the test product",
            () => new StateTarget(
                new StateSettings(StateApiData.EngineName(engine), engine == StateEngineIds.Sqlite ? null : connection ?? target) { Namespaces = StateNamespaceSettings.Defaults },
                engine == StateEngineIds.Sqlite ? target : Path.Combine(Path.GetTempPath(), "unused.db"), resolver, settingsFile, StateSources.Defaults),
            modules, StateScope.Install, gate ?? new MaintenanceGate(), audit ?? new MemoryAudit(), InstanceId: "instance-1", Version: "1.2.3", Instances: instances, Move: move, TuneMove: tuneMove);
}
