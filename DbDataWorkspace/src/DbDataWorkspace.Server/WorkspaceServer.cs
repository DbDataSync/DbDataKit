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
/// The DbDataWorkspace server (Design: docs/architecture.md#the-application-services): Kestrel over HTTPS with the shared trust code of <c>DbDataKit.Web</c> (its suite certificate, the version header, the token check) and a management API a console is the client of.
/// It has no web page of its own. Until it joins a console it serves a self-signed certificate kept in its directory; after, its suite certificate, which a caller checks against the suite's root. It hosts projects and the git workspaces
/// people author them in (<see cref="WorkspaceManagement"/>), their builds and previews; the console deploys a build, and this server calls no Runner or Gateway.
/// </summary>
public static class WorkspaceServer
{
    public static string Version { get; } =
        (typeof(WorkspaceServer).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0").Split('+')[0];

    /// <summary>The server's instance id, made the first time and kept in its state database (<see cref="WorkspaceState"/>) after.</summary>
    public static string InstanceId(string directory, DbDataKit.State.StateSettings? state = null) => InstanceId(new GroupSettings(WorkspaceState.Open(directory, state)));

    private static string InstanceId(IGroupSettings settings) => GroupIdentity.InstanceId(settings, "workspace");

    /// <summary>The server's certificate, made when there is none; one that is due is renewed once the server runs (by the server itself).</summary>
    public static X509Certificate2 Certificate(string directory) => DirectoryCertificate.Load(WorkspaceSettings.VolumeOf(directory), () => WorkspaceSecrets.Open(directory), renewWhenDue: false);

    private sealed record JoinTarget(string InstanceId, string Fingerprint);

    /// <summary>The join step of the start: joins the console a <c>join-request.yaml</c> in the server's directory names, while the server listens, so it answers the console's callback.</summary>
    public static async Task JoinAsync(WebApplication app, WorkspaceSettings settings, CancellationToken ct)
    {
        var target = app.Services.GetRequiredService<JoinTarget>();
        try
        {
            await ServerJoin.RunAsync(settings.Directory,
                () => new JoiningServer("workspace", target.InstanceId, Dns.GetHostName(), ServerJoin.AddressFor(settings.Listen), target.Fingerprint, ConsoleSigningKey.Generate()),
                app.Services.GetRequiredService<PendingJoins>(), app.Services.GetRequiredService<SuiteTrustService>().Folder, ct,
                outbound: app.Services.GetRequiredService<OutboundGate>());
        }
        catch (ServerJoinException ex) { throw DbDataKit.Hosting.Startup.StartupStepException.JoinFailed(ex.Console, ex.Answer, ex.Message, ex); }
    }

    /// <summary>What this server's report of what restoring it depends on is built from (<c>GET /api/v1/recovery</c>).</summary>
    private static DbDataKit.Recovery.RecoverySources RecoverySources(WorkspaceSettings settings, string instanceId, ManagementCertificate management, StateDatabase state, DbDataKit.Sandbox.SandboxServiceSettings sandbox,
        DbDataKit.Recovery.ServerBackup backup)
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
            Backup = backup.Plan,
            RunsService = WorkspaceState.ServiceId,
            Modules = [.. WorkspaceState.Modules.Select(m => m.Name)],
            Configuration = () =>
            [
                new(DbDataKit.Recovery.RecoveryConfigKinds.Projects, "its projects and drafts", [Path.Combine(settings.Volume, DbDataKit.Recovery.RecoveryFiles.WorkspaceProjectsFolder), Path.Combine(settings.Volume, DbDataKit.Recovery.RecoveryFiles.WorkspaceWorkspacesFolder)]),
                new(DbDataKit.Recovery.RecoveryConfigKinds.StateSettings, "its settings in the state", ["its state database"], Note: "the outbound list"),
            ],
            Bootstrap = [new("sandbox", $"launcher {sandbox.Socket}, root {sandbox.Root}, when it does not answer: {sandbox.Missing.ToString().ToLowerInvariant()}", "the sandbox: section of server.yaml")],
            Environment = settings.Variables,
            HostEndpoint = (settings.Variables ?? Environment.GetEnvironmentVariable)(DbDataKit.Secrets.Store.HostApiProtocol.VariableName),
        };
    }

    // a project's folder or its drafts' folder in the volume when the project follows a git remote: the remote holds its history, so the backup set leaves it out
    private static bool FollowsRemote(WorkspaceStore store, string path)
    {
        var parts = path.Split('/');
        if (parts.Length != 3 || parts[2].Length != 0 || parts[0] is not (DbDataKit.Recovery.RecoveryFiles.WorkspaceProjectsFolder or DbDataKit.Recovery.RecoveryFiles.WorkspaceWorkspacesFolder)) return false;
        return store.FindProject(parts[1]) is { Remote: not null };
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
        // the loggers of the parts made before the host, which write through the host's logger factory once it is made: to the log, the error stream, at the Workspace's levels
        var loggers = new EarlyLoggers();
        var secretsLog = loggers.CreateLogger("DbDataWorkspace.Secrets");
        // the publisher keys of an earlier version, which nothing reads now: a key left in the store is a secret this server has no use for
        try { WorkspaceSecrets.ForgetPublisherKeysAsync(settings.Directory, loggers.Lines("DbDataWorkspace.Secrets")).GetAwaiter().GetResult(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Security.Cryptography.CryptographicException)
        {
            secretsLog.LogWarning(ex, "The publisher keys of an earlier version could not be deleted from the secret store ({Message}); delete them with `dbdatakit-workspace secret delete <name>`.", ex.Message);
        }
        var instanceId = InstanceId(new GroupSettings(state));
        // its suite certificate and the policy, in trust/ of its volume; the console's tokens are checked by the key the policy carries
        var trust = SuiteTrustServices.Folder(settings.Volume, () => WorkspaceSecrets.Open(settings.Directory));
        var clients = new PolicyConsoles(trust);
        // the certificate served until the server holds its suite certificate, renewed in place by the server itself
        var management = DirectoryCertificate.Manage(settings.Volume, () => WorkspaceSecrets.Open(settings.Directory), certificate, loggers.Lines("DbDataWorkspace.Certificate"));

        // the outbound list: the destinations the server's own code may connect to (package sources, the projects' git remotes); a refusal is written to the management audit.
        // The console it joins and its telemetry endpoint are added by the host code.
        var auditLog = loggers.CreateLogger("DbDataWorkspace.Audit");
        var audit = DbDataKit.State.Api.StateAuditLog.Management(state, WorkspaceState.ServiceId, (message, ex) => auditLog.LogWarning(ex, "{Line}", message));
        OutboundSettings.RefuseInFile(settings.ServerYaml, WorkspaceOutbound.WhereEdited);
        // the server's settings are workspace.yaml of its copy of the console's configuration
        var configCopy = WorkspaceConfig.Copy(settings.Volume);
        var config = WorkspaceConfig.Open(configCopy);
        // the logs: section is workspace.yaml's, read again each time a new copy arrives; a section left in server.yaml stops the start
        DbDataKit.Logs.LogSettings.RefuseIn(settings.ServerYaml, WorkspaceConfig.LogsKept);
        var logSettings = LogsSection.Source(config);
        var groupOutbound = new GroupOutboundList(config);
        var outboundText = groupOutbound.Text();
        var outbound = new OutboundGate(GroupOutboundList.Read(outboundText), WorkspaceOutbound.Service, new DbDataKit.State.Api.ManagementOutboundAudit(audit, "the Workspace server", WorkspaceSettings.Product), loggers.CreateLogger("DbDataWorkspace.Outbound"));
        var outboundRefresh = new GroupOutboundRefresh(groupOutbound, outbound, settings.OutboundRefresh ?? OutboundSettings.ReadRefresh(settings.ServerYaml));
        outboundRefresh.Saw(outboundText);

        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.Logging.AddProvider(new LineLoggerProvider(log));
        // service and systemd modes, draining on stop, /health and /version, request limits: the host every DbData server shares
        builder.UseDbDataHost(host =>
        {
            host.Outbound = outbound;
            host.Product = WorkspaceSettings.Product;
            if (settings.SkipFolderPermissionsCheck) host.Loosened.Add(DbDataKit.Hosting.Startup.FolderPermissions.Setting);
            host.Telemetry = DbDataKit.Telemetry.TelemetrySettings.Load(settings.ServerYaml);   // the telemetry: section; off unless it says enabled (plan 22a GP28)
            host.Version = Version;
            // the Workspace's log in its volume, beside its state file; it keeps the detail of each failure by its id
            host.LogFolder = settings.Volume;
            host.Logs = logSettings;
            host.EarlyLoggers = loggers;
        });
        builder.WebHost.ConfigureKestrel(o =>
        {
            foreach (var each in settings.ListenAll.Count > 0 ? settings.ListenAll : [settings.Listen])
                o.Listen(DbDataKit.Hosting.Startup.ListenPorts.AddressOf(each), each.Port, listen => listen.UseSuiteHttps(trust, management.Served));
        });
        builder.Services.AddSingleton<Microsoft.Extensions.Hosting.IHostedService>(new ManagementCertificateUpkeep(management, () => true, loggers.CreateLogger("DbDataWorkspace.Certificate")));
        // a change of the outbound list made with `outbound set` is applied within the interval
        builder.Services.AddSingleton<Microsoft.Extensions.Hosting.IHostedService>(outboundRefresh);
        // its own state's retention and snapshot, in this process (plan 35 I1): the housekeeping: part of the state section
        // and its part of the suite's backup set: the console's backup.yml in its copy, the state with its projects that follow no git remote (a remote holds the others)
        var ownState = settings.State ?? WorkspaceState.Resolve(settings.Directory).Settings;
        var projectRows = new WorkspaceStore(state);
        var backup = new DbDataKit.Recovery.ServerBackup(WorkspaceSettings.ServiceName, settings.Directory, settings.Volume, ownState.Housekeeping, settings.Volume,
            path => FollowsRemote(projectRows, path), loggers.CreateLogger("DbDataWorkspace.Housekeeping"), settings.Variables);
        builder.Services.AddSingleton<Microsoft.Extensions.Hosting.IHostedService>(new DbDataKit.State.Engines.Housekeeping.StateHousekeeping(state, WorkspaceState.Modules, WorkspaceState.Scope, WorkspaceState.ServiceId,
            ownState, settings.Directory, loggers.CreateLogger("DbDataWorkspace.Housekeeping"), backup.Plan, backup.CopyVolumeAsync));

        // the sandbox: section: where the sandbox launcher is and what author code does when it does not answer; a value it does not take stops the start
        var sandbox = settings.Sandbox ?? DbDataKit.Sandbox.SandboxServiceSettings.Load(settings.ServerYaml);
        builder.Services.AddSingleton(sandbox);
        builder.Services.AddSingleton(audit);   // the management audit, for a reader in the same process

        // what the join step of the start needs: the joins this server waits on (the console's callback confirms them) and where the joined console is kept
        builder.Services.AddSingleton<PendingJoins>();
        // its suite certificate, renewed from the console it joined, and the policy the console publishes; its links' health for Monitoring
        builder.Services.AddSuiteTrust(trust);
        // the operations read who the current call's token names (the person's name for a commit, and the audit's console and token)
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddSingleton(new JoinTarget(instanceId, DbDataKit.Hosting.Certificates.CertificateFingerprint.Of(certificate)));

        var app = builder.Build();
        app.UseManagementApiVersion();
        app.UseDbDataPipeline();
        app.MapDbDataEndpoints();
        app.MapJoinCallback(app.Services.GetRequiredService<PendingJoins>());
        app.MapSuiteTrust(app.Services.GetRequiredService<SuiteTrustService>(), before: () => management.Current);
        var access = loggers.CreateLogger("DbDataWorkspace.Access");
        if (settings.Development) access.LogWarning("{Line}", $"Development mode: every management call without a token is the user '{DevelopmentAdministrator.Name}', with every server role.");
        app.UseManagementAuthentication(new ConsoleTokenValidator(instanceId, clients, new MemoryReplayCache()), refused => access.LogWarning("A call was refused ({Failure}): {Detail}", refused.Failure, refused.Detail),
            development: settings.Development, suite: new SuiteAccess(trust));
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
        // the server's copy of its configuration folder in the console's configuration repository: the console reads what changed and sends the folder back, as itself, an administrator
        app.MapMethods(DbDataKit.Config.Git.ConfigCopyApi.Route, ["GET", "PUT"], async (HttpContext context) =>
        {
            var method = context.Request.Method;
            if (context.ManagementTokenOrNull() is not { } token) return Results.Json(DbDataKit.Config.Git.ConfigCopyApi.Error("A console's token is needed."), statusCode: 401);
            var decision = ManagementAuthorization.Authorize(token, ServerRole.Admin);
            string? body = null;
            if (decision.Allowed && method == "PUT")
                using (var reader = new StreamReader(context.Request.Body)) body = await reader.ReadToEndAsync(context.RequestAborted);
            var (status, answer) = decision.Allowed
                ? DbDataKit.Config.Git.ConfigCopyApi.Handle(configCopy, method, body, WorkspaceConfig.CheckPart, _ =>
                {
                    outboundRefresh.RefreshOnce();
                    logSettings.Reload();
                })
                : (403, DbDataKit.Config.Git.ConfigCopyApi.Error($"This needs the admin role on the Workspace server: {decision.Reason}."));
            if (method == "PUT")
                audit.Append(new AuditEntry(TimeProvider.System.GetUtcNow(), token.Client.Id, token.Client.Name, token.SubjectId, token.SubjectName, token.IsConsole, DbDataKit.Config.Git.ConfigCopyApi.ApplyVerb,
                    WorkspaceConfig.FileName, status == 200 ? "ok" : "refused: " + (string?)answer["error"], token.TokenId));
            return Results.Json(answer, statusCode: status);
        });
        // what restoring this server depends on: its folders, keys, configuration and state, for the console's restore screens
        app.MapRecoveryReport(() => RecoverySources(settings, instanceId, management, state, sandbox, backup));
        var store = new WorkspaceStore(state);
        var workspaces = new DbDataKit.Authoring.Workspaces(settings.Volume, TimeProvider.System);
        // every NuGet restore of this process goes through the outbound gate: a source that is not on the server's outbound list is refused and recorded
        HttpMessageHandler NuGetHandler() => outbound.CreateHttpHandler(OutboundReasons.NuGetRestoreOperation);
        var runnerPlatform = settings.RunnerPlatform ?? WorkspaceSettings.ReadRunnerPlatform(settings.ServerYaml);
        // an integration's downloaded dependencies (downloaded-dependencies.yaml) go through the gate too, as their own operation
        var integration = new IntegrationBuildSettings(settings.IntegrationSources ?? [], settings.IntegrationCache ?? Path.Combine(settings.Volume, DbDataKit.Recovery.RecoveryFiles.WorkspaceIntegrationCacheFolder), NuGetHandler, runnerPlatform,
            () => outbound.CreateHttpHandler(OutboundReasons.DependencyDownloadOperation));
        var kinds = StandardProjectKinds.Create(settings.BuildEngine ?? new InProcessBuildEngine(), new SyncPackageSettings(runnerPlatform, DbDataKit.Sync.Packaging.ReplicationSetPackage.RuntimeRange(Version), NuGetHandler: NuGetHandler),
            integration,
            settings.BuildTimeLimit ?? InProcessBuildEngine.ReadTimeLimit(settings.ServerYaml), settings.SyncKind, settings.MoreKinds, loggers.CreateLogger("DbDataWorkspace.Actions"));
        var builds = new WorkspaceBuilds(settings.Volume, store, workspaces, () => settings.Apps ?? WorkspaceAppSettings.Load(settings.Directory), loggers.Lines("DbDataWorkspace.Builds"), kinds, sandbox)
        {
            Failures = app.Services.GetRequiredService<DbDataKit.Failures.IFailureDetails>(),
            FailureLog = app.Services.GetRequiredService<Microsoft.Extensions.Logging.ILoggerFactory>().CreateLogger("DbDataWorkspace.Builds"),
        };
        app.Lifetime.ApplicationStopping.Register(builds.Dispose);
        // a project's git remote: its login is a vault: reference, read from the vault connections in vaults/ of the volume when the server connects, signed in to with the server's suite
        // certificate, with the last value read kept in its own store through an outage of the vault, as the Runner and the Gateway read theirs; every clone, fetch and push goes through the outbound list
        var trustService = app.Services.GetRequiredService<SuiteTrustService>();
        var gitSecrets = settings.GitSecrets ?? new DbDataKit.Secrets.SecretResolverChain(DbDataKit.Secrets.Vault.VaultChains.With([], settings.Volume,
            DbDataKit.Secrets.Vault.VaultChains.LastReadIn(WorkspaceSecrets.Open(settings.Directory),
                DbDataKit.Secrets.Vault.VaultChains.Of(trustService.Folder, trustService.Links, loggers.CreateLogger("DbDataWorkspace.Vaults")))));
        var projects = new WorkspaceProjects(settings.Volume, store, kinds, gitSecrets, outbound);
        // the Workspace's own operations, which its screens' calls run and the console offers to agents on its MCP endpoint: run here as the person the console's token names, with their roles on
        // this server and in each project, and recorded in the management audit
        var http = app.Services.GetRequiredService<IHttpContextAccessor>();
        // an integration's tests and a Sync script's test run in the server's sandbox; a run without it (sandbox.missing: allow) is written to the management audit
        var testHost = new TestHostSettings(sandbox.Client(), sandbox.Missing, WorkspaceBuilds.WorkspaceService)
        {
            TestHost = settings.TestHost,
            Unsandboxed = run => audit.Append(new AuditEntry(TimeProvider.System.GetUtcNow(), DbDataKit.State.Api.StateAuditLog.ServerItself, "the Workspace server", run.Person, null, false,
                run.Command, run.Target, "ran without the sandbox (sandbox.missing: allow)", "", run.Why)),
        };
        var operations = new WorkspaceOperations(store, projects, workspaces, builds, caller => http.HttpContext?.ManagementTokenOrNull()?.SubjectName ?? caller.Person, WorkspaceManagement.Recorder(store, loggers.Lines("DbDataWorkspace.Management", LogLevel.Warning)),
            tests: new IntegrationTests(integration, testHost), scriptTests: new SyncScriptTests(testHost, nuGetHandler: NuGetHandler), outbound: outbound);
        var pipeline = new OperationPipeline(new OperationPipelineOptions { Audit = new ServerOperationAudit(audit, http) });
        WorkspaceManagement.Map(app, instanceId, WorkspaceSettings.Product, Version, store, projects, audit, loggers.Lines("DbDataWorkspace.Management", LogLevel.Warning), workspaces, builds, operations, pipeline, outbound, WorkspaceStoreSamples.Runner, WorkspaceSeeds.Runner, WorkspaceSyncSamples.Runner);
        // the detail of one of the server's failures by its id (its requests', its builds'), for an administrator: an operation, and the route the console's screens read
        var failureOperations = new DbDataKit.Web.FailureOperations(app.Services.GetRequiredService<DbDataKit.Failures.IFailureDetails>());
        app.MapServerOperations(new OperationCatalog([.. operations.All, .. failureOperations.All]), pipeline);
        failureOperations.MapFailureRoute(app, pipeline, ServerOperations.CallerOf);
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
