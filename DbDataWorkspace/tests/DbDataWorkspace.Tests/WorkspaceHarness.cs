using DbDataKit.Testing.State;
using DbDataKit.Testing.Suite;
using DbDataKit.Authoring.Server;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using DbDataKit.Sandbox;
using DbDataKit.State;
using DbDataKit.Web.Trust;
using DbDataWorkspace.Server;
using Microsoft.AspNetCore.Builder;

namespace DbDataWorkspace.Tests;

/// <summary>
/// A real Workspace server in a directory of its own, on a test database of the run's engine (<see cref="TestStateDatabase"/>), admitted and called the way a console does (<see cref="TestSuiteConsole"/>). A call asks for its own token (a token is good for one call).
/// </summary>
internal sealed class WorkspaceHarness : IAsyncDisposable
{
    public string Directory { get; } = System.IO.Directory.CreateTempSubdirectory("ddw-").FullName;
    public TestSuiteConsole SuiteConsole { get; } = new();
    public ConsoleIdentity Console => SuiteConsole.Identity;
    public List<string> Log { get; } = [];
    public WorkspaceSettings Settings { get; private set; } = null!;
    public HttpClient Http { get; private set; } = null!;
    /// <summary>The server's instance id, which its suite certificate names and the console's tokens are for.</summary>
    public string InstanceId { get; private set; } = null!;
    public TestStateDatabase? Scratch { get; private set; }
    private WebApplication app = null!;

    /// <summary>Starts the server on <paramref name="engine"/> (null is the run's engine; a server engine that is not set up skips the test).</summary>
    public static async Task<WorkspaceHarness> StartAsync(string? engine = null, ServerRole ceiling = ServerRole.Admin | ServerRole.Author | ServerRole.Approver, WorkspaceAppSettings? apps = null, string? buildExecutable = null, IReadOnlyList<string>? integrationSources = null, StateHousekeepingSettings? housekeeping = null, IReadOnlyList<string>? outbound = null, bool development = false, SandboxServiceSettings? sandbox = null, string? runnerPlatform = null, string? serverYamlLines = null, IReadOnlyList<DbDataKit.Authoring.IProjectKind>? moreKinds = null, DbDataKit.Secrets.ISecretResolver? gitSecrets = null, DbDataKit.Authoring.Server.IBuildEngine? buildEngine = null)
    {
        var harness = new WorkspaceHarness();
        harness.Scratch = TestStateDatabase.CreateFor(harness.Directory, engine);
        try { await harness.StartAsync(ceiling, apps, buildExecutable, integrationSources, housekeeping, outbound, development, sandbox, runnerPlatform, serverYamlLines, moreKinds, gitSecrets, buildEngine); }
        catch
        {
            // a start that fails leaves no database or folder behind; the start's own error goes on its way
            await harness.DisposeAsync();
            throw;
        }
        return harness;
    }

    private async Task StartAsync(ServerRole ceiling, WorkspaceAppSettings? apps, string? buildExecutable, IReadOnlyList<string>? integrationSources, StateHousekeepingSettings? housekeeping, IReadOnlyList<string>? outbound, bool development, SandboxServiceSettings? sandbox, string? runnerPlatform, string? serverYamlLines, IReadOnlyList<DbDataKit.Authoring.IProjectKind>? moreKinds, DbDataKit.Secrets.ISecretResolver? gitSecrets, DbDataKit.Authoring.Server.IBuildEngine? buildEngine)
    {
        if (Scratch is not null || housekeeping is not null)
            new StateSettingsWriter().Write(Path.Combine(Directory, "server.yaml"), (Scratch?.Settings ?? new StateSettings()) with { Housekeeping = housekeeping ?? StateHousekeepingSettings.Defaults });
        if (serverYamlLines is not null) File.AppendAllText(Path.Combine(Directory, "server.yaml"), "\n" + serverYamlLines);
        var resolved = WorkspaceState.Resolve(Directory, Scratch is null ? null : Scratch.Environment);
        Settings = new WorkspaceSettings(Directory, new Uri("https://127.0.0.1:0")) { State = resolved.Settings, StateSources = resolved.Sources, Apps = apps, BuildEngine = buildEngine ?? ScriptBuildEngine.Of(buildExecutable), IntegrationSources = integrationSources, RunnerPlatform = runnerPlatform, Development = development, MoreKinds = moreKinds, GitSecrets = gitSecrets,
            // no launcher answers on this socket, and sandbox.missing is allow: a machine with no container platform whose administrator allowed that
            Sandbox = sandbox ?? new SandboxServiceSettings(SandboxMissing.Allow, Path.Combine(Directory, "no-sandbox-launcher.sock"), Path.Combine(Directory, "no-sandbox-launcher")) };
        // the outbound list is kept in workspace.yaml of the server's copy of the console's configuration, as `outbound set` stores it
        if (outbound is not null)
            new DbDataKit.Web.Trust.GroupOutboundList(WorkspaceConfig.Open(WorkspaceConfig.Copy(Settings.Volume))).Save(outbound, new DbDataKit.Config.Git.GitAuthor("Test", "test@example.com"));
        app = WorkspaceServer.Build(Settings, WorkspaceServer.Certificate(Directory), Log.Add);
        // the server is admitted as a join admits it: it serves its suite certificate and takes the console's tokens up to the ceiling
        InstanceId = GroupIdentity.InstanceId(new GroupSettings(WorkspaceState.Open(Directory, Settings.State, Scratch is null ? null : Scratch.Environment)), "workspace");
        await SuiteConsole.AdmitAsync(Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<SuiteTrustService>(app.Services).Folder,
            DbDataKit.Trust.SuiteKinds.Workspace, null, InstanceId, ceiling);
        await app.StartAsync();
        var url = new Uri(app.Urls.First());
        Http = new HttpClient(await SuiteConsole.HandlerAsync(DbDataKit.Trust.SuiteKinds.Workspace, null)) { BaseAddress = url };
    }

    public string Token(string user, ServerRole role, IReadOnlyDictionary<string, ServerRole>? projects = null) =>
        Console.Issuer().Issue(new ConsoleTokenRequest(InstanceId, user, user, role, projects));

    public async Task<(HttpResponseMessage Response, JsonNode? Body)> Send(string user, ServerRole role, HttpMethod method, string path, string? json = null, IReadOnlyDictionary<string, ServerRole>? projects = null)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.TryAddWithoutValidation(ManagementAuthentication.TokenHeader, Token(user, role, projects));
        if (json is not null) request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        var response = await Http.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        if (text.Length == 0) return (response, null);
        try { return (response, JsonNode.Parse(text)); }
        catch (System.Text.Json.JsonException) { return (response, null); }       // a page or a plain sentence, not JSON
    }

    public Task<(HttpResponseMessage Response, JsonNode? Body)> AsAda(HttpMethod method, string path, string? json = null) => Send("ada", ServerRole.Author, method, path, json);

    public Task<(HttpResponseMessage Response, JsonNode? Body)> AsAdmin(HttpMethod method, string path, string? json = null) => Send("root", ServerRole.Admin, method, path, json);

    /// <summary>A store over the server's own state, to read what the server wrote.</summary>
    public WorkspaceStore Store() => new(WorkspaceState.Open(Directory, Settings.State, Scratch is null ? null : Scratch.Environment));

    /// <summary>The server's outbound gate, the one its own code connects through.</summary>
    public DbDataKit.Outbound.OutboundGate Outbound => Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<DbDataKit.Outbound.OutboundGate>(app.Services);

    /// <summary>The server's services, for a test that reads what the server registered.</summary>
    public IServiceProvider Services => app.Services;

    /// <summary>The server's management audit in its state.</summary>
    public IReadOnlyList<AuditEntry> Audit() => DbDataKit.State.Api.StateAuditLog.Management(WorkspaceState.Open(Directory, Settings.State, Scratch is null ? null : Scratch.Environment), WorkspaceState.ServiceId).Read(1000);

    public async ValueTask DisposeAsync()
    {
        // a harness whose start failed has no client and no host
        Http?.Dispose();
        if (app is not null)
        {
            await app.StopAsync();
            await app.DisposeAsync();
        }
        Scratch?.Dispose();
        SuiteConsole.Dispose();
        try
        {
            foreach (var file in System.IO.Directory.EnumerateFiles(Directory, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
            System.IO.Directory.Delete(Directory, true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
