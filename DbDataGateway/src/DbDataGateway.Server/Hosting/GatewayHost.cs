using DbDataKit.Serving;
using DbDataKit.Serving.FlightSql;
using DbDataKit.Serving.Semantic;
using System.Net;
using System.Reflection;
using System.Security.Cryptography.X509Certificates;
using DbDataKit.Hosting;
using Microsoft.Extensions.DependencyInjection.Extensions;
using CertificateReadinessProbe = DbDataKit.Hosting.Certificates.CertificateReadinessProbe;
using DbDataGateway.Data;
using DbDataGateway.Server.Auth;
using DbDataGateway.Server.Configuration;
using DbDataGateway.Server.Data;
using DbDataGateway.Server.Serving;
using DbDataGateway.Server.Management;
using DbDataGateway.Server.Secrets;
using DbDataGateway.Server.Tls;
using Grpc.Net.Compression;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using DbDataKit.Secrets;
using Microsoft.Extensions.Options;

namespace DbDataGateway.Server.Hosting;

public static class GatewayHost
{
    public const string ServiceName = "DbDataGateway";

    /// <summary>
    /// The web application builder with the gateway's configuration sources (the data directory's config folder, DBDATAKIT_ environment variables, command line).
    /// A configuration file that cannot be parsed surfaces as <see cref="GatewayConfigException"/>.
    /// </summary>
    public static WebApplicationBuilder CreateBuilder(string[] args)
    {
        WebApplicationBuilder builder;
        try
        {
            builder = WebApplication.CreateBuilder(new WebApplicationOptions
            {
                // the framework would watch its JSON settings files, which are removed below, with a watcher only a built host closes: a refused start would leave it open
                Args = ["--hostBuilder:reloadConfigOnChange=false", .. args],
                // A Windows service starts in System32; the settings are found relative to the executable.
                ContentRootPath = AppContext.BaseDirectory,
            });
            // The settings live in the data directory's config folder (Configuration/GatewayConfigFile.cs), the variables and the command line: the framework's
            // own JSON settings files beside the executable are not read, so a file there cannot change the Gateway
            foreach (var json in builder.Configuration.Sources.OfType<Microsoft.Extensions.Configuration.Json.JsonConfigurationSource>().ToList()) builder.Configuration.Sources.Remove(json);
            var dataDirectory = GatewayConfigFile.ResolveDataDirectory(args);
            GatewayConfigFile.AddDataDirectory(builder.Configuration, dataDirectory, args);
        }
        catch (Exception ex) when (ex is InvalidDataException or FormatException)
        {
            throw new GatewayConfigException(DescribeLoadFailure(ex), [], ex);
        }
        return builder;
    }

    private static string DescribeLoadFailure(Exception ex)
    {
        var parts = new List<string>();
        for (var e = ex; e is not null; e = e.InnerException) parts.Add(e.Message);
        return "The configuration could not be read: " + string.Join(" ", parts.Distinct());
    }

    /// <summary>
    /// Builds the gateway host. <paramref name="configure"/> lets tests and embedders adjust it before it is built.
    /// <paramref name="chooseListeners"/> picks the addresses of the listeners that were given none (<see cref="GatewayListeners.Choose"/>).
    /// <paramref name="overrideServices"/> runs after the gateway's own registrations, so a test can replace one (for example the provider registry).
    /// Throws <see cref="GatewayConfigException"/> when the effective configuration is not valid (the command line exits with code 2).
    /// <paramref name="log"/> gets each entry the Gateway's levels let through as a line: the command's error stream, or the process's when null.
    /// </summary>
    public static WebApplication Build(string[] args, Action<WebApplicationBuilder>? configure = null, Action<IServiceCollection>? overrideServices = null, Func<GatewayOptions, ListenerChoice>? chooseListeners = null, Action<string>? log = null)
    {
        var builder = CreateBuilder(args);
        try
        {
            return Build(builder, args, configure, overrideServices, chooseListeners, log);
        }
        catch
        {
            // a refused start has no host to dispose the configuration, whose provider watches the folder
            try { ((IDisposable)builder.Configuration).Dispose(); }
            // recovery: the refusal is the error to report; a watcher that would not close is only logged
            catch (Exception ex) { (log ?? Console.Error.WriteLine)($"The configuration's file watcher could not be closed: {ex}"); }
            throw;
        }
    }

    private static WebApplication Build(WebApplicationBuilder builder, string[] args, Action<WebApplicationBuilder>? configure, Action<IServiceCollection>? overrideServices, Func<GatewayOptions, ListenerChoice>? chooseListeners, Action<string>? log)
    {
        // one line for each entry on the error stream, as every service of the suite writes it; the Gateway's levels decide which (docs/error-handling.md)
        builder.Logging.ClearProviders();
        builder.Logging.AddProvider(new DbDataKit.Hosting.LineLoggerProvider(log ?? (line => Console.Error.WriteLine(line))));
        var loadGuard = GatewayConfigLoadGuard.Install(builder.Configuration);
        configure?.Invoke(builder);
        // the outbound list is the group's, in gateway/outbound.yaml: a line left in server.yaml stops the start and says where the list is edited now
        if (builder.Configuration.Sources.OfType<GatewayConfigDirectorySource>().FirstOrDefault() is { } folder)
        {
            try { DbDataKit.Outbound.OutboundSettings.RefuseInFile(Path.Combine(folder.Directory, GatewayConfigFile.ServerFileName), GatewayOutbound.WhereEdited); }
            catch (DbDataKit.Outbound.OutboundSettingsException ex) { throw new GatewayConfigException(ex.Message, [], ex); }
        }

        // Strict startup validation: unknown keys, types, ranges and cross-references are errors. Later edits of a running service are
        // validated the same way, and a rejected edit keeps the last good configuration (GatewayOptionsMonitor).
        var configRoot = (IConfigurationRoot)builder.Configuration;
        var loaded = GatewayConfig.LoadOrThrow(configRoot);
        // the listeners nobody gave an address take a free port of the Gateway's block (the start sequence asks for it; a test or an embedder that does not has none); read again so the rest of the start sees them like any setting
        if (chooseListeners?.Invoke(loaded.Value!) is { Chosen.Count: > 0 } choice)
        {
            builder.Configuration.AddInMemoryCollection(GatewayListeners.AsConfiguration(choice));
            loaded = GatewayConfig.LoadOrThrow(configRoot);
        }
        builder.Services.AddSingleton<IOptionsMonitor<GatewayOptions>>(sp =>
            new GatewayOptionsMonitor(configRoot, loaded.Value!, sp.GetRequiredService<ILoggerFactory>().CreateLogger("DbDataGateway.Config"), loadGuard));

        // the process's one redactor: every resolved secret is registered with it, every client-facing error text passes through it,
        // and the shared host passes every logger through it
        builder.Services.AddSingleton(Redactor.Process);
        builder.Services.AddSingleton<IRedactor>(Redactor.Process);
        builder.Services.AddSingleton<SecretsRuntime>();

        var options = loaded.Value!;
        // the development flag gives every request without credentials a person: only on this machine, and never under a service manager
        if (options.Development) DbDataKit.Hosting.Startup.DevelopmentFlag.Check(GatewayListeners.AllAddresses(options), DbDataKit.Hosting.DbDataHostExtensions.ServiceManager());
        // the configuration folder is this Gateway's local copy of its configuration folder in the console's configuration repository; one object records the changes made to it here
        var configCopy = new DbDataKit.Config.Git.LocalConfigCopy(GatewayConfigFile.DirectoryIn(ResolveHostDirectory(options)), [""]);
        builder.Services.AddSingleton(configCopy);
        // the outbound list: the destinations this process may connect to, kept in the copy so every instance of the group checks the same list
        GatewayOutboundParts outbound;
        try { outbound = GatewayOutbound.Create(configCopy); }
        catch (Exception ex) when (ex is DbDataKit.Outbound.OutboundSettingsException or DbDataKit.Web.Trust.GroupConfigException) { throw new GatewayConfigException(ex.Message, [], ex); }
        builder.Services.AddSingleton(outbound);
        builder.Services.AddSingleton<IHostedService>(outbound.Refresh);
        // the data sources against the list: at the start, after the configuration is read again and after a change of the list; what it flags is on the card, in health and in the audit
        builder.Services.AddSingleton(sp => GatewayOutbound.Checks(outbound, () => sp.GetRequiredService<IOptionsMonitor<GatewayOptions>>().CurrentValue, sp.GetRequiredService<SecretsRuntime>(),
            () => sp.GetService<DbDataKit.State.Api.StateAuditLog>(), sp.GetRequiredService<ILoggerFactory>().CreateLogger("DbDataGateway.Outbound")));
        builder.Services.AddSingleton<IReadinessProbe>(sp => new DbDataKit.Web.Trust.OutboundConnectionsProbe(sp.GetRequiredService<DbDataKit.Web.Trust.OutboundConnectionChecks>(), "outbound-data-sources"));
        // the logs: section of server.yaml in the copy, read again each time the configuration folder is read again (a folder the console sent, a change another instance made)
        var gatewayLogs = options.Logs;
        var logSettings = new DbDataKit.Logs.LogSettingsSource(() => gatewayLogs.ToSettings(GatewayConfigFile.ServerFileName));
        UseSharedHost(builder, options, args, outbound.Gate, logSettings);
        ConfigureServices(builder.Services, options);
        ConfigureKestrel(builder, options);
        // the join step of the start: the joins the management listener's callback confirms, and what the management API made the join with
        builder.Services.AddSingleton<DbDataKit.Web.Trust.PendingJoins>();
        builder.Services.AddSingleton<Management.GatewayJoinTarget>();
        // its suite certificate, renewed from the console it joined, and the policy the console publishes; its links' health for Monitoring
        DbDataKit.Web.Trust.SuiteTrustServices.AddSuiteTrust(builder.Services, ResolveDataDirectory(options), () => SecretsRuntime.OpenStore(options));
        // the Gateway signs in to its vaults with its suite certificate and reports each vault link with its other links (SecretsRuntime takes these)
        builder.Services.AddSingleton(sp => DbDataKit.Secrets.Vault.VaultChains.Of(sp.GetRequiredService<DbDataKit.Web.Trust.SuiteTrustService>().Folder,
            sp.GetRequiredService<DbDataKit.Web.Trust.SuiteTrustService>().Links, sp.GetRequiredService<ILoggerFactory>().CreateLogger("DbDataGateway.Vaults")));
        overrideServices?.Invoke(builder.Services); // a seam for tests: replace a registration made above (the last one wins)

        var app = builder.Build();
        // a refusal of the outbound gate is logged and written to the management audit, which the group's state keeps
        outbound.Audit.Target = new LoggedOutboundAudit(new DbDataKit.State.Api.ManagementOutboundAudit(app.Services.GetRequiredService<DbDataKit.State.Api.StateAuditLog>(), "the Gateway", DbDataKit.Hosting.Startup.SuiteServices.Gateway.Program),
            app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("DbDataGateway.Outbound"));
        // a change of gateway/outbound.yaml (a configuration folder the console sent, a change another instance made) is applied as soon as the folder is read again
        var dataSourceChecks = app.Services.GetRequiredService<DbDataKit.Web.Trust.OutboundConnectionChecks>();
        app.Services.GetRequiredService<IOptionsMonitor<GatewayOptions>>().OnChange((changed, _) =>
        {
            gatewayLogs = changed.Logs;
            try { logSettings.Reload(); }
            catch (DbDataKit.Logs.LogSettingsException ex)
            {
                // recovery: the log keeps the level and the days it had until the section reads
                app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("DbDataGateway.Config").LogWarning(ex, "The logs: section of server.yaml could not be read again; the log keeps the level and the days it had.");
            }
            try { outbound.Refresh.RefreshOnce(); }
            catch (Exception ex) when (ex is DbDataKit.Outbound.OutboundSettingsException or DbDataKit.Web.Trust.GroupConfigException or IOException)
            {
                // recovery: the gate keeps the list it has, and the refresh reads the file again at its interval
                app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("DbDataGateway.Outbound").LogWarning(ex, "The Gateway's outbound list could not be read again; the list read before stays in use.");
            }
            dataSourceChecks.Run();
        });
        if (loaded.Diagnostics.Count > 0)
            app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("DbDataGateway.Config").LogWarning("{Details}", GatewayConfig.Format(loaded.Diagnostics));
        // Resolves every referenced secret (registering it for redaction), warns about literals, and fails when
        // Gateway:RequireReferencedSecrets is on and one is found.
        app.Services.GetRequiredService<SecretsRuntime>().ValidateStartup(app.Services.GetRequiredService<IOptionsMonitor<GatewayOptions>>().CurrentValue);
        dataSourceChecks.Run();
        ConnectionStartupChecks.WarnAboutTlsOptOuts(
            app.Services.GetRequiredService<IOptionsMonitor<GatewayOptions>>().CurrentValue, app.Services.GetRequiredService<SecretsRuntime>(),
            app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("DbDataGateway.Connections"));
        // The management API has a listener of its own (plan 13, P03); the guard keeps it off the Flight port and the Flight RPCs off it.
        GatewayManagementHost.Guard(app);
        app.UseDbDataPipeline();
        GatewayManagementHost.Map(app, options, ResolveDataDirectory(options), app.Services.GetRequiredService<GatewayOwnCertificate>(), configRoot);
        app.MapDbDataEndpoints();
        if (GatewayModules.Has(options, GatewayModules.FlightSql)) app.MapFlightEndpoint();
        app.MapGet("/", () => "DbDataGateway Arrow Flight SQL endpoint. Connect with a Flight SQL client.");
        return app;
    }

    /// <summary>
    /// Service/systemd integration, drain on stop, /health and /version, and request limits come from the shared host.
    /// The limits are set so that nothing a client could do before is refused: a Flight stream may run for hours and
    /// bodies keep Kestrel's 30 MB default; only the in-flight request cap (default 1000) is new.
    /// </summary>
    private static void UseSharedHost(WebApplicationBuilder builder, GatewayOptions options, string[] args, DbDataKit.Outbound.OutboundGate outbound, DbDataKit.Logs.LogSettingsSource logs) =>
        builder.UseDbDataHost(host =>
        {
            host.Outbound = outbound;
            host.Product = "dbdatakit-gateway";
            host.Version = Version;
            host.Telemetry = options.Telemetry.ToSettings("server.yaml");   // off unless telemetry.enabled (plan 22a GP28)
            // the Gateway's log in its volume, beside its state file; it keeps the detail of each failure by its id; the data layer keeps a driver's failures there too
            host.LogFolder = ResolveDataDirectory(options);
            host.Logs = logs;
            if (options.Startup.SkipFolderPermissionsCheck) host.Loosened.Add(DbDataKit.Hosting.Startup.FolderPermissions.Setting);
            host.DrainTimeout = TimeSpan.FromSeconds(Math.Max(0, options.Hosting.DrainSeconds));
            host.Limits.MaxConcurrentRequests = Math.Max(1, options.Hosting.MaxConcurrentRequests);
            host.Limits.RequestTimeout = TimeSpan.FromDays(7);
            host.Limits.RequestHeadersTimeout = TimeSpan.FromSeconds(30);
            host.Limits.KeepAliveTimeout = TimeSpan.FromSeconds(130);
            host.Limits.MaxRequestBodyBytes = 30_000_000;
            host.Limits.MaxMessageBytes = 64 * 1024 * 1024;
        }, args);

    public static string Version { get; } =
        (typeof(GatewayHost).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0").Split('+')[0];

    private static void ConfigureServices(IServiceCollection services, GatewayOptions options)
    {
        if (options.Compression.Mode == CompressionMode.Arrow || options.DataSources.Values.Any(d => d.Compression?.Mode == CompressionMode.Arrow))
            FlightIpcCompression.EnsureSupported();

        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<SessionStore>();
        services.AddSingleton<LoginThrottle>();
        services.AddSingleton<HomeCallers>();
        // the management API's operations read the person the console's token names from the request they run in
        services.AddHttpContextAccessor();
        // the development administrator, their roles on this server and their personal access token, made at the start
        if (options.Development) services.AddHostedService<GatewayDevelopment>();
        services.AddSingleton<IBasicCredentialValidator, HomeCredentialValidator>();
        services.AddSingleton<IWindowsLogon, NativeWindowsLogon>();
        services.AddSingleton<IBasicCredentialValidator, WindowsAccountValidator>();
        services.AddSingleton<IBasicCredentialValidator, PassThroughValidator>();
        services.AddSingleton<ChainedCredentialValidator>();
        services.AddSingleton<IJwtValidator, JwtBearerValidator>();
        services.AddSingleton<GatewayServing>();
        services.AddSingleton(sp =>
        {
            var current = sp.GetRequiredService<IOptionsMonitor<GatewayOptions>>().CurrentValue;
            var log = sp.GetRequiredService<ILoggerFactory>().CreateLogger("DbDataGateway.Semantic");
            var loaded = SemanticModelsLoader.Load(current, ResolveHostDirectory(current), sp.GetRequiredService<SecretsRuntime>(), problem => log.LogWarning("{Problem}", problem),
                () => sp.GetService<DbDataKit.Web.Trust.SuiteTrustService>()?.Client,
                () => { try { return sp.GetService<DbDataKit.Web.Trust.SuiteTrustService>()?.Folder.Policy()?.Proxies; } catch (DbDataKit.Trust.PublishedPolicyException) { return null; } });
            // the saved queries people keep for themselves (J27) are looked up in the state database
            loaded.UserQueries = sp.GetRequiredService<DbDataGateway.Server.State.SavedQueryStore>();
            // a record of every statement (SL23)
            loaded.Runs = sp.GetRequiredService<DbDataGateway.Server.State.SemanticRunStore>();
            // the access rules of a model with row rules (plan 22a GP11): a model that has them and finds no resolver here is refused
            loaded.Access = sp.GetRequiredService<GatewayAccess>();
            // the key of the hash mask of a column rule (plan 22a GP13): the group's, made on first use, the same on every instance and across restarts
            loaded.MaskKey = sp.GetRequiredService<DbDataGateway.Server.State.GroupMaskKey>().Current;
            // a changed server.yaml is applied to the models without a restart; the first pass only learns which names the file gives
            var directory = ResolveHostDirectory(current);
            var configured = SemanticModelsLoader.Reload(loaded, current, directory, new HashSet<string>(), _ => { });
            sp.GetRequiredService<IOptionsMonitor<GatewayOptions>>().OnChange((changed, _) =>
                configured = SemanticModelsLoader.Reload(loaded, changed, ResolveHostDirectory(changed), configured, problem => log.LogWarning("{Problem}", problem), sp.GetRequiredService<PublishedSemanticModels>()));
            return loaded;
        });
        // the definitions published to the group, in its state (plan 20 O03): each instance follows them, so a publish through any of them, or by a publisher since stopped, is served by all
        services.AddSingleton(sp => ServingKinds.StoreOf(sp.GetRequiredService<DbDataKit.State.StateDatabase>()));
        services.AddSingleton(sp => new PublishedSemanticModels(sp.GetRequiredService<DbDataKit.State.DefinitionStore>(), sp.GetRequiredService<SemanticModels>(),
            problem => sp.GetRequiredService<ILoggerFactory>().CreateLogger("DbDataGateway.Semantic").LogWarning("{Problem}", problem)));
        // the data sources a client publishes to a group (O04b), written where the configuration reads them, which is then read again
        services.AddSingleton(sp => new PublishedDataSources(sp.GetRequiredService<DbDataKit.State.DefinitionStore>(),
            ResolveHostDirectory(sp.GetRequiredService<IOptionsMonitor<GatewayOptions>>().CurrentValue),
            () => ((IConfigurationRoot)sp.GetRequiredService<IConfiguration>()).Providers.OfType<GatewayConfigDirectoryProvider>().FirstOrDefault()?.ReloadNow(),
            problem => sp.GetRequiredService<ILoggerFactory>().CreateLogger("DbDataGateway.Definitions").LogWarning("{Problem}", problem)));
        // the master data models published to the group (O10)
        services.AddSingleton(sp => new PublishedEntityModels(sp.GetRequiredService<DbDataKit.State.DefinitionStore>(),
            problem => sp.GetRequiredService<ILoggerFactory>().CreateLogger("DbDataGateway.Definitions").LogWarning("{Problem}", problem)));
        // dashboards and reports (plan 32, DBR11b): published through the same state; the module is told of a version this instance could not use, so its health says so
        services.AddSingleton(sp => new GatewayViewsPublishing(sp.GetRequiredService<DbDataKit.State.DefinitionStore>(), sp.GetRequiredService<DbDataKit.State.StateDatabase>()));
        if (GatewayModules.Has(options, GatewayModules.Views)) services.AddSingleton<GatewayViews>();
        // the knowledge module: the knowledge projects published to the group, each version staged into an index of its own before the channel moves to it
        if (GatewayModules.Has(options, GatewayModules.Knowledge))
        {
            services.AddSingleton(sp =>
            {
                var current = sp.GetRequiredService<IOptionsMonitor<GatewayOptions>>().CurrentValue;
                var state = sp.GetRequiredService<DbDataKit.State.StateDatabase>();
                return new GatewayEmbeddings(new DbDataKit.State.DefinitionStore(state), new DbDataKit.State.DefinitionPublisher(state, ServingKinds.All, new DbDataKit.State.PayloadStore(state), ServingKinds.TargetType),
                    new DbDataKit.State.PayloadStore(state), Path.Combine(ResolveDataDirectory(current), "knowledge", "models"), gate: KnowledgeGate(sp),
                    log: sp.GetRequiredService<ILoggerFactory>().CreateLogger("DbDataGateway.Knowledge"));
            });
            services.AddSingleton(sp =>
            {
                var current = sp.GetRequiredService<IOptionsMonitor<GatewayOptions>>().CurrentValue;
                var secrets = sp.GetRequiredService<SecretsRuntime>();
                var (index, vectors, vectorsProblem) = DbDataGateway.Server.State.GatewayState.OpenKnowledge(ResolveDataDirectory(current), current.State.ToSettings(),
                    text => secrets.ResolveConnectionString("Gateway:State:Connection", text, "state"), time: sp.GetRequiredService<TimeProvider>());
                var embeddings = sp.GetRequiredService<GatewayEmbeddings>();
                var log = sp.GetRequiredService<ILoggerFactory>().CreateLogger("DbDataGateway.Knowledge");
                if (vectorsProblem is not null) log.LogInformation("Knowledge is searched by words only on this state database: {Reason}", vectorsProblem);
                // the lease is asked at each pass, not now: it follows the definitions, and the follower is handed this module
                return new GatewayKnowledge(sp.GetRequiredService<DbDataKit.State.StateDatabase>(), index, vectors, vectorsProblem,
                    () => sp.GetRequiredService<DbDataGateway.Server.State.ServingInstanceLease>().InstanceKey,
                    () => [.. sp.GetRequiredService<DbDataGateway.Server.State.ServingInstanceLease>().Live().Where(i => i.DefinitionFormats?.ContainsKey(DbDataKit.Knowledge.Cli.KnowledgeDefinitions.Kind) == true).Select(i => i.Key)],
                    embeddings.Current, () => embeddings.Problem, KnowledgeGate(sp), problem: problem => log.LogWarning("{Problem}", problem), time: sp.GetRequiredService<TimeProvider>());
            });
            services.AddHostedService<GatewayKnowledgeModule>();
            // the module's own causes first; then the group's state database, without which nothing is staged or searched
            services.AddSingleton<IReadinessProbe>(sp => new ServingModuleReadinessProbe(sp.GetRequiredService<GatewayKnowledge>(), () =>
                sp.GetRequiredService<GatewayKnowledge>().Health() is { State: ServingHealthState.Ok } own && ServingModuleHealth.Of(true, false, sp.GetRequiredService<DbDataKit.State.StateDatabase>(), ServingHealthState.Down) is { State: not ServingHealthState.Ok } down
                    ? down : sp.GetRequiredService<GatewayKnowledge>().Health()));
        }
        services.AddSingleton(sp =>
        {
            var views = GatewayModules.Has(sp.GetRequiredService<IOptionsMonitor<GatewayOptions>>().CurrentValue, GatewayModules.Views) ? sp.GetRequiredService<GatewayViews>() : null;
            var knowledge = GatewayModules.Has(sp.GetRequiredService<IOptionsMonitor<GatewayOptions>>().CurrentValue, GatewayModules.Knowledge) ? sp.GetRequiredService<GatewayKnowledge>() : null;
            return new DbDataKit.State.DefinitionFollower(sp.GetRequiredService<DbDataKit.State.DefinitionStore>(),
                [sp.GetRequiredService<PublishedDataSources>(), sp.GetRequiredService<PublishedSemanticModels>(), sp.GetRequiredService<PublishedEntityModels>(), .. views?.Publications.Subscribers ?? [], .. knowledge is null ? [] : new[] { knowledge }],
                (kind, name, version, ex) =>
                {
                    sp.GetRequiredService<ILoggerFactory>().CreateLogger("DbDataGateway.Definitions").LogWarning("The published {Kind} '{Name}' version {Version} is not served here: {Message}", kind, name, version, ex.Message);
                    views?.Module.OnProblem(kind, name, version, ex);
                },
                gate: GatewayVersionGate.Create(sp.GetRequiredService<DbDataKit.State.StateDatabase>(), sp.GetRequiredService<DbDataKit.Config.Git.LocalConfigCopy>(),
                    new DbDataKit.State.Api.PolicyPublisherKeys(sp.GetRequiredService<DbDataKit.Web.Trust.SuiteTrustService>().Folder)));
        });
        services.AddHostedService<DbDataGateway.Server.State.DefinitionFollowerService>();
        // the management audit, in the state every instance of a group shares: one writer, so an entry kept while the state cannot be reached is written before the next
        services.AddSingleton(sp =>
        {
            var log = sp.GetRequiredService<ILoggerFactory>().CreateLogger("DbDataGateway.Management");
            return DbDataKit.State.Api.StateAuditLog.Management(sp.GetRequiredService<DbDataKit.State.StateDatabase>(), DbDataGateway.Server.State.GatewayState.ServiceId,
                (message, ex) => log.LogWarning(ex, "{Message}", message));
        });
        // the result cache (plan 24a UC12 to UC14): in memory in this instance; off for every definition that does not say so; with a group's state the instances share their clears through per-dataset epochs (no row data in the state)
        services.AddSingleton(sp => new DbDataGateway.Server.State.ServingCacheEpochStore(sp.GetRequiredService<DbDataKit.State.StateDatabase>(), sp.GetRequiredService<TimeProvider>()));
        // the access rules (plan 22a GP10, GP11): the group's record of when each rules table last changed, and the resolver over it with the Gateway's reader of a rules table's names
        services.AddSingleton(sp => new DbDataGateway.Server.State.GroupMaskKey(sp.GetRequiredService<DbDataKit.State.StateDatabase>(), sp.GetRequiredService<DbDataGateway.Server.State.GroupSessionKey>(), sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton(sp => DbDataGateway.Server.State.RulesTableLedger.For(sp.GetRequiredService<DbDataKit.State.StateDatabase>(), sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton(sp =>
        {
            var current = sp.GetRequiredService<IOptionsMonitor<GatewayOptions>>();
            var secrets = sp.GetRequiredService<SecretsRuntime>();
            return new GatewayAccess(sp.GetRequiredService<DataSourceCatalog>(), () => current.CurrentValue, () => sp.GetRequiredService<SemanticModels>(), sp.GetRequiredService<DbDataGateway.Server.State.RulesTableLedger>(),
                (source, physical) => GatewayLineageGraph.DatasetIdentity(current.CurrentValue.DataSources,
                    (name, text) => secrets.ResolveConnectionString($"Gateway:DataSources:{name}:ConnectionString", text, current.CurrentValue.DataSources[name].Provider), source, physical),
                sp.GetRequiredService<DbDataKit.State.Api.StateAuditLog>(), sp.GetRequiredService<ILoggerFactory>().CreateLogger("DbDataGateway.Access"), sp.GetRequiredService<TimeProvider>(),
                entityModels: () => sp.GetRequiredService<PublishedEntityModels>().All);
        });
        services.AddSingleton(sp =>
        {
            var current = sp.GetRequiredService<IOptionsMonitor<GatewayOptions>>();
            var state = sp.GetRequiredService<DbDataKit.State.StateDatabase>();
            return new GatewayCache(sp.GetRequiredService<DataSourceCatalog>(), () => current.CurrentValue, () => sp.GetRequiredService<SemanticModels>(),
                sp.GetRequiredService<DbDataGateway.Server.State.ServingCacheEpochStore>(), sp.GetRequiredService<TimeProvider>(), access: sp.GetRequiredService<GatewayAccess>());
        });
        services.AddHostedService(sp => new ServingCacheSyncService(sp.GetRequiredService<GatewayCache>()));
        // the physical tables the served models put access rules on (plan 22a GP12): one index for the pass-through refusal and the catalog listing, rebuilt when the set of served definitions changes
        services.AddSingleton(sp => new RuledTables(() => sp.GetRequiredService<SemanticModels>(), () => sp.GetRequiredService<PublishedEntityModels>().All));
        services.AddSingleton<IServingServices>(sp => sp.GetRequiredService<GatewayServing>().WithSemantic(sp.GetRequiredService<SemanticModels>())
            .WithCache(sp.GetRequiredService<GatewayCache>().Store, sp.GetRequiredService<GatewayCache>().Policy)
            .WithPassThroughGuard(sp.GetRequiredService<RuledTables>(), sp.GetRequiredService<DataSourceCatalog>(), sp.GetRequiredService<ILoggerFactory>().CreateLogger("DbDataGateway.Access"), sp.GetService<GatewayEvents>()));
        services.AddSingleton(sp =>
        {
            var current = sp.GetRequiredService<IOptionsMonitor<GatewayOptions>>();
            return new FlightSqlModule(new FlightSqlOptions
            {
                Compression = () => current.CurrentValue.Compression,
                SourceCompression = name => current.CurrentValue.DataSources.TryGetValue(name, out var source) ? source.Compression : null,
                LogSql = () => current.CurrentValue.LogSql,
                ServerName = "DbDataGateway",
                ServerVersion = typeof(GatewayHost).Assembly.GetName().Version?.ToString(3) ?? "1.0.0",
            }, sp.GetRequiredService<TimeProvider>());
        });
        if (GatewayModules.Has(options, GatewayModules.FlightSql))
        {
            services.AddHostedService<FlightSqlModuleService>();
            // the Flight module's own state first; when it is serving, the group's state database, which sessions and prepared statements need: without it Flight SQL still reads the hand-made data sources, so the line is degraded
            services.AddSingleton<IReadinessProbe>(sp => new ServingModuleReadinessProbe(sp.GetRequiredService<FlightSqlModule>(), () =>
                sp.GetRequiredService<FlightSqlModule>().Health() is { State: not ServingHealthState.Ok } own ? own : ServingModuleHealth.Of(true, false, sp.GetRequiredService<DbDataKit.State.StateDatabase>(), ServingHealthState.Degraded)));
        }
        // the public listener: the modules that have no port of their own answer on it, by path; it starts before them and holds each mount as the module starts
        services.AddSingleton<PublicMounts>();
        services.AddHostedService<PublicListener>();
        // the identity home (plan 20, O06): a web application of its own, only when asked for
        if (GatewayModules.Has(options, GatewayModules.Identity))
        {
            services.AddSingleton<GatewayIdentityModule>();
            services.AddHostedService(sp => sp.GetRequiredService<GatewayIdentityModule>());
            services.AddSingleton<IReadinessProbe>(sp => new ServingModuleReadinessProbe(sp.GetRequiredService<GatewayIdentityModule>()));
        }
        if (GatewayModules.Has(options, GatewayModules.Apps))
        {
            services.AddSingleton<GatewayAppsModule>();
            services.AddHostedService(sp => sp.GetRequiredService<GatewayAppsModule>());
            services.AddSingleton<IReadinessProbe>(sp => new ServingModuleReadinessProbe(sp.GetRequiredService<GatewayAppsModule>()));
        }
        if (GatewayModules.Has(options, GatewayModules.Store))
        {
            services.AddSingleton<GatewayStoreModule>();
            services.AddHostedService(sp => sp.GetRequiredService<GatewayStoreModule>());
            services.AddSingleton<IReadinessProbe>(sp => new ServingModuleReadinessProbe(sp.GetRequiredService<GatewayStoreModule>()));
        }
        if (GatewayModules.Has(options, GatewayModules.Mcp))
        {
            services.AddSingleton(sp => new McpServices(sp.GetRequiredService<IOptionsMonitor<GatewayOptions>>(), sp.GetRequiredService<DbDataKit.State.StateDatabase>(), sp.GetRequiredService<SecretsRuntime>(),
                sp.GetRequiredService<IServingServices>(), sp.GetRequiredService<SemanticModels>(), sp.GetRequiredService<PublishedEntityModels>(), sp.GetRequiredService<GatewayViewsPublishing>(), sp.GetRequiredService<HomeCallers>(), sp.GetRequiredService<GatewayCache>()));
            services.AddSingleton<GatewayMcpModule>();
            services.AddHostedService(sp => sp.GetRequiredService<GatewayMcpModule>());
            services.AddSingleton<IReadinessProbe>(sp => new ServingModuleReadinessProbe(sp.GetRequiredService<GatewayMcpModule>()));
        }
        // the drafts of previews and channels (plan 21 CH07) live where the store module or the apps host writes them: their expiry runs when either is on
        if (GatewayModules.Has(options, GatewayModules.Store) || GatewayModules.Has(options, GatewayModules.Apps))
            services.AddHostedService(sp => new GatewayDraftSweeper(
                GatewayStoreModule.ApiOf(sp.GetRequiredService<IOptionsMonitor<GatewayOptions>>(), sp.GetRequiredService<DbDataKit.State.StateDatabase>(), sp.GetRequiredService<SecretsRuntime>(), sp.GetRequiredService<PublishedEntityModels>()),
                sp.GetRequiredService<DbDataKit.Monitoring.INotificationFeed>(), () => sp.GetRequiredService<IOptionsMonitor<GatewayOptions>>().CurrentValue.Store, sp.GetRequiredService<ILoggerFactory>().CreateLogger("Previews")));
        // saved queries and requests over REST (plan 14a SL31): a listener of its own, only when asked for
        if (GatewayModules.Has(options, GatewayModules.Feeds))
        {
            services.AddSingleton(sp => new GatewayFeeds(sp.GetRequiredService<IOptionsMonitor<GatewayOptions>>(), sp.GetRequiredService<DbDataKit.Serving.IServingServices>(), sp.GetRequiredService<SemanticModels>(), sp.GetRequiredService<HomeCallers>(),
                sp.GetRequiredService<DbDataKit.State.Api.StateAuditLog>(), sp.GetRequiredService<TimeProvider>()));
            services.AddSingleton<GatewayFeedsModule>();
            services.AddHostedService(sp => sp.GetRequiredService<GatewayFeedsModule>());
        }
        if (GatewayModules.Has(options, GatewayModules.Views))
        {
            services.AddSingleton<GatewayViewsModule>();
            services.AddHostedService(sp => sp.GetRequiredService<GatewayViewsModule>());
            services.AddSingleton<IReadinessProbe, ViewsReadinessProbe>();
            services.AddSingleton<GatewaySubscriptions>();   // the views-export task in process (plan 32 DBR18): idle unless this instance can export
            services.AddHostedService(sp => sp.GetRequiredService<GatewaySubscriptions>());
        }

        // a stale link to the console is told from the Gateway itself, through its own outbox (GatewayAlerts)
        services.AddSingleton(sp => GatewayAlerts.Create(sp.GetRequiredService<DbDataKit.Config.Git.LocalConfigCopy>().Folder, sp.GetRequiredService<DbDataKit.State.StateDatabase>(),
            sp.GetRequiredService<DbDataKit.Web.Trust.SuiteTrustService>().Links, sp.GetRequiredService<SecretsRuntime>().ResolverWith(Management.GatewayConnectionCopies.Vaults(Management.GatewayConnectionCopies.In(sp.GetRequiredService<DbDataKit.State.StateDatabase>()))), sp.GetRequiredService<GatewayOutboundParts>().Gate,
            () => sp.GetRequiredService<DbDataKit.Connections.Bindings.LifecycleSource>().Current, sp.GetRequiredService<ILoggerFactory>().CreateLogger("DbDataGateway.Alerts")));
        services.AddHostedService(sp => sp.GetRequiredService<GatewayAlerts>());

        // The shared providers: one registry, one composer, one failure model per engine. A failed connection's driver text stays on the failure's
        // inner exception, which the data layer keeps as the failure's detail for an administrator.
        services.AddSingleton(_ => DbDataGateway.Server.Data.GatewaySources.Providers());
        services.AddSingleton<QueryLimits>();
        services.AddSingleton<ActiveQueries>();
        services.AddSingleton<DataSourceCatalog>();

        services.AddHostedService<MaintenanceService>();

        services
            .AddGrpc(o =>
            {
                o.Interceptors.Add<RedactingInterceptor>(); // outermost: scrubs the detail of every RpcException
                o.Interceptors.Add<FlightAuthInterceptor>();
                o.Interceptors.Add<LoginThrottleInterceptor>();
                o.MaxReceiveMessageSize = 64 * 1024 * 1024;
                o.ResponseCompressionAlgorithm = "gzip";
                o.ResponseCompressionLevel = System.IO.Compression.CompressionLevel.Fastest;
                o.CompressionProviders = [new GzipCompressionProvider(System.IO.Compression.CompressionLevel.Fastest)];
            })
            .AddFlightServer<ServingFlightServer>();
    }

    // what an instance checks of a knowledge project or an embedding model before it uses it: the signature rules every published version meets here
    private static Func<DbDataKit.State.DefinitionVersion, string?> KnowledgeGate(IServiceProvider sp) =>
        GatewayVersionGate.Create(sp.GetRequiredService<DbDataKit.State.StateDatabase>(), sp.GetRequiredService<DbDataKit.Config.Git.LocalConfigCopy>(),
            new DbDataKit.State.Api.PolicyPublisherKeys(sp.GetRequiredService<DbDataKit.Web.Trust.SuiteTrustService>().Folder));

    private static void ConfigureKestrel(WebApplicationBuilder builder, GatewayOptions options)
    {
        string dataDirectory = ResolveDataDirectory(options);
        // the Gateway's own certificate, made from its settings on first use; a group of instances shares it through the state. Without TLS nothing is
        // resolved, so the state is not opened here and a start fails at the step that is really wrong (a literal secret, say)
        builder.Services.AddSingleton(sp => new GatewayOwnCertificate(() => options.Tls.Mode == TlsMode.None ? null : GatewayTls.Manage(options, dataDirectory, sp.GetRequiredService<ILoggerFactory>().CreateLogger("Tls"),
            secrets: sp.GetRequiredService<SecretsRuntime>())));
        // the slots' bindings of the group's definitions are a file of its configuration folder, which every publisher over the state reads
        // what opening the state did that the administrator must know (a module at an earlier release's layout, not carried over) is a warning of the log
        builder.Services.AddSingleton(sp => GatewayDefinitionsManagement.UseBindings(LogNotices(DbDataGateway.Server.State.GatewayState.Open(dataDirectory, options.State.ToSettings(),
            text => sp.GetRequiredService<SecretsRuntime>().ResolveConnectionString("Gateway:State:Connection", text, "state")), sp.GetRequiredService<ILoggerFactory>().CreateLogger("DbDataGateway.State")),
            sp.GetRequiredService<DbDataKit.Config.Git.LocalConfigCopy>()));
        builder.Services.AddSingleton(sp => new DbDataKit.State.NotificationFeedStore(sp.GetRequiredService<DbDataKit.State.StateDatabase>(), DbDataGateway.Server.State.GatewayState.ServiceId));
        builder.Services.AddSingleton<DbDataKit.Monitoring.INotificationFeed>(sp => sp.GetRequiredService<DbDataKit.State.NotificationFeedStore>());
        builder.Services.AddSingleton(sp => new DbDataGateway.Server.State.SavedQueryStore(sp.GetRequiredService<DbDataKit.State.StateDatabase>()));
        builder.Services.AddSingleton(sp => new DbDataGateway.Server.State.SemanticRunStore(sp.GetRequiredService<DbDataKit.State.StateDatabase>()));
        // what statements read, as a summary per table for the lineage (plan 18 G08): counted in memory, written every few seconds
        builder.Services.AddSingleton(sp => new DbDataGateway.Server.State.TableReadStore(sp.GetRequiredService<DbDataKit.State.StateDatabase>()));
        builder.Services.AddSingleton(sp => new DbDataGateway.Server.State.TableReadRecorder(sp.GetRequiredService<DbDataGateway.Server.State.TableReadStore>(), sp.GetRequiredService<TimeProvider>()));
        builder.Services.AddHostedService<DbDataGateway.Server.State.TableReadFlushService>();
        builder.Services.AddSingleton<GatewayEvents>();
        builder.Services.AddSingleton<DbDataGateway.Server.State.GroupSessionKey>();
        // the secrets a group's clients keep on it (plan 20 O04b); the state is looked up when a client's secret is first asked for, never to open the state itself
        builder.Services.AddSingleton(sp => new GroupSecretStore(() => sp.GetRequiredService<DbDataKit.State.StateDatabase>(), () => sp.GetRequiredService<DbDataGateway.Server.State.GroupSessionKey>()));
        // the Kerberos accounts' keytabs go where the Gateway's other secrets go: the group's store when the group shares one
        builder.Services.AddSingleton(sp => sp.GetRequiredService<GroupSecretStore>() is { Enabled: true } kerberosGroup
            ? DbDataGateway.Server.Management.GatewayKerberosAccounts.Over(kerberosGroup, sp.GetRequiredService<DbDataKit.State.Api.StateAuditLog>())
            : DbDataGateway.Server.Management.GatewayKerberosAccounts.Over(DbDataGateway.Server.Secrets.SecretsRuntime.OpenStore(sp.GetRequiredService<Microsoft.Extensions.Options.IOptionsMonitor<GatewayOptions>>().CurrentValue), sp.GetRequiredService<DbDataKit.State.Api.StateAuditLog>()));
        builder.Services.AddHostedService<DbDataGateway.Server.State.GatewayStateStartup>();
        // its own state's retention and snapshot, in this process (plan 35 I1): state.housekeeping
        // and its part of the suite's backup set: the console's backup.yml in its copy of its configuration folder, the state with the part of its volume a restore needs
        builder.Services.AddSingleton(sp => BackupOf(options, sp.GetRequiredService<ILoggerFactory>().CreateLogger("DbDataGateway.Housekeeping")));
        builder.Services.AddHostedService(sp => new DbDataKit.State.Engines.Housekeeping.StateHousekeeping(sp.GetRequiredService<DbDataKit.State.StateDatabase>(), DbDataGateway.Server.State.GatewayState.Modules,
            DbDataGateway.Server.State.GatewayState.ScopeOf(), DbDataGateway.Server.State.GatewayState.ServiceId, options.State.ToSettings(), dataDirectory,
            sp.GetRequiredService<ILoggerFactory>().CreateLogger("DbDataGateway.Housekeeping"), sp.GetRequiredService<DbDataKit.Recovery.ServerBackup>().Plan,
            sp.GetRequiredService<DbDataKit.Recovery.ServerBackup>().CopyVolumeAsync));
        // the outbox of run requests to the linked Runner group, and its sender: a request waits there while the Runner group is away
        builder.Services.AddSingleton(DbDataGateway.Server.Serving.GatewayRunRequests.Create);
        builder.Services.AddHostedService(sp => new DbDataGateway.Server.Serving.GatewayRunRequestSender(sp.GetRequiredService<DbDataKit.RunRequests.RunRequestOutbox>()));
        // this instance's row in the state, where the instances of its group find each other (plan 20 O02)
        builder.Services.AddSingleton<DbDataGateway.Server.State.ServingInstanceLease>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<DbDataGateway.Server.State.ServingInstanceLease>());
        builder.Services.AddSingleton<IReadinessProbe>(sp => new CertificateReadinessProbe(() => sp.GetRequiredService<GatewayOwnCertificate>().Current, GatewayTls.RenewBeforeDays));
        // the Gateway's own certificate, which it presents until it holds its suite certificate, is renewed by the Gateway itself
        if (options.Tls.Mode != TlsMode.None)
            builder.Services.AddHostedService(sp => new DbDataKit.Web.Trust.ManagementCertificateUpkeep(sp.GetRequiredService<GatewayOwnCertificate>().Management!, () => true,
                sp.GetRequiredService<ILoggerFactory>().CreateLogger("Tls")));
        // the group's host-name list, and the certificate the public and Flight SQL listeners serve for each of its names; the management listener keeps the Gateway's own
        builder.Services.AddSingleton(sp => new GatewayHostNames(sp.GetRequiredService<DbDataKit.Config.Git.LocalConfigCopy>().Folder, sp.GetRequiredService<DbDataKit.Config.Git.LocalConfigCopy>()));
        // the install's channels list: which channels are production, kept in lifecycles/default.yaml of the configuration folder, as the console sends it
        builder.Services.AddSingleton(sp => new DbDataKit.Connections.Bindings.LifecycleSource(sp.GetRequiredService<DbDataKit.Config.Git.LocalConfigCopy>().Folder));
        // the group's host bindings: the app instance at the root of a name of the list
        builder.Services.AddSingleton(sp => new DbDataGateway.Server.Serving.GatewayHostBindings(sp.GetRequiredService<DbDataKit.Config.Git.LocalConfigCopy>().Folder, sp.GetRequiredService<GatewayHostNames>(), sp.GetRequiredService<DbDataKit.Config.Git.LocalConfigCopy>()));
        builder.Services.AddSingleton(sp => new PublicCertificates(sp.GetRequiredService<GatewayHostNames>(), sp.GetRequiredService<GatewayOwnCertificate>(),
            () => sp.GetRequiredService<IOptionsMonitor<GatewayOptions>>().CurrentValue, sp.GetRequiredService<SecretsRuntime>(), sp.GetRequiredService<ILoggerFactory>().CreateLogger("Tls"),
            new GroupCertificate(sp.GetRequiredService<DbDataKit.State.StateDatabase>(), sp.GetRequiredService<DbDataGateway.Server.State.GroupSessionKey>(), GroupCertificate.PublicSetting)));

        builder.WebHost.ConfigureKestrel(kestrel =>
        {
            kestrel.AddServerHeader = false;
            // Flight streams large result sets; do not cap or time out the response body.
            kestrel.Limits.MinResponseDataRate = null;
            kestrel.Limits.Http2.KeepAlivePingDelay = TimeSpan.FromSeconds(30);

            // the certificate is loaded here, not by the Flight listener: the management and identity listeners need it when the instance serves no Flight SQL
            var certificate = kestrel.ApplicationServices.GetRequiredService<GatewayOwnCertificate>();
            certificate.Load();
            if (GatewayModules.Has(options, GatewayModules.FlightSql))
                foreach (var url in GatewayListeners.Parsed(options.FlightSql.Listen))
                    kestrel.Listen(url.Address, url.Port, listen =>
                    {
                        listen.Protocols = HttpProtocols.Http2;
                        if (options.Tls.Mode == TlsMode.None) return;
                        var certificates = kestrel.ApplicationServices.GetRequiredService<PublicCertificates>();
                        listen.UseHttps(https =>
                        {
                            // Looked up per handshake, by the name the client asks for, so a rotated certificate or a change of the host-name list is served without a restart.
                            https.ServerCertificateSelector = (_, name) => certificates.Select(name);
                            https.SslProtocols = System.Security.Authentication.SslProtocols.Tls12 | System.Security.Authentication.SslProtocols.Tls13;
                        });
                    });
            GatewayManagementHost.Listen(kestrel, options, certificate, kestrel.ApplicationServices.GetRequiredService<DbDataKit.Web.Trust.SuiteTrustService>().Folder);
        });
    }

    /// <summary>Writes each notice of opening <paramref name="state"/> (<see cref="DbDataKit.State.StateDatabase.Notices"/>) to <paramref name="log"/> as a warning, and returns the database.</summary>
    private static DbDataKit.State.StateDatabase LogNotices(DbDataKit.State.StateDatabase state, ILogger log)
    {
        foreach (var notice in state.Notices) log.LogWarning("{Notice}", notice);
        return state;
    }

    /// <summary>
    /// The folder of the Gateway's working files: its certificate, the secret store and its key ring, the identity home's keys, the apps, the export
    /// component and the audit files. It is <see cref="VolumeOf"/> the data folder (<see cref="ResolveHostDirectory"/>).
    /// Design: docs/install.md#the-data-folder-and-the-volume
    /// </summary>
    public static string ResolveDataDirectory(GatewayOptions options) => VolumeOf(ResolveHostDirectory(options));

    /// <summary>
    /// The Gateway's data folder: its configuration repository (<c>config/</c>, with <c>server.yaml</c>), the join request, the first-run invitation
    /// and the startup logs. <c>dataDirectory</c> in the settings, else <c>DBDATAKIT_DATA_GATEWAY</c>, or the folder gateway under <c>DBDATAKIT_DATA</c>,
    /// else the machine folder (%ProgramData%\DbDataKit\gateway, /var/lib/dbdatakit/gateway).
    /// </summary>
    public static string ResolveHostDirectory(GatewayOptions options, Func<string, string?>? environment = null)
    {
        if (!string.IsNullOrWhiteSpace(options.DataDirectory)) return Path.GetFullPath(options.DataDirectory);
        return Path.GetFullPath(DbDataKit.State.SuiteEnvironment.ResolveServiceFolder("gateway", environment));
    }

    /// <summary>
    /// The Gateway's part of the suite's backup set: each snapshot copies the Gateway's volume (<see cref="VolumeOf"/> its data folder: <c>/volume</c>
    /// in its image), reads the console's <c>backup.yml</c> from its configuration folder in the data folder, and reads a relative
    /// <c>backup_directory</c> of its own settings from the volume, as its recovery report does.
    /// Design: docs/backup-and-recovery.md#the-backup-set
    /// </summary>
    /// <param name="options">The Gateway's settings.</param>
    /// <param name="log">Where a set that does not read is told.</param>
    /// <param name="environment">Reads an environment variable; null reads the process's.</param>
    public static DbDataKit.Recovery.ServerBackup BackupOf(GatewayOptions options, ILogger? log = null, Func<string, string?>? environment = null)
    {
        var dataFolder = ResolveHostDirectory(options, environment);
        var volume = VolumeOf(dataFolder, environment);
        return new DbDataKit.Recovery.ServerBackup("gateway", volume, volume, options.State.ToSettings().Housekeeping, GatewayConfigFile.DirectoryIn(dataFolder), log: log,
            environment: environment);
    }

    /// <summary>The volume folder of a data folder: <c>DBDATAKIT_VOLUME_GATEWAY</c>, else the data folder itself.</summary>
    public static string VolumeOf(string dataFolder, Func<string, string?>? environment = null) => DbDataKit.State.SuiteEnvironment.VolumeFolder("gateway", dataFolder, environment);
}

/// <summary>Housekeeping: drops expired sessions and the Flight SQL results and statements nobody came back for.</summary>
public sealed class MaintenanceService(SessionStore sessions, LoginThrottle throttle, FlightSqlModule flight, ILogger<MaintenanceService> log) : BackgroundService
{
    [DbDataKit.Failures.FailureEdge("each pass of the maintenance sweep")]
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(15));
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    sessions.Sweep();
                    throttle.Sweep();
                    await flight.SweepAsync();
                }
                catch (Exception ex)
                {
                    DbDataKit.Failures.FailureLog.Fail(log, ex, "the maintenance sweep", level: Microsoft.Extensions.Logging.LogLevel.Warning);
                }
            }
        }
        catch (OperationCanceledException) { /* shutting down */ }
    }
}

/// <summary>Starts the Flight SQL module on Gateway's services when the host starts, and drains it and stops it (disposing the results nobody fetched) when the host stops.</summary>
public sealed class FlightSqlModuleService(FlightSqlModule module, IServingServices services) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken) => module.StartAsync(services, cancellationToken);

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        await module.DrainAsync(cancellationToken);
        await module.StopAsync(cancellationToken);
    }
}
