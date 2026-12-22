using System.Net;
using System.Reflection;
using System.Security.Cryptography.X509Certificates;
using DbDataKit.Authoring.Server;
using DbDataKit.Hosting;
using DbDataKit.Hosting.Certificates;
using DbDataKit.Operations;
using DbDataKit.Outbound;
using DbDataKit.State;
using DbDataKit.State.Api;
using DbDataKit.Web.Trust;
using DbDataKit.Recovery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace DbDataWorkspace.Server;

/// <summary>
/// The DbDataWorkspace server (plan 22a GP31, decision D8): Kestrel over HTTPS with the shared trust code of <c>DbDataKit.Web</c> (pairing, key rotation, the version header, the token check) and a management API a console is the client of.
/// It has no web page of its own. The certificate is self-signed and kept in the server's directory, and a client pins its fingerprint at pairing, so nothing else about it needs to be trusted. It hosts projects and the git workspaces
/// people author them in (<see cref="WorkspaceManagement"/>), their builds and previews; the console deploys a build, and this server calls no Runner or Gateway.
/// </summary>
public static class WorkspaceServer
{
    public static string Version { get; } =
        (typeof(WorkspaceServer).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0").Split('+')[0];

    /// <summary>The server's instance id, made the first time and kept in its state database (<see cref="WorkspaceState"/>) after.</summary>
    public static string InstanceId(string directory, DbDataKit.State.StateSettings? state = null) => InstanceId(new GroupSettings(WorkspaceState.Open(directory, state)));

    private static string InstanceId(IGroupSettings settings) => GroupIdentity.InstanceId(settings, "workspace");

    /// <summary>The server's certificate, made when there is none; one that is due is renewed once the server runs (by its console, or by itself when no console is paired).</summary>
    public static X509Certificate2 Certificate(string directory) => DirectoryCertificate.Load(WorkspaceSettings.VolumeOf(directory), () => WorkspaceSecrets.Open(directory), renewWhenDue: false);

    private sealed record JoinTarget(StateDatabase State, IPairedClientStore Clients, string InstanceId, string Fingerprint);

    /// <summary>The join step of the start: joins the console a <c>join-request.yaml</c> in the server's directory names, while the server listens, so it answers the console's callback.</summary>
    public static async Task JoinAsync(WebApplication app, WorkspaceSettings settings, CancellationToken ct)
    {
        var target = app.Services.GetRequiredService<JoinTarget>();
        try
        {
            await ServerJoin.RunAsync(settings.Directory,
                () => new JoiningServer("workspace", target.InstanceId, Dns.GetHostName(), ServerJoin.AddressFor(settings.Listen), target.Fingerprint, ConsoleSigningKey.Generate()),
                app.Services.GetRequiredService<PendingJoins>(), target.Clients, new JoinedConsoles(new GroupSettings(target.State)), ct,
                outbound: app.Services.GetRequiredService<OutboundGate>(), trust: app.Services.GetRequiredService<SuiteTrustService>().Folder);
        }
        catch (ServerJoinException ex) { throw DbDataKit.Hosting.Startup.StartupStepException.JoinFailed(ex.Console, ex.Answer, ex.Message, ex); }
    }

    /// <summary>What this server's report of what restoring it depends on is built from (<c>GET /api/v1/recovery</c>).</summary>
    private static DbDataKit.Recovery.RecoverySources RecoverySources(WorkspaceSettings settings, string instanceId, ManagementCertificate management, StateDatabase state, DbDataKit.Sandbox.SandboxServiceSettings sandbox)
    {
        var resolved = settings.State is null ? WorkspaceState.Resolve(settings.Directory) : null;
        return new DbDataKit.Recovery.RecoverySources
        {
            Service = WorkspaceSettings.ServiceName,
            Product = WorkspaceSettings.Product,
            Version = Version,
            InstanceId = instanceId,
            DataFolder = settings.Directory,
            Volume = settings.Volume,
            SettingsFile = settings.ServerYaml,
            Listen = [.. (settings.ListenAll.Count > 0 ? settings.ListenAll : [settings.Listen]).Select(u => u.ToString())],
            Certificates = [new("its certificate", Path.Combine(settings.Volume, DbDataKit.Hosting.Certificates.DirectoryCertificate.PfxFileName), () => management.Current)],
            State = settings.State ?? resolved!.Settings,
            StateFrom = settings.State is null ? resolved!.Sources.Connection.ToString() : $"file {settings.ServerYaml}",
            StateDatabase = state,
            RunsService = WorkspaceState.ServiceId,
            Modules = [.. WorkspaceState.Modules.Select(m => m.Name)],
            Configuration = () =>
            [
                new(DbDataKit.Recovery.RecoveryConfigKinds.Projects, "its projects and workspaces", [Path.Combine(settings.Volume, "projects"), Path.Combine(settings.Volume, "workspaces")]),
                new(DbDataKit.Recovery.RecoveryConfigKinds.StateSettings, "its settings in the state", ["its state database"], Note: "the outbound list"),
            ],
            Bootstrap = [new("sandbox", $"launcher {sandbox.Socket}, root {sandbox.Root}, when it does not answer: {sandbox.Missing.ToString().ToLowerInvariant()}", "the sandbox: section of server.yaml")],
            Environment = settings.Variables,
            HostEndpoint = (settings.Variables ?? Environment.GetEnvironmentVariable)(DbDataKit.Secrets.Store.HostApiProtocol.VariableName),
        };
    }

    // the name a change made through the console is recorded under, for the console's repository; a call without a person's name is the server's own
    private static DbDataKit.Config.Git.GitAuthor AuthorOf(HttpContext context) =>
        context.ManagementTokenOrNull() is { } token && ManagementIdentity.CommitAuthor(token) is var (name, email)
            ? new DbDataKit.Config.Git.GitAuthor(name, email)
            : new DbDataKit.Config.Git.GitAuthor("the Workspace server", "workspace@server.invalid");

    public static WebApplication Build(WorkspaceSettings settings, X509Certificate2 certificate, Action<string> log)
    {
        if (settings.Listen.Scheme != Uri.UriSchemeHttps) throw new ArgumentException("A DbDataWorkspace server listens on HTTPS only.", nameof(settings));
        var state = WorkspaceState.Open(settings.Directory, settings.State);
        // the publisher keys of an earlier version, which nothing reads now: a key left in the store is a secret this server has no use for
        try { WorkspaceSecrets.ForgetPublisherKeysAsync(settings.Directory, log).GetAwaiter().GetResult(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Security.Cryptography.CryptographicException)
        {
            log($"The publisher keys of an earlier version could not be deleted from the secret store ({ex.Message}); delete them with `dbdatakit-workspace secret delete <name>`.");
        }
        var instanceId = InstanceId(new GroupSettings(state));
        var files = new PairingFiles(settings.ServerYaml, Group: state);
        var clients = files.Clients();
        // the certificate the console pins, renewed in place: by the console once one is paired, by the server itself until then
        var management = DirectoryCertificate.Manage(settings.Volume, () => WorkspaceSecrets.Open(settings.Directory), certificate, log);

        // the outbound list: the destinations the server's own code may connect to (package sources, the projects' git remotes); a refusal is written to the management audit.
        // The console it joins and its telemetry endpoint are added by the host code.
        var audit = DbDataKit.State.Api.StateAuditLog.Management(state, WorkspaceState.ServiceId, (message, ex) => log(ex is null ? message : $"{message} {ex}"));
        OutboundSettings.RefuseInFile(settings.ServerYaml, WorkspaceOutbound.WhereEdited);
        // the server's settings are workspace.yaml of its copy of the console's configuration
        var configCopy = WorkspaceConfig.Copy(settings.Volume);
        var config = WorkspaceConfig.Open(configCopy);
        var groupOutbound = new GroupOutboundList(config);
        var outboundText = groupOutbound.Text();
        var outbound = new OutboundGate(GroupOutboundList.Read(outboundText), WorkspaceOutbound.Service, new WorkspaceOutbound.Audit(audit), new LogLines(log));
        var outboundRefresh = new GroupOutboundRefresh(groupOutbound, outbound, settings.OutboundRefresh ?? OutboundSettings.ReadRefresh(settings.ServerYaml));
        outboundRefresh.Saw(outboundText);

        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        // service and systemd modes, draining on stop, /health and /version, request limits: the host every DbData server shares
        builder.UseDbDataHost(host =>
        {
            host.Outbound = outbound;
            host.Product = WorkspaceSettings.Product;
            if (settings.SkipFolderPermissionsCheck) host.Loosened.Add(DbDataKit.Hosting.Startup.FolderPermissions.Setting);
            host.Telemetry = DbDataKit.Telemetry.TelemetrySettings.Load(settings.ServerYaml);   // the telemetry: section; off unless it says enabled (plan 22a GP28)
            host.Version = Version;
        });
        builder.WebHost.ConfigureKestrel(o =>
        {
            foreach (var each in settings.ListenAll.Count > 0 ? settings.ListenAll : [settings.Listen])
                o.Listen(DbDataKit.Hosting.Startup.ListenPorts.AddressOf(each), each.Port, listen => listen.UseHttps(management.Served));
        });
        builder.Services.AddSingleton<Microsoft.Extensions.Hosting.IHostedService>(new ManagementCertificateUpkeep(management, () => !clients.All().Any(c => c.Kind == ClientKind.Console), new LogLines(log)));
        // a change of the outbound list made with `outbound set` is applied within the interval
        builder.Services.AddSingleton<Microsoft.Extensions.Hosting.IHostedService>(outboundRefresh);
        // its own state's retention and snapshot, in this process (plan 35 I1): the housekeeping: part of the state section
        builder.Services.AddSingleton<Microsoft.Extensions.Hosting.IHostedService>(new DbDataKit.State.Engines.Housekeeping.StateHousekeeping(state, WorkspaceState.Modules, WorkspaceState.Scope, WorkspaceState.ServiceId,
            settings.State ?? WorkspaceState.Resolve(settings.Directory).Settings, settings.Directory));

        // the sandbox: section: where the sandbox launcher is and what author code does when it does not answer; a value it does not take stops the start
        var sandbox = settings.Sandbox ?? DbDataKit.Sandbox.SandboxServiceSettings.Load(settings.ServerYaml);
        builder.Services.AddSingleton(sandbox);
        builder.Services.AddSingleton(audit);   // the management audit, for a reader in the same process

        // what the join step of the start needs: the joins this server waits on (the console's callback confirms them) and where the joined console is kept
        builder.Services.AddSingleton<PendingJoins>();
        // its suite certificate, renewed from the console it joined, and the policy the console publishes; its links' health for Monitoring
        builder.Services.AddSuiteTrust(settings.Volume, () => WorkspaceSecrets.Open(settings.Directory));
        // the operations read who the current call's token names (the person's name for a commit, and the audit's console and token)
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddSingleton(new JoinTarget(state, clients, instanceId, PairingProof.CertificateFingerprint(certificate)));

        var app = builder.Build();
        app.UseManagementApiVersion();
        app.UseDbDataPipeline();
        app.MapDbDataEndpoints();
        app.MapPairing(new PairingService(instanceId, () => PairingProof.CertificateFingerprint(management.Current!), clients, files.Codes()));
        app.AnnounceToConsole("dbdatakit-workspace", instanceId, () => settings.Listen.Port, clients, files.Codes(), settings.Variables);
        app.MapKeyRotation(new KeyRotationService(instanceId, clients, new MemoryReplayCache()));
        app.MapJoinCallback(app.Services.GetRequiredService<PendingJoins>());
        app.MapSuiteTrust(app.Services.GetRequiredService<SuiteTrustService>());
        if (settings.Development) log($"Development mode: every management call without a token is the user '{DevelopmentAdministrator.Name}', with every server role.");
        app.UseManagementAuthentication(new ConsoleTokenValidator(instanceId, clients, new MemoryReplayCache()), refused => log($"A call was refused ({refused.Failure}): {refused.Detail}"),
            development: settings.Development);
        // maintenance mode (plan 29b, C05): after the token check, so a request from an administrator is known, and before the product's own calls
        var maintenance = new MaintenanceGate();
        app.UseMaintenance(maintenance, context => context.ManagementTokenOrNull() is { } token && ManagementAuthorization.Authorize(token, ServerRole.Admin).Allowed);
        app.MapState(StateApi(settings, instanceId, maintenance, state));
        // the outbound list on the console's page of this server: read by a viewer, changed by an administrator, kept in workspace.yaml of the server's copy and used at once
        OutboundApi.Map(app, "/api/v1", outbound, new OutboundApiOptions
        {
            Allowed = (context, role) => context.ManagementTokenOrNull() is { } caller && ManagementAuthorization.Authorize(caller, role).Allowed,
            Audit = (context, outcome, detail) =>
            {
                if (context.ManagementTokenOrNull() is not { } token) return;
                audit.Append(new AuditEntry(TimeProvider.System.GetUtcNow(), token.Client.Id, token.Client.Name, token.SubjectId, token.SubjectName, token.IsConsole, OutboundApi.SetVerb,
                    "the outbound list", outcome, token.TokenId));
            },
            Save = (context, entries) =>
            {
                var saved = groupOutbound.Save(entries, AuthorOf(context));
                outboundRefresh.Saw(groupOutbound.Text());
                return saved;
            },
        });
        // the server's copy of its part of the console's configuration: the console reads what changed and sends the part back, as itself, an administrator
        app.MapMethods(DbDataKit.Config.Git.ConfigCopyApi.Route, ["GET", "PUT"], async (HttpContext context) =>
        {
            var method = context.Request.Method;
            if (context.ManagementTokenOrNull() is not { } token) return Results.Json(DbDataKit.Config.Git.ConfigCopyApi.Error("A console's token is needed."), statusCode: 401);
            var decision = ManagementAuthorization.Authorize(token, ServerRole.Admin);
            string? body = null;
            if (decision.Allowed && method == "PUT")
                using (var reader = new StreamReader(context.Request.Body)) body = await reader.ReadToEndAsync(context.RequestAborted);
            var (status, answer) = decision.Allowed
                ? DbDataKit.Config.Git.ConfigCopyApi.Handle(configCopy, method, body, WorkspaceConfig.CheckPart, _ => outboundRefresh.RefreshOnce())
                : (403, DbDataKit.Config.Git.ConfigCopyApi.Error($"This needs the admin role on the Workspace server: {decision.Reason}."));
            if (method == "PUT")
                audit.Append(new AuditEntry(TimeProvider.System.GetUtcNow(), token.Client.Id, token.Client.Name, token.SubjectId, token.SubjectName, token.IsConsole, DbDataKit.Config.Git.ConfigCopyApi.ApplyVerb,
                    WorkspaceConfig.FileName, status == 200 ? "ok" : "refused: " + (string?)answer["error"], token.TokenId));
            return Results.Json(answer, statusCode: status);
        });
        // days left and subject for the console's Monitoring, and the calls the console renews the certificate with; each change is in the management audit
        app.MapManagementCertificate(management, new JoinedConsoles(new GroupSettings(state)), audit: (context, verb, outcome, detail) =>
        {
            if (context.ManagementTokenOrNull() is not { } token) return;
            audit.Append(new AuditEntry(TimeProvider.System.GetUtcNow(), token.Client.Id, token.Client.Name, token.SubjectId, token.SubjectName, token.IsConsole, verb, detail, outcome, token.TokenId));
        });
        // what restoring this server depends on: its folders, keys, configuration and state, for the console's restore screens
        app.MapRecoveryReport(() => RecoverySources(settings, instanceId, management, state, sandbox));
        var store = new WorkspaceStore(state);
        var workspaces = new DbDataKit.Authoring.Workspaces(settings.Volume, TimeProvider.System);
        var kinds = StandardProjectKinds.Create(settings.BuildEngine ?? new InProcessBuildEngine(), new SyncPackageSettings(settings.SyncPlatform, DbDataSync.TaskRunner.Runner.ReplicationSetPackage.RuntimeRange(Version)),
            new RunnerTool(settings.RunnerExecutable, sources: settings.IntegrationSources, cache: settings.IntegrationCache ?? Path.Combine(settings.Volume, "integration-cache")), new DotnetTool(settings.DotnetExecutable),
            settings.BuildTimeLimit ?? InProcessBuildEngine.ReadTimeLimit(settings.ServerYaml), settings.SyncKind);
        var builds = new WorkspaceBuilds(settings.Volume, store, workspaces, () => settings.Apps ?? WorkspaceAppSettings.Load(settings.Directory), log, kinds, sandbox);
        app.Lifetime.ApplicationStopping.Register(builds.Dispose);
        var projects = new WorkspaceProjects(settings.Volume, store, kinds);
        // the Workspace's own operations, which its screens' calls run and the console offers to agents on its MCP endpoint: run here as the person the console's token names, with their roles on
        // this server and in each project, and recorded in the management audit
        var http = app.Services.GetRequiredService<IHttpContextAccessor>();
        var operations = new WorkspaceOperations(store, projects, workspaces, builds, caller => http.HttpContext?.ManagementTokenOrNull()?.SubjectName ?? caller.Person, WorkspaceManagement.Recorder(store, log));
        var pipeline = new OperationPipeline(new OperationPipelineOptions { Audit = new ServerOperationAudit(audit, http) });
        WorkspaceManagement.Map(app, instanceId, WorkspaceSettings.Product, Version, store, projects, audit, log, workspaces, builds, operations, pipeline, outbound, WorkspaceStoreSamples.Runner, WorkspaceSeeds.Runner, WorkspaceSyncSamples.Runner);
        app.MapServerOperations(new OperationCatalog(operations.All), pipeline);
        return app;
    }

    /// <summary>The state endpoints (<c>GET /api/v1/state</c>, the maintenance mode) over this server's state: the settings it was started with, the audit in the state's <c>audit</c> module.</summary>
    private static StateManagement StateApi(WorkspaceSettings settings, string instanceId, IMaintenanceGate gate, StateDatabase state) => new(new StateManagementOptions(
        WorkspaceSettings.Product, WorkspaceCli.Program, "the server",
        () =>
        {
            var resolved = WorkspaceState.Resolve(settings.Directory);
            return new DbDataKit.State.Cli.StateTarget(settings.State ?? resolved.Settings, Path.Combine(settings.Volume, WorkspaceState.FileName), () => WorkspaceState.Secrets(settings.Directory),
                WorkspaceState.SettingsFile(settings.Directory), settings.StateSources ?? resolved.Sources);
        },
        WorkspaceState.Modules, WorkspaceState.Scope, gate, DbDataKit.State.Api.StateAuditLog.Maintenance(state, WorkspaceState.ServiceId), instanceId, Version, Move: true));
}

/// <summary>The gate's warnings as lines of the server's log.</summary>
internal sealed class LogLines(Action<string> write) : Microsoft.Extensions.Logging.ILogger
{
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => logLevel >= Microsoft.Extensions.Logging.LogLevel.Warning;

    public void Log<TState>(Microsoft.Extensions.Logging.LogLevel logLevel, Microsoft.Extensions.Logging.EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        if (IsEnabled(logLevel)) write($"{logLevel}: {formatter(state, exception)}");
    }
}
