using DbDataKit.Runner;
using System.Net;
using System.Reflection;
using System.Security.Cryptography.X509Certificates;
using DbDataKit.Hosting;
using DbDataKit.Runner.Api;
using DbDataKit.Hosting.Certificates;
using DbDataKit.State;
using DbDataKit.State.Api;
using DbDataKit.Serving.Notify;
using DbDataKit.Web.Trust;
using DbDataKit.Trust;
using DbDataKit.Recovery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace DbDataRunner.Server;

/// <summary>
/// The DbDataRunner server (plan 28a R10): Kestrel over HTTPS with the shared trust code of <c>DbDataKit.Web</c> (its suite certificate, the version header, the token check), the management API of <see cref="RunnerApi"/>
/// a console is the client of, and the runner itself (<see cref="RunnerEngine"/>) as a hosted service. It has no web page of its own. Until it joins a console it serves a self-signed certificate kept in its directory; after, its suite
/// certificate, which a caller checks against the suite's root.
/// </summary>
public static class RunnerServer
{
    public static string Version { get; } =
        (typeof(RunnerServer).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0").Split('+')[0];

    /// <summary>The server's certificate, made when there is none; one that is due is renewed once the server runs (by the server itself).</summary>
    public static X509Certificate2 Certificate(string directory) => DirectoryCertificate.Load(RunnerSettings.VolumeOf(directory), new RunnerSecretStore(directory).Open, renewWhenDue: false);

    /// <summary>The server's instance id, made the first time and kept in its state database.</summary>
    /// <summary>
    /// The join step of the start: joins the console a <c>join-request.yaml</c> in the server's directory names, while the server listens, so it answers
    /// the console's callback. The Runner's own group is sent when it is not the default one, and the group's key when the instance holds it, so a
    /// console without the key takes the group's own, with the group's check value, so the console refuses the join when its copy of the key does not open
    /// the group's state. The group's key the console hands over is checked against that value before it is kept in the instance's own store.
    /// </summary>
    public static async Task JoinAsync(WebApplication app, RunnerSettings settings, X509Certificate2 certificate, StateDatabase state, CancellationToken ct)
    {
        try
        {
            await ServerJoin.RunAsync(settings.Directory,
                () => new JoiningServer("runner", InstanceId(state), System.Net.Dns.GetHostName(), ServerJoin.AddressFor(settings.Listen),
                    DbDataKit.Hosting.Certificates.CertificateFingerprint.Of(certificate), ConsoleSigningKey.Generate(), settings.Group == RunnerState.DefaultGroup ? null : settings.Group,
                    GroupKey: app.Services.GetRequiredService<RunnerGroupSecrets>().HeldKey, GroupCheck: app.Services.GetRequiredService<RunnerGroupSecrets>().Key.CheckValue),
                app.Services.GetRequiredService<PendingJoins>(), app.Services.GetRequiredService<SuiteTrustService>().Folder, ct,
                // the group's key, made by the console and handed over in the join's answer: every instance of the group resolves the logins sent to any of them
                keep: joined => { if (joined.GroupKey is { } key) app.Services.GetRequiredService<RunnerGroupSecrets>().Key.Join(key); },
                outbound: app.Services.GetRequiredService<DbDataKit.Outbound.OutboundGate>());
        }
        catch (ServerJoinException ex) { throw DbDataKit.Hosting.Startup.StartupStepException.JoinFailed(ex.Console, ex.Answer, ex.Message, ex); }
    }

    public static string InstanceId(StateDatabase state) => RunnerIdentity.InstanceId(state);

    /// <summary>The server's instance id as the directory's state holds it (opens the state the settings name).</summary>
    public static string InstanceId(string directory, StateSettings? settings = null, Func<string, string?>? environment = null)
    {
        return InstanceId(RunnerState.Open(directory, settings, environment));
    }

    /// <summary><c>GET /api/v1/state</c> and the maintenance and move calls over this runner's state (plan 29b C05, C06): the audit is the runner's own (<c>audit</c> module), the instances are the group's live runners.</summary>
    private static DbDataKit.State.Api.StateManagement StateApi(RunnerSettings settings, string instanceId, DbDataKit.State.Api.IMaintenanceGate gate, StateDatabase state) => new(new DbDataKit.State.Api.StateManagementOptions(
        RunnerSettings.Product, RunnerCli.Program, "the runner",
        () =>
        {
            var resolved = RunnerState.Resolve(settings.Directory);
            return new DbDataKit.State.Cli.StateTarget(settings.State, RunnerState.PathIn(settings.Directory), () => RunnerState.StateSecrets(settings.Directory, null), RunnerState.SettingsFile(settings.Directory), settings.StateSources ?? resolved.Sources);
        },
        RunnerState.Modules, RunnerState.ScopeOf(settings.Group), gate, DbDataKit.State.Api.StateAuditLog.Maintenance(state, RunnerState.ServiceId), instanceId, Version, Move: true));

    /// <summary>The connections the binding test and the slots both see: the runner's own folder, then the copies the console handed over (plan 27a IX23).</summary>
    private static DbDataKit.Runner.Connections.IConnectionCatalog CatalogOf(RunnerSettings settings, StateDatabase state)
    {
        var host = settings.ToHostSettings();
        return host.Connections ?? new DbDataKit.Runner.Connections.LayeredConnectionCatalog(new DbDataKit.Runner.Connections.DirectoryConnectionCatalog(host.ConnectionsDirectory), new DbDataKit.Runner.Connections.StoredConnectionCatalog(new ConnectionCopies(state)));
    }

    /// <summary>What this runner's report of what restoring it depends on is built from (<c>GET /api/v1/recovery</c>).</summary>
    private static DbDataKit.Recovery.RecoverySources RecoverySources(RunnerSettings settings, string instanceId, ManagementCertificate management, StateDatabase state, RunnerGroupSecrets groupSecrets,
        DbDataKit.Recovery.ServerBackup backup)
    {
        var resolved = settings.State is null ? RunnerState.Resolve(settings.Directory) : null;
        return new DbDataKit.Recovery.RecoverySources
        {
            Service = RunnerSettings.ServiceName,
            Product = RunnerSettings.Product,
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
            RunsService = RunnerState.ServiceId,
            Modules = [.. RunnerState.Modules.Select(m => m.Name)],
            Store = _ => Task.FromResult<DbDataKit.Secrets.Store.ISecretAdmin?>(new RunnerSecretStore(settings.Directory).Open()),
            SecretKeys =
            [
                (DbDataKit.Recovery.RecoveryKeys.GroupKey, $"the key of the group {settings.Group}", RunnerGroupSecrets.KeySecret),
                (DbDataKit.Recovery.RecoveryKeys.SuiteAuthority, "the key of its suite certificate", DbDataKit.Trust.SecretStoreSuiteKeys.Name.ToString()),
            ],
            MoreKeys = _ => Task.FromResult<IReadOnlyList<DbDataKit.Recovery.RecoveryKey>>(groupSecrets.Held ? [] :
                [new(DbDataKit.Recovery.RecoveryKeys.GroupKey, "the group's key in the state", null, Note: "This instance does not hold the group's key: join it again from the console.")]),
            Configuration = () =>
            [
                DbDataKit.Recovery.RecoveryConfigCopy.Of(RunnerConfigCopyApi.Open(settings.Volume), "its copy of its configuration folder in the central repository: its connections, its group's settings and its bindings", [settings.ToHostSettings().ConnectionsDirectory, Path.Combine(settings.Volume, RunnerGroupConfig.FileName), Path.Combine(settings.Volume, DbDataKit.Web.Trust.DefinitionBindingsFile.DefaultFileName)]),
                new(DbDataKit.Recovery.RecoveryConfigKinds.StateSettings, "its group's settings", [$"the state of the group {settings.Group}"], Note: "the bindings and their confirmations"),
            ],
            Bootstrap =
            [
                new("group", settings.Group, $"the {DbDataKit.Hosting.Startup.ServerGroup.SettingsKey}: line of server.yaml"),
                new("sandbox", settings.Sandbox is { } sandbox ? $"launcher {sandbox.Socket}, root {sandbox.Root}, when it does not answer: {sandbox.Missing.ToString().ToLowerInvariant()}" : null, "the sandbox: section of server.yaml"),
            ],
            HostEndpoint = Environment.GetEnvironmentVariable(DbDataKit.Secrets.Store.HostApiProtocol.VariableName),
        };
    }

    public static WebApplication Build(RunnerSettings settings, X509Certificate2 certificate, Action<string> log, Func<string, string?>? environment = null) =>
        Build(settings, certificate, log, RunnerState.Open(settings.Directory, settings.State, environment, settings.Group));

    /// <summary>Builds the server over a state database it owns from now on (closed with the host).</summary>
    public static WebApplication Build(RunnerSettings settings, X509Certificate2 certificate, Action<string> log, StateDatabase state)
    {
        if (settings.Listen.Scheme != Uri.UriSchemeHttps) throw new ArgumentException("A DbDataRunner server listens on HTTPS only.", nameof(settings));
        // what opening the state did that the administrator must know: a module at an earlier release's layout, not carried over
        foreach (var notice in state.Notices) log(notice);
        var instanceId = InstanceId(state);
        // the loggers of the parts made before the host, which write through the host's logger factory once it is made: to the log, the error stream, at the Runner's levels
        var loggers = new EarlyLoggers();
        // the connections/ folder and runner.yaml of the volume are the runner's local copy of its configuration folder in the console's configuration repository: runner.yaml holds the
        // group's settings a person chooses (its channels, outbound list, publishing requirements, the tasks' limits and the labels of its machines)
        var configCopy = RunnerConfigCopyApi.Open(settings.Volume);
        // the slots' bindings are bindings.yaml of the same copy, which every part of this server reads
        RunnerConfigCopyApi.UseBindings(state, configCopy);
        var groupConfig = RunnerGroupConfig.Open(configCopy);
        // the outbound list: the group's, in runner.yaml, so every instance checks the same list; a line left in server.yaml stops the start. A refusal is written to the runner's audit.
        // The console it joins and its telemetry endpoint are added to this instance's gate by the host code, never stored in the list.
        DbDataKit.Outbound.OutboundSettings.RefuseInFile(settings.ServerYaml, RunnerOutbound.WhereEdited);
        // the logs: section is the group's, in runner.yaml, read again each time a new copy arrives; a section left in server.yaml stops the start
        DbDataKit.Logs.LogSettings.RefuseIn(settings.ServerYaml, RunnerGroupConfig.LogsKept);
        var logSettings = LogsSection.Source(groupConfig);
        var groupOutbound = new GroupOutboundList(groupConfig);
        var outboundText = groupOutbound.Text();
        var outbound = new DbDataKit.Outbound.OutboundGate(GroupOutboundList.Read(outboundText), RunnerOutbound.Service,
            new StateOutboundAudit(new AuditLog(state, RunnerState.ServiceId), RunnerSettings.Product), loggers.CreateLogger("DbDataRunner.Outbound"));
        // the runner's connections against the list: at the start, after each change; the ones it leaves out are on the settings card, in the status's problems and in the audit
        var outboundCatalog = CatalogOf(settings, state);
        // once the engine has started, each connection's secret connection string is compared with the address it stores too
        RunnerEngine? startedEngine = null;
        var secretStrings = RunnerOutbound.SecretStrings(() => startedEngine?.Resolver, loggers.CreateLogger("DbDataRunner.Outbound"));
        var connectionChecks = RunnerConnectionChecks.Create(() => RunnerOutbound.Problems(outboundCatalog, RunnerOutbound.Names(state, settings.ToHostSettings().ConnectionsDirectory), outbound.List, secretStrings),
            new AuditLog(state, RunnerState.ServiceId), loggers.CreateLogger("DbDataRunner.Outbound"));
        connectionChecks.Run();
        var outboundRefresh = new GroupOutboundRefresh(groupOutbound, outbound, settings.OutboundRefresh ?? DbDataKit.Outbound.OutboundSettings.ReadRefresh(settings.ServerYaml), connectionChecks.Run, loggers.CreateLogger("DbDataRunner.Outbound"));
        outboundRefresh.Saw(outboundText);
        // the runner's own encrypted store (plan 28c E20d): what a product sends with PUT /api/v1/secrets, the last provider of the chain connection slots resolve against
        var secretStore = new RunnerSecretStore(settings.Directory);
        // its suite certificate and the policy, in trust/ of its volume: what it serves, what it calls other peers with, and what it decides calls by
        var trust = SuiteTrustServices.Folder(settings.Volume, secretStore.Open);
        var suiteClient = new SuiteClient(trust);
        // what a task's run reported writing is told to the Gateways the group is linked with (gateways in runner.yaml), as the server itself; no link, nothing sent
        var dataChanges = settings.DataChanges ?? RunnerDataChanges.Create(new GatewayLinkList(() => RunnerGroupConfig.Gateways(groupConfig)), suiteClient,
            loggers.CreateLogger("DbDataRunner.DataChanged"), outbound: outbound);
        // plan 28c E20d (group-wide): what is sent to any instance is kept in the group's state under the group's key, which the console hands each instance it joins; the instance's own store keeps the key and what it held before
        var groupSecrets = new RunnerGroupSecrets(state, () => secretStore.Open(), secretStore.Provider, () => secretStore.Exists);
        // the connections: section of server.yaml says which hosted calls the audit keeps and how many handles a run may hold; a value it does not take stops the start
        var hostedConnections = DbDataKit.Runner.Connectors.HostedConnectionSettings.Load(settings.ServerYaml);
        // the sandbox: section: where the sandbox launcher is and what author code does when it does not answer; a value it does not take stops the start
        var sandbox = settings.Sandbox ?? DbDataKit.Sandbox.SandboxServiceSettings.Load(settings.ServerYaml);
        // the Kerberos accounts in the group's store: a task's connections sign in with one through its ticket cache, the runner's own (hosted connections, the binding test) as this process's one account
        var kerberos = new DbDataKit.Kerberos.KerberosProcessAccount.Source(RunnerKerberosApi.Accounts(() => groupSecrets.Store, () => groupSecrets.Provider),
            DbDataKit.Kerberos.KerberosActor.System(RunnerKerberosApi.Service), entry => new AuditLog(state, RunnerState.ServiceId).Record(RunnerKerberosApi.Entry(entry, null)));
        DbDataKit.Kerberos.KerberosProcessAccount.Current.Configure(kerberos);
        settings = settings with
        {
            Sandbox = sandbox,
            AllowAnyHost = hostedConnections.AllowAnyHost,
            Kerberos = settings.Kerberos ?? kerberos,
            SecretStore = settings.SecretStore ?? groupSecrets.Provider,
            DataChanges = dataChanges,
            // a slot a task opens as a hosted connection: checked against its binding and this outbound list, traced, and written to the runner's audit
            Connectors = settings.Connectors ?? RunnerHostedConnections.Create(outbound, new AuditLog(state, RunnerState.ServiceId), loggers.CreateLogger("DbDataRunner.Connectors"), hostedConnections, suiteClient,
                () => { try { return trust.Policy()?.Proxies; } catch (PublishedPolicyException) { return null; } }, new DbDataKit.Runner.Connectors.StateHttpRecordings(state)),
        };
        // the console's tokens, checked by the key the policy carries
        var clients = new PolicyConsoles(trust);
        // the certificate the server presents until it holds its suite certificate (before its join), renewed in place by the server itself
        var management = DirectoryCertificate.Manage(settings.Volume, secretStore.Open, certificate, loggers.Lines("DbDataRunner.Certificate"));

        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.Logging.AddProvider(new LineLoggerProvider(log));
        // service and systemd modes, draining on stop, /health and /version, request limits: the host every DbData server shares
        builder.UseDbDataHost(host =>
        {
            host.Product = RunnerSettings.Product;
            if (settings.SkipFolderPermissionsCheck) host.Loosened.Add(DbDataKit.Hosting.Startup.FolderPermissions.Setting);
            host.Telemetry = DbDataKit.Telemetry.TelemetrySettings.Load(settings.ServerYaml);   // the telemetry: section; off unless it says enabled (plan 22a GP28)
            host.Version = Version;
            host.Outbound = outbound;
            // the Runner's log in its volume, beside its state file; it keeps the detail of each failure of its requests; a run's failures stay with the run
            host.LogFolder = settings.Volume;
            host.Logs = logSettings;
            host.EarlyLoggers = loggers;
        });
        builder.Services.AddSingleton(sandbox);
        builder.Services.AddSingleton(hostedConnections);
        // stopping waits for the running tasks to take their cancellation, and then for the processes to go
        builder.Services.Configure<HostOptions>(h => h.ShutdownTimeout = TimeSpan.FromTicks(Math.Max(h.ShutdownTimeout.Ticks, (settings.CancellationGrace + TimeSpan.FromSeconds(30)).Ticks)));
        builder.WebHost.ConfigureKestrel(o =>
        {
            foreach (var each in settings.ListenAll.Count > 0 ? settings.ListenAll : [settings.Listen])
                o.Listen(DbDataKit.Hosting.Startup.ListenPorts.AddressOf(each), each.Port, listen => listen.UseSuiteHttps(trust, management.Served));
        });
        builder.Services.AddSingleton<IHostedService>(sp => new ManagementCertificateUpkeep(management, () => true,
            sp.GetRequiredService<ILoggerFactory>().CreateLogger("DbDataRunner.Certificate")));

        // the joins this server is waiting on, which the console's callback confirms during the join step of its start
        builder.Services.AddSingleton<PendingJoins>();
        // its suite certificate, renewed from the console it joined, and the policy the console publishes; its links' health for Monitoring
        builder.Services.AddSuiteTrust(trust);
        builder.Services.AddSingleton(groupSecrets);
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddSingleton(state);
        // the runner signs in to its vaults with its suite certificate and reports each vault link with its other links
        builder.Services.AddSingleton(sp => new RunnerEngine(settings, state, new DbDataKit.State.Api.PolicyPublisherKeys(sp.GetRequiredService<SuiteTrustService>().Folder), sp.GetRequiredService<ILoggerFactory>().CreateLogger("DbDataRunner.Engine"),
            DbDataKit.Secrets.Vault.VaultChains.Of(sp.GetRequiredService<SuiteTrustService>().Folder, sp.GetRequiredService<SuiteTrustService>().Links,
                sp.GetRequiredService<ILoggerFactory>().CreateLogger("DbDataRunner.Vaults")), sp.GetRequiredService<ILoggerFactory>()));
        builder.Services.AddSingleton<IHostedService>(sp => sp.GetRequiredService<RunnerEngine>());
        // failed runs and a stale link to the console are told from here, through the runner's own outbox, so they reach a person while the console is down
        builder.Services.AddSingleton<IHostedService>(sp => RunnerAlerts.Create(settings, state, sp.GetRequiredService<SuiteTrustService>().Links, sp.GetRequiredService<RunnerEngine>(), outbound,
            sp.GetRequiredService<ILoggerFactory>().CreateLogger("DbDataRunner.Alerts")));
        // a change of the group's outbound list made on another instance or with `outbound set` is applied here within the interval
        builder.Services.AddSingleton<IHostedService>(outboundRefresh);
        // its own state's retention and snapshot, in this process (plan 35 I1): state.housekeeping; the tasks' work on customer data is the engine's
        // and its part of the suite's backup set: the console's backup.yml in its copy, the state with the part of its volume a restore needs (its packages are in the state)
        var backup = new DbDataKit.Recovery.ServerBackup(RunnerSettings.ServiceName, settings.Directory, settings.Volume, settings.State?.Housekeeping, settings.Volume,
            log: loggers.CreateLogger("DbDataRunner.Housekeeping"));
        builder.Services.AddSingleton<IHostedService>(sp => new DbDataKit.State.Engines.Housekeeping.StateHousekeeping(state, RunnerState.Modules, RunnerState.ScopeOf(settings.Group), RunnerState.ServiceId,
            settings.State, settings.Directory, sp.GetRequiredService<ILoggerFactory>().CreateLogger("DbDataRunner.Housekeeping"), backup.Plan, backup.CopyVolumeAsync));

        var app = builder.Build();
        app.UseManagementApiVersion();
        app.UseDbDataPipeline();
        app.MapDbDataEndpoints();
        app.MapJoinCallback(app.Services.GetRequiredService<PendingJoins>());
        app.MapSuiteTrust(app.Services.GetRequiredService<SuiteTrustService>(), before: () => management.Current);
        var tokens = new ConsoleTokenValidator(instanceId, clients, new MemoryReplayCache());
        RunnerWebhooks.Map(app, state, () => app.Services.GetRequiredService<RunnerEngine>(), tokens, settings.Secrets ?? RunnerState.Secrets(null));   // before the token check: a signed webhook has no token
        var access = loggers.CreateLogger("DbDataRunner.Access");
        if (settings.Development) access.LogWarning("{Line}", $"Development mode: every management call without a token is the user '{DevelopmentAdministrator.Name}', with every server role.");
        app.UseManagementAuthentication(tokens, refused => access.LogWarning("A call was refused ({Failure}): {Detail}", refused.Failure, refused.Detail), development: settings.Development, suite: new SuiteAccess(trust, RunnerPeerAreas.Of("/api/v1")));
        // maintenance mode and the state endpoints (plan 29b C05): while on, the runner claims and schedules nothing new, finishes what runs, and reports idle when the last run is over
        var maintenance = new DbDataKit.State.Api.MaintenanceGate(
            onEnter: _ => app.Services.GetRequiredService<RunnerEngine>().Draining = true,
            onLeave: () => app.Services.GetRequiredService<RunnerEngine>().Draining = false,
            work: () => app.Services.GetRequiredService<RunnerEngine>().RunningCount);
        app.UseMaintenance(maintenance, context => context.ManagementTokenOrNull() is { } token && ManagementAuthorization.Authorize(token, ServerRole.Admin).Allowed);
        app.MapState(StateApi(settings, instanceId, maintenance, state));
        // what restoring this runner depends on: its folders, keys, configuration and state, for the console's restore screens
        app.MapRecoveryReport(() => RecoverySources(settings, instanceId, management, state, groupSecrets, backup));
        // the management audit: the upgrade calls and the operations below, in the state
        var auditLog = loggers.CreateLogger("DbDataRunner.Audit");
        var audit = DbDataKit.State.Api.StateAuditLog.Management(state, RunnerState.ServiceId, (message, ex) => auditLog.LogWarning(ex, "{Line}", message));
        // the server upgrades itself when the console says so (plan 24a UC09)
        DbDataKit.Upgrade.UpgradeSetup.MapUpgrade(app, DbDataKit.Hosting.Startup.SuiteServices.Runner.Program, Version, DbDataKit.Hosting.Startup.SuiteServices.Runner.WindowsName, settings.Listen.Port, audit, () => []);
        RunnerApi.Map(app, state, () => app.Services.GetRequiredService<RunnerEngine>(), instanceId, new RunnerApiOptions("/api/v1", RunnerCallers.TokenResolver, RunnerSettings.Product, Version)
        {
            // a connection the outbound list leaves out is a problem of the runner, as the settings card shows it
            DecorateStatus = status =>
            {
                if (status["problems"] is not System.Text.Json.Nodes.JsonArray problems) return;
                foreach (var p in connectionChecks.Current)
                    problems.Add(new System.Text.Json.Nodes.JsonObject { ["subject"] = $"connection {p.Connection}", ["message"] = p.Problem, ["at"] = DateTimeOffset.UtcNow.UtcDateTime.ToString("O") });
            },
        });
        // the runs a linked Gateway group asks for, in the area the policy's rule for the pair of groups names
        RunnerRunRequestApi.Map(app, state, () => app.Services.GetRequiredService<RunnerEngine>(), "/api/v1", RunnerCallers.TokenResolver);
        var publishing = new RunnerPublishing(state, settings.MaxArtifactBytes, settings.SignatureVerifier, settings.InstanceLease, new DbDataKit.Runner.Staging.ActivationOptions { MaxWait = settings.ActivationMaxWait },
            publishers: new DbDataKit.State.Api.PolicyPublisherKeys(trust))
        {
            Config = groupConfig,
            ReleaseChannels = settings.ReleaseChannelsNow,
            // the compatibility check names a package's tables by the connections the channels bind, as the lineage does
            ConnectionOf = CatalogOf(settings, state).Find,
        };
        RunnerPublishApi.Map(app, publishing);
        // the Runner's operations for the console's MCP endpoint, as the person the console's token names, recorded in the management audit in the state
        var http = app.Services.GetRequiredService<IHttpContextAccessor>();
        var operations = new RunnerOperations(state, publishing, () => app.Services.GetRequiredService<RunnerEngine>(), RunnerOperationCallers.FromToken(() => http.HttpContext?.ManagementTokenOrNull()))
        {
            ConnectionOf = CatalogOf(settings, state).Find,
            ConnectionTester = RunnerConnectTest.Tester(CatalogOf(settings, state), () => app.Services.GetRequiredService<RunnerEngine>().Slots, outbound,
                () => { try { return trust.Policy()?.Proxies; } catch (PublishedPolicyException) { return null; } }),
            RequestFailures = app.Services.GetRequiredService<DbDataKit.Failures.IFailureDetails>(),
            // a run of a task that changes table structure carries the console's signed approval in a header of the call, checked against the console this Runner is paired with
            ControlApproval = new ControlRunApprovalVerifier(instanceId, new MemoryReplayCache()).OfRequest(http),
        };
        var operationPipeline = new DbDataKit.Operations.OperationPipeline(new DbDataKit.Operations.OperationPipelineOptions { Audit = new ServerOperationAudit(audit, http) });
        app.MapServerOperations(new DbDataKit.Operations.OperationCatalog(operations.All), operationPipeline);
        // the screens read a failure's detail by id through the same operation, as the person the console's token names
        operations.Failures.MapFailureRoute(app, operationPipeline, ServerOperations.CallerOf);
        // a run's recordings, read through the operations an agent calls (Design: docs/integrations.md#recordings-of-a-run)
        operations.MapRecordingRoutes(app, operationPipeline, ServerOperations.CallerOf);
        RunnerSecretsApi.Map(app, state, () => groupSecrets.Store, "/api/v1", RunnerCallers.TokenResolver,
            connections: () => RunnerConnections.Inventory(state, app.Services.GetRequiredService<RunnerEngine>().Group, RunnerSettings.Product, settings.ToHostSettings().ConnectionsDirectory),
            listHeld: (_, ct) => groupSecrets.ListHeldAsync(async (opened, c) => opened is DbDataKit.Secrets.Store.ISecretAdmin admin ? [.. (await admin.ListInfoAsync("", c)).Select(i => new DbDataKit.Secrets.SecretHeld(i.Name, i.Updated == default ? null : i.Updated))] : await RunnerSecretsApi.NamesOnly(opened, c), ct));   // UI06: the overview
        // the Kerberos accounts: a keytab made from an account's password, kept in the group's store, every read audited
        RunnerKerberosApi.Map(app, state, RunnerKerberosApi.Accounts(() => groupSecrets.Store, () => groupSecrets.Provider), "/api/v1", RunnerCallers.TokenResolver);
        // the console hands the group's key to an instance it joins (plan 28c E20d); audited as runner.group.join, never the key
        var groupAudit = new AuditLog(state, RunnerState.ServiceId);
        GroupKeyApi.Map(app, "/api/v1", () => groupSecrets.Key, (context, role) => RunnerCallers.TokenResolver(context).Authorize(role).Allowed,
            (context, outcome, detail) =>
            {
                var actor = RunnerCallers.TokenResolver(context).Actor;
                var engine = app.Services.GetRequiredService<RunnerEngine>();
                groupAudit.Record(new AuditEvent("person", actor.Id, RunnerGroupSecrets.JoinVerb, outcome, ViaKind: actor.ViaKind, ViaId: actor.ViaId, TargetKind: "instance",
                    TargetId: $"{engine.InstanceId?.ToString() ?? instanceId} ({System.Net.Dns.GetHostName()})", Detail: System.Text.Json.JsonSerializer.Serialize(detail)));
            },
            held: () => groupSecrets.Held);
        RunnerBindingTestApi.Map(app, state, () => app.Services.GetRequiredService<RunnerEngine>().Slots, "/api/v1", RunnerCallers.TokenResolver, RunnerConnectTest.Create(CatalogOf(settings, state), outbound));   // UI08: try a slot's binding, up to the connection
        // plan 27a IX23: the connections the console handed over (definition and secret references, never a value); a copy whose address the outbound list leaves out is refused, naming it
        RunnerConnectionCopyApi.Map(app, state, () => app.Services.GetRequiredService<RunnerEngine>(), "/api/v1", RunnerCallers.TokenResolver,
            admit: definition =>
            {
                if (DbDataKit.Connections.ConnectionDestinations.Stored(definition) is not { } destination) return null;
                try { outbound.Check(RunnerOutbound.ConnectionCopyOperation, destination); return null; }
                catch (DbDataKit.Outbound.OutboundRefusedException ex) { return ex.Message; }
            },
            changed: connectionChecks.Run,
            reach: async (definition, ct) =>
            {
                if (app.Services.GetRequiredService<RunnerEngine>().SecretResolver is not { } secrets) return null;
                if (await DbDataKit.Delivery.DeliveryDestinations.OfAsync(definition, secrets, ct) is not { } destination || outbound.IsAllowed(destination)) return null;
                return $"The outbound list of this runner group does not allow {destination}. Add it to `outbound` of the group's runner.yaml.";
            });
        // the connections/ folder of the volume is the runner's local copy of its configuration folder in the console's configuration repository: the console reads it and puts its folder in place
        // every instance of a group follows the configuration folder the console put in place at one of them, through the group's state
        // after a new copy is put in place: the connections are checked again and the log takes the group's logs: section, without a restart
        void CopyChanged()
        {
            connectionChecks.Run();
            logSettings.Reload();
        }
        var groupCopy = RunnerConfigCopyApi.Group(configCopy, state, $"{Environment.MachineName} {settings.Volume}", CopyChanged);
        RunnerConfigCopyApi.Map(app, configCopy, state, RunnerCallers.TokenResolver, changed: CopyChanged, group: groupCopy);
        app.Lifetime.ApplicationStarted.Register(() => RunnerConfigCopyApi.Follow(groupCopy, loggers.Lines("DbDataRunner.Configuration", LogLevel.Warning), app.Lifetime.ApplicationStopping));
        app.Lifetime.ApplicationStarted.Register(() =>
        {
            startedEngine = app.Services.GetRequiredService<RunnerEngine>();
            connectionChecks.Run();
        });
        // the outbound list on the settings screen: read by a viewer; changed by an administrator, who confirms a list that cuts off a connection; kept in the group's state and used at once
        OutboundApi.Map(app, "/api/v1", outbound, new OutboundApiOptions
        {
            Allowed = (context, role) => RunnerCallers.TokenResolver(context).Authorize(role).Allowed,
            Audit = (context, outcome, detail) =>
            {
                var actor = RunnerCallers.TokenResolver(context).Actor;
                groupAudit.Record(new AuditEvent("person", actor.Id, OutboundApi.SetVerb, outcome, ViaKind: actor.ViaKind, ViaId: actor.ViaId, TargetKind: "group",
                    TargetId: settings.Group, Detail: System.Text.Json.JsonSerializer.Serialize(detail)));
            },
            Save = (context, entries) =>
            {
                var saved = groupOutbound.Save(entries, RunnerGroupConfig.AuthorOf(RunnerCallers.TokenResolver(context).Actor));
                outboundRefresh.Saw(groupOutbound.Text());
                return saved;
            },
            Connections = list => RunnerOutbound.Problems(outboundCatalog, RunnerOutbound.Names(state, settings.ToHostSettings().ConnectionsDirectory), list),
            Flagged = () => connectionChecks.Current,
            Changed = connectionChecks.Run,
        });
        RunnerGroupApi.Map(app, state, () => app.Services.GetRequiredService<RunnerEngine>(), "/api/v1", RunnerCallers.TokenResolver, groupConfig);
        GatewayLinkApi.Map(app, "/api/v1", dataChanges.Links, () => dataChanges.Notifier);
        var lineageCatalog = CatalogOf(settings, state);
        RunnerLineageApi.Map(app, state, () => app.Services.GetRequiredService<RunnerEngine>(), "/api/v1", RunnerCallers.TokenResolver, lineageCatalog.Find);   // plan 18 G18: a package's tables named by the bound connection
        RunnerTrackingApi.Map(app, state, "/api/v1", RunnerCallers.TokenResolver);   // plan 28c E18: the runner's own copy of Build's tracking, and the resolve of its divergences
        var builtin = settings.BuiltinDirectory ?? Path.Combine(AppContext.BaseDirectory, DbDataKit.Runner.BuiltInPackages.Folder);
        RunnerMetadataApi.Map(app, state, () => app.Services.GetRequiredService<RunnerEngine>(), "/api/v1", RunnerCallers.TokenResolver, builtin);   // the built-in package dbdatakit-metadata: discover and describe through a project's slot, for a person a console names
        RunnerAgentsApi.Map(app, state, () => app.Services.GetRequiredService<RunnerEngine>(), "/api/v1", RunnerCallers.TokenResolver, builtin);     // the built-in package dbdatakit-agents: an agent's evaluation set, and the scores a promotion reads
        RunnerQualityApi.Map(app, state, "/api/v1", RunnerCallers.TokenResolver, engine: () => app.Services.GetRequiredService<RunnerEngine>());    // plan 35 I3: the results of the checks its tasks evaluated, their history and the release of a block; I3a: a re-check starts the package's `check` task
        return app;
    }
}
