using DbDataGateway.Server.Secrets;
using DbDataKit.Recovery;
using DbDataKit.State;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DbDataKit.Config.Git;
using DbDataKit.Hosting.Local;
using DbDataKit.State.Api;
using DbDataKit.Web.Trust;
using DbDataGateway.Server.Auth;
using DbDataGateway.Server.Configuration;
using DbDataGateway.Server.Data;
using DbDataGateway.Server.Hosting;
using DbDataGateway.Server.Tls;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Connections.Features;
using Microsoft.AspNetCore.Server.Kestrel.Core;

namespace DbDataGateway.Server.Management;

/// <summary>
/// The Gateway's management API as a listener (plan 13, P03): HTTPS on a port of its own, never the Flight port. A connection to it is tagged when it is accepted, and a middleware keeps the two apart whatever the port
/// numbers are: a management path on the Flight listener is a 404, and on the management listener only the management paths and the shared <c>/health</c> and <c>/version</c> answer. The calls themselves are
/// <see cref="GatewayManagement"/>'s. The suite certificate, the token check and the roles are the shared ones every product has.
/// </summary>
public static class GatewayManagementHost
{
    /// <summary>The connection item that says a connection came in on the management listener.</summary>
    public const string ListenerItem = "dbdata.listener.management";

    /// <summary>
    /// Joins the console a <c>join-request.yaml</c> in the data directory names, before the server starts: a listener of its own on the management API's
    /// addresses, with the certificate the management API will present, answers the console's callback and nothing else, and stops once the join is made.
    /// The join reports the instance's listen settings, and the key of its group when it holds one; it keeps the group's key the console hands over and, for a
    /// further instance of a group, writes the group's ports to <c>config/server.yaml</c> as its own. The server is then built again on what the join kept, so
    /// its listeners start on the group's ports and an instance of a group serves the group's certificate.
    /// Design: docs/install.md#one-startup-sequence
    /// </summary>
    /// <returns>True when a join request was there and the server must be built again; false when there was none.</returns>
    public static async Task<bool> JoinAsync(WebApplication app, string dataDirectory, CancellationToken ct)
    {
        if (!File.Exists(ServerJoin.RequestPath(dataDirectory))) return false;
        var options = app.Services.GetRequiredService<Microsoft.Extensions.Options.IOptionsMonitor<GatewayOptions>>().CurrentValue;
        var target = app.Services.GetRequiredService<GatewayJoinTarget>();
        if (target.State is null || target.InstanceId is null)
            throw new InvalidOperationException($"The join request {ServerJoin.RequestPath(dataDirectory)} cannot be used: the management API is off here (`management.enabled: false`, or `tls.mode` None), "
                + "so the console cannot call this gateway back. Turn the management API on and start the gateway again.");
        var addresses = GatewayListeners.Parsed(options.Management.Listen).ToList();
        if (addresses.Count == 0) throw new InvalidOperationException("The management API has no address to listen on.");
        var certificate = app.Services.GetRequiredService<GatewayOwnCertificate>().Load()
            ?? throw new InvalidOperationException("This gateway has no certificate for the console to pin.");
        var sessionKey = app.Services.GetRequiredService<DbDataGateway.Server.State.GroupSessionKey>();
        var pending = new PendingJoins();
        var trust = app.Services.GetRequiredService<SuiteTrustService>().Folder;
        var callback = CallbackListener(addresses, certificate, trust, pending, app.Services.GetRequiredService<Microsoft.Extensions.Logging.ILoggerFactory>());
        try
        {
            // a port another program holds fails here, as it would fail the server's own listener
            await callback.StartAsync(ct);
            await ServerJoin.RunAsync(dataDirectory,
                () => new JoiningServer("gateway", target.InstanceId, Dns.GetHostName(), ServerJoin.AddressFor(addresses[0].ToUri()), DbDataKit.Hosting.Certificates.CertificateFingerprint.Of(certificate),
                    ConsoleSigningKey.Generate(), Listeners: GatewayListeners.Reported(options), GroupKey: sessionKey.Key.HeldText(), GroupCheck: sessionKey.Key.CheckValue),
                pending, trust, ct,
                // the console it joins is on its outbound list without being listed, and the join goes through the gate
                outbound: app.Services.GetRequiredService<GatewayOutboundParts>().Gate,
                keep: joined =>
                {
                    if (joined.GroupKey is { } key) sessionKey.Join(key);
                    if (joined.Listeners is { } group) GatewayListeners.TakeGroup(GatewayConfigFile.PathIn(dataDirectory), options, group);
                });
        }
        catch (ServerJoinException ex) { throw DbDataKit.Hosting.Startup.StartupStepException.JoinFailed(ex.Console, ex.Answer, ex.Message, ex); }
        finally
        {
            await callback.StopAsync(CancellationToken.None);
            await callback.DisposeAsync();
        }
        return true;
    }

    /// <summary>
    /// The listener that answers the console's callback during a join: the management API's addresses, the callback route only, and the certificate the
    /// management listener presents (the suite certificate once the Gateway holds one, its own before), which is the one the join names.
    /// </summary>
    internal static WebApplication CallbackListener(IReadOnlyList<DbDataKit.Hosting.Startup.ListenUrl> addresses, System.Security.Cryptography.X509Certificates.X509Certificate2 certificate,
        DbDataKit.Trust.SuiteTrustFolder trust, PendingJoins pending, Microsoft.Extensions.Logging.ILoggerFactory loggers)
    {
        var builder = WebApplication.CreateSlimBuilder();
        DbDataKit.Hosting.ServiceLogging.ForwardTo(builder.Logging, loggers);
        builder.WebHost.ConfigureKestrel(kestrel =>
        {
            kestrel.AddServerHeader = false;
            foreach (var url in addresses) kestrel.Listen(url.Address, url.Port, listen => listen.UseSuiteHttps(new SuiteListener(trust, () => certificate)));
        });
        var callback = builder.Build();
        callback.MapJoinCallback(pending);
        return callback;
    }


    /// <summary>
    /// Adds the management listener to Kestrel (after the Flight one), only when the options ask for it and TLS is on. It presents the Gateway's suite
    /// certificate, or its own certificate until it joined, and takes a trusted suite peer's certificate.
    /// </summary>
    public static void Listen(KestrelServerOptions kestrel, GatewayOptions options, GatewayOwnCertificate holder, DbDataKit.Trust.SuiteTrustFolder trust)
    {
        if (!options.Management.Enabled || options.Tls.Mode == TlsMode.None) return;
        foreach (var url in GatewayListeners.Parsed(options.Management.Listen))
            kestrel.Listen(url.Address, url.Port, listen =>
            {
                listen.Use(next => async connection =>
                {
                    connection.Items[ListenerItem] = true;
                    await next(connection);
                });
                listen.Protocols = HttpProtocols.Http1AndHttp2;
                listen.UseSuiteHttps(new SuiteListener(trust, () => holder.Current));
            });
    }

    /// <summary>
    /// The areas of the management API that trusted suite peers other than the console may call, when the policy lets their group: a data-change notice
    /// (<c>data</c>, as a Publisher, which reads nothing) and the lineage graph (<c>lineage</c>, without the names of the readers, as a Publisher sees it).
    /// </summary>
    public static PeerArea? PeerAreas(HttpContext context) => (context.Request.Method, context.Request.Path.Value) switch
    {
        ("POST", "/api/v1/cache/changed") => new(DbDataKit.Serving.GatewayPeerAreas.Data, ServerRole.Publisher),
        ("GET", "/api/v1/lineage") => new(DbDataKit.Serving.GatewayPeerAreas.Lineage, ServerRole.Publisher),
        _ => null,
    };

    private static bool OnManagementListener(HttpContext context) => context.Features.Get<IConnectionItemsFeature>()?.Items.ContainsKey(ListenerItem) == true;

    /// <summary>Keeps management paths off the Flight listener and everything else off the management one. Runs first, before the shared pipeline answers anything.</summary>
    public static void Guard(WebApplication app)
    {
        app.Use(async (context, next) =>
        {
            var path = context.Request.Path.Value ?? "";
            var management = path.StartsWith("/api/", StringComparison.Ordinal) || path.StartsWith("/management/", StringComparison.Ordinal);
            var shared = path.StartsWith("/health", StringComparison.Ordinal) || path == "/version";
            var onManagement = OnManagementListener(context);
            if ((management && !onManagement) || (onManagement && !management && !shared))
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }
            await next();
        });
    }

    /// <summary>Maps the token check and the calls, and starts the local channel if asked. Called once, with the options the server started with.</summary>
    /// <summary>What this Gateway's report of what restoring it depends on is built from (<c>GET /api/v1/recovery</c>).</summary>
    // the install's channels list in the Gateway's configuration folder, as it is now
    private static DbDataKit.Dialect.ReleaseChannelList ReleaseChannels(WebApplication app) => app.Services.GetRequiredService<DbDataKit.Connections.Bindings.LifecycleSource>().Current;

    private static DbDataKit.Recovery.RecoverySources RecoverySources(WebApplication app, GatewayOptions options, string hostDirectory, string dataDirectory, string serverYaml, string configDirectory,
        string instanceId, GatewayOwnCertificate holder, DbDataKit.State.StateDatabase state)
    {
        var current = app.Services.GetRequiredService<Microsoft.Extensions.Options.IOptionsMonitor<GatewayOptions>>().CurrentValue;
        var stateSettings = current.State.ToSettings();
        var backedUp = stateSettings.Housekeeping.BackupDirectoryIn(dataDirectory) is not null;
        return new DbDataKit.Recovery.RecoverySources
        {
            Service = DbDataKit.Hosting.Startup.SuiteServices.Gateway.Program["dbdatakit-".Length..],
            Product = DbDataKit.Hosting.Startup.SuiteServices.Gateway.Program,
            Version = GatewayHost.Version,
            InstanceId = instanceId,
            DataFolder = hostDirectory,
            Volume = dataDirectory,
            SettingsFile = serverYaml,
            Listen = [.. current.Management.Listen],
            Certificates = holder.Management is { Options.Path: { } managementPath } ? [new("its management certificate", managementPath, () => holder.Current)] : [],
            State = stateSettings,
            StateFrom = $"file {serverYaml}",
            BackupBase = dataDirectory,
            Backup = app.Services.GetService<DbDataKit.Recovery.ServerBackup>() is { } backup ? backup.Plan : null,
            StateDatabase = state,
            RunsService = DbDataGateway.Server.State.GatewayState.ServiceId,
            Modules = [.. DbDataGateway.Server.State.GatewayState.Modules.Select(m => m.Name)],
            Store = _ => Task.FromResult<DbDataKit.Secrets.Store.ISecretAdmin?>(Secrets.SecretsRuntime.OpenStore(options, dataDirectory)),
            SecretKeys =
            [
                (DbDataKit.Recovery.RecoveryKeys.GroupKey, "the key of its group", DbDataGateway.Server.State.GroupSessionKey.Secret),
                (DbDataKit.Recovery.RecoveryKeys.SuiteAuthority, "the key of its suite certificate", DbDataKit.Trust.SecretStoreSuiteKeys.Name.ToString()),
            ],
            MoreKeys = _ => Task.FromResult<IReadOnlyList<DbDataKit.Recovery.RecoveryKey>>(
            [
                new(DbDataKit.Recovery.RecoveryKeys.GatewayMaskKey, "the mask key", "the group's state", "encrypted with the group's key", Covered: backedUp),
                .. holder.Management is not null
                    ? new[] { new DbDataKit.Recovery.RecoveryKey(DbDataKit.Recovery.RecoveryKeys.IdentityHomeSigningKeys, "its identity home's signing keys", "the group's state", "encrypted with the group's key", Covered: backedUp) }
                    : [],
                new(DbDataKit.Recovery.RecoveryKeys.ServiceCertificate, "its certificate for the names of its host-name list", Path.Combine(dataDirectory, Tls.PublicCertificates.SelfSignedFileName), "a PFX whose password is in the service's own store",
                    Note: "made for the names of its host-name list; a certificate an administrator gives is the administrator's to renew"),
            ]),
            Configuration = () =>
            [
                DbDataKit.Recovery.RecoveryConfigCopy.Of(new LocalConfigCopy(configDirectory, [""]), "its copy of its configuration folder in the central repository: server.yaml, the data sources and the other files it reads", [configDirectory]),
                new(DbDataKit.Recovery.RecoveryConfigKinds.StateSettings, "its group's settings", ["the group's state"], Note: "published data sources, semantic models, apps and views"),
            ],
            HostEndpoint = Environment.GetEnvironmentVariable(DbDataKit.Secrets.Store.HostApiProtocol.VariableName),
        };
    }

    public static GatewayManagement? Map(WebApplication app, GatewayOptions options, string dataDirectory, GatewayOwnCertificate holder, IConfigurationRoot configuration)
    {
        if (!options.Management.Enabled) return null;

        // the settings are in the data folder; dataDirectory is the volume, where the working files are
        var hostDirectory = Hosting.GatewayHost.ResolveHostDirectory(options);
        var serverYaml = GatewayConfigFile.PathIn(hostDirectory);
        // the group keeps its instance id in its state; the console's tokens are checked by the key the policy carries
        var state = app.Services.GetRequiredService<DbDataKit.State.StateDatabase>();
        var instanceId = GroupIdentity.InstanceId(state, serverYaml, "gateway", "dbdatakit-gateway pair");
        var trust = app.Services.GetRequiredService<SuiteTrustService>().Folder;
        var clients = new PolicyConsoles(trust);
        var configDirectory = GatewayConfigFile.DirectoryIn(hostDirectory);
        var provider = configuration.Providers.OfType<GatewayConfigDirectoryProvider>().Single();
        // The folder is this Gateway's local copy of its configuration folder in the console's configuration repository: it runs from the files there while the console is down, and
        // records the changes it makes itself for the console to take into the central repository.
        // Design: DbDataKit/README.md#the-servers-configuration
        var copy = app.Services.GetRequiredService<LocalConfigCopy>();
        // The console calls a group at one instance's address: that instance keeps the configuration folder it is sent in the group's state, and every instance follows
        // it there, keeping its own listen addresses in server.yaml.
        var groupSettings = new GroupSettings(state);
        GatewayManagement? checks = null;
        var groupCopy = new GroupConfigCopy(copy, groupSettings.Get, groupSettings.Put, $"{Environment.MachineName} {configDirectory}",
            check: files => checks?.CheckPart(files), adjust: (path, text) => checks?.KeepOwnAddresses(path, text) ?? text, applied: provider.ReloadNow);
        // the data sources need the management object's validation, and it needs them to route to: made in two steps
        GatewayDataSources? dataSources = null;
        // while in maintenance the instance's own row in the state stops being refreshed, so a move's comparison against the source sees no change in it (plan 29b C06)
        var maintenance = new MaintenanceGate(onEnter: _ => app.Services.GetRequiredService<DbDataGateway.Server.State.ServingInstanceLease>().Pause(), onLeave: () => app.Services.GetRequiredService<DbDataGateway.Server.State.ServingInstanceLease>().Resume());
        var management = new GatewayManagement(configuration, configDirectory, instanceId, GatewayHost.Version);
        // one for every kind of change, in the state every instance of a group shares (plan 20 O02)
        var audit = app.Services.GetRequiredService<DbDataKit.State.Api.StateAuditLog>();
        var adoptions = new DataSourceAdoptions(configDirectory);
        // what one client owns, an administrator may hand to another (the group's hand-overs): every owner check below reads the owner through it
        var handovers = new DbDataKit.State.Api.OwnerHandovers(new GroupSettings(state));
        Func<string?, string?> ownerNow = handovers.Resolve;
        dataSources = new GatewayDataSources(configDirectory, management, provider.ReloadNow, () => app.Services.GetRequiredService<DataSourceCatalog>(), audit, copy, published: app.Services.GetRequiredService<Serving.PublishedDataSources>(), adoptions: adoptions, findClient: clients.Find,
            servingCatalog: () => app.Services.GetRequiredService<DbDataKit.Serving.IServingServices>().Catalog,
            // plan 30 PB02: the bindings of the data sources' secret slots, and whether the Gateway holds a secret a slot is bound to (resolved here, never returned)
            registry: new DbDataKit.State.DefinitionPublisher(state, Serving.ServingKinds.All, targetType: Serving.ServingKinds.TargetType),
            secretHeld: reference =>
            {
                try { return app.Services.GetRequiredService<Secrets.SecretsRuntime>().ResolveSecret("Gateway:DataSources:SecretSlot", reference) is { Length: > 0 }; }
                catch (Secrets.SecretConfigurationException) { return false; }
            }, ownerNow: ownerNow,
            // where a data source goes: read from its connection string into `address:` when it is written, and refused there when the outbound list leaves it out
            outbound: app.Services.GetRequiredService<GatewayOutboundParts>(),
            reveal: reference =>
            {
                try { return app.Services.GetRequiredService<Secrets.SecretsRuntime>().ResolveSecret("Gateway:DataSources:ConnectionString", reference); }
                catch (Secrets.SecretConfigurationException) { return null; }   // recovery: a secret the Gateway cannot read now leaves the address as the file says
            });
        // the semantic models' route, which the shared publish API's hook for the kind also uses (plan 30 PB02)
        var semanticModels = new GatewaySemanticModels(app.Services.GetRequiredService<Serving.PublishedSemanticModels>(), app.Services.GetRequiredService<DbDataKit.Serving.Semantic.SemanticModels>(),
            () => app.Services.GetRequiredService<Microsoft.Extensions.Options.IOptionsMonitor<GatewayOptions>>().CurrentValue, configDirectory, () => app.Services.GetRequiredService<DataSourceCatalog>(), audit, adoptions: adoptions, ruled: () => app.Services.GetRequiredService<Serving.RuledTables>(), ownerNow: ownerNow);
        // the entity models' route, which the shared publish API's hook for the kind also uses (plan 30 PB02)
        var entityModels = new GatewayEntityModels(app.Services.GetRequiredService<Serving.PublishedEntityModels>(),
                () => app.Services.GetRequiredService<Microsoft.Extensions.Options.IOptionsMonitor<GatewayOptions>>().CurrentValue,
                dataSource =>
                {
                    // who made a data source: its file in this instance's configuration, else the group's published one (O04b)
                    var file = Path.Combine(configDirectory, "connections", dataSource + ".yaml");
                    var text = File.Exists(file) ? File.ReadAllText(file) : app.Services.GetRequiredService<Serving.PublishedDataSources>().Text(dataSource);
                    return text is null ? null : ownerNow(DbDataKit.Connections.ConnectionDefinitionLoader.LoadDatabaseConnection(text, dataSource + ".yaml").Definition?.ManagedBy);
                }, audit, adoptions: adoptions, ruled: () => app.Services.GetRequiredService<Serving.RuledTables>(), ownerNow: ownerNow);
        app.Lifetime.ApplicationStopped.Register(() => { semanticModels.Dispose(); entityModels.Dispose(); });
        var identities = new GatewayIdentities(configDirectory, management, provider.ReloadNow, () => app.Services.GetRequiredService<Microsoft.Extensions.Options.IOptionsMonitor<GatewayOptions>>().CurrentValue, audit, copy);
        var activity = new GatewayActivity(app.Services.GetRequiredService<SessionStore>(), app.Services.GetRequiredService<ActiveQueries>(), app.Services.GetRequiredService<QueryLimits>(),
            app.Services.GetRequiredService<LoginThrottle>(), () => app.Services.GetRequiredService<Microsoft.Extensions.Options.IOptionsMonitor<GatewayOptions>>().CurrentValue, audit,
            app.Services.GetRequiredService<DbDataKit.Monitoring.INotificationFeed>(), app.Services.GetRequiredService<DbDataKit.Failures.IFailureDetails>(), instanceId, GatewayHost.Version,
            hostNames: () => app.Services.GetRequiredService<GatewayHostNames>().Current());
        var certificate = new GatewayCertificate(holder, trust, app.Services.GetRequiredService<DbDataKit.Failures.IFailureDetails>());
        // the state endpoints and the maintenance mode (plan 29b, C05). The Gateway has no loop that claims work (its serving is requests), so the gate has no hook: refusing requests is all it stops.
        var stateApi = DisposedWhenStopped(app, new StateManagement(new StateManagementOptions(
            "dbdatakit-gateway", DbDataGateway.Server.Hosting.Cli.Program, "the gateway",
            () =>
            {
                try
                {
                    return new DbDataKit.State.Cli.StateTarget(options.State.ToSettings(), DbDataGateway.Server.State.GatewayState.PathIn(dataDirectory),
                        () => new DbDataKit.Secrets.SecretResolverChain(SecretsRuntime.CreateProviders(options, SecretsRuntime.OpenStore(options))),
                        GatewayConfigFile.PathIn(hostDirectory), GatewayStateConfig.Resolve(configuration).Sources);
                }
                catch (GatewayConfigException ex) { throw new InvalidOperationException(ex.Message, ex); }
            },
            DbDataGateway.Server.State.GatewayState.Modules, DbDataGateway.Server.State.GatewayState.ScopeOf(), maintenance,
            DbDataKit.State.Api.StateAuditLog.Maintenance(app.Services.GetRequiredService<DbDataKit.State.StateDatabase>(), DbDataGateway.Server.State.GatewayState.ServiceId),
            instanceId, GatewayHost.Version, app.Services.GetRequiredService<DbDataGateway.Server.State.ServingInstanceLease>(), Move: true,
            SecretSamples: DbDataGateway.Server.State.GatewayStateSecrets.For(() => options))));
        // the result cache's calls (plan 24a UC13, UC16); a change a producer reports is mapped to what this Gateway serves by its lineage graph
        var servingCache = app.Services.GetRequiredService<DbDataGateway.Server.Serving.GatewayCache>();
        var cacheApi = new GatewayCacheManagement(servingCache, () => management.BuildLineage(), instanceId, audit, app.Services.GetService<DbDataGateway.Server.State.ServingCacheEpochStore>(), access: app.Services.GetRequiredService<Serving.GatewayAccess>());
        servingCache.Resolve = cacheApi.Resolve;
        var serverSettings = new GatewayServerSettings(configDirectory, management, provider.ReloadNow, audit, copy);
        // the identity home this gateway serves: its screens' calls and the console's agents run its operations
        var identityAdmin = GatewayModules.Has(options, GatewayModules.Identity)
            ? new DbDataKit.Identity.IdentityAdminApi(app.Services.GetRequiredService<DbDataKit.State.StateDatabase>(), GatewayIdentityModule.PublicUrlOf(options, app.Services.GetRequiredService<GatewayHostNames>()).AbsoluteUri, new DbDataKit.Identity.AccessTokenPolicy(options.Identity.AccessTokenMaxDays))
            : null;
        // a data source that names a Kerberos account signs this process in as it
        var kerberosAccounts = app.Services.GetRequiredService<GatewayKerberosAccounts>();
        DbDataKit.Kerberos.KerberosProcessAccount.Current.Configure(kerberosAccounts.ProcessSource());
        // the group's outbound list: shown, checked and stored by the same operations whether the Settings page or an agent asks
        var outboundOperations = GatewayOutbound.Operations(app.Services.GetRequiredService<GatewayOutboundParts>(), () => app.Services.GetRequiredService<IHttpContextAccessor>().HttpContext?.ManagementTokenOrNull(),
            list => GatewayOutbound.Problems(app.Services.GetRequiredService<Microsoft.Extensions.Options.IOptionsMonitor<GatewayOptions>>().CurrentValue, app.Services.GetRequiredService<Secrets.SecretsRuntime>(), list, compare: false),
            app.Services.GetService<DbDataKit.Web.Trust.OutboundConnectionChecks>());
        GatewayAccessManagement accessKeys;
        GatewayExportManagement export;
        management = new GatewayManagement(configuration, configDirectory, instanceId, GatewayHost.Version, dataSources, identities, activity, certificate,
            new GatewaySecrets(app.Services.GetRequiredService<GroupSecretStore>() is { Enabled: true } group ? group : SecretsRuntime.OpenStore(options), audit, references: dataSources.References),
            semanticModels,
            identityAdmin: identityAdmin,
            // where a console reaches this home: the issuer people are sent to, the port the home answers on in this instance, and the certificate it presents there
            identityHome: identityAdmin is null ? null : (Func<System.Text.Json.Nodes.JsonObject>)(() =>
            {
                var current = app.Services.GetRequiredService<Microsoft.Extensions.Options.IOptionsMonitor<GatewayOptions>>().CurrentValue;
                return new System.Text.Json.Nodes.JsonObject
                {
                    ["issuer"] = GatewayIdentityModule.PublicUrlOf(current, app.Services.GetRequiredService<GatewayHostNames>()).AbsoluteUri,
                    ["port"] = GatewayListeners.PortOf(current.Identity.Listen, current),
                    ["certificate_fingerprint"] = holder.Current is { } own ? DbDataKit.Hosting.Certificates.CertificateFingerprint.Of(own) : null,
                };
            }),
            stateApi: stateApi,
            views: new GatewayViewsManagement(app.Services.GetRequiredService<Serving.GatewayViewsPublishing>(), GatewayModules.Has(options, GatewayModules.Views) ? app.Services.GetRequiredService<Serving.GatewayViews>() : null, audit),
            userQueries: new GatewayUserQueries(app.Services.GetRequiredService<DbDataGateway.Server.State.SavedQueryStore>(), app.Services.GetRequiredService<DbDataKit.Serving.Semantic.SemanticModels>(),
                GatewayModules.Has(options, GatewayModules.Views) ? app.Services.GetRequiredService<Serving.GatewayViews>() : null, audit),
            semanticRuns: new GatewaySemanticRuns(app.Services.GetRequiredService<DbDataGateway.Server.State.SemanticRunStore>(), app.Services.GetRequiredService<DbDataKit.Serving.Semantic.SemanticModels>(),
                app.Services.GetRequiredService<Serving.PublishedSemanticModels>(), app.Services.GetRequiredService<Serving.GatewayServing>(), app.Services.GetRequiredService<DbDataKit.Serving.IServingServices>(),
                GatewayModules.Has(options, GatewayModules.Views) ? app.Services.GetRequiredService<Serving.GatewayViews>() : null, audit),
            lineage: new GatewayLineage(() => app.Services.GetRequiredService<Microsoft.Extensions.Options.IOptionsMonitor<GatewayOptions>>().CurrentValue,
                () => app.Services.GetRequiredService<DbDataKit.Serving.Semantic.SemanticModels>().All,
                () => app.Services.GetRequiredService<Serving.PublishedEntityModels>().All,
                () =>
                {
                    // the pages published to the group read what they depend on; an app instance reads the Store models it is bound to
                    var definitions = new DbDataKit.State.DefinitionStore(state);
                    // every channel, not production's alone: a reader in any of them shows in the graph
                    var instances = new DbDataKit.Apps.AppInstanceStore(definitions, ReleaseChannels(app));
                    return [.. DbDataKit.Views.ViewDefinitions.Kinds.SelectMany(kind => definitions.ChannelsOfKind(kind).SelectMany(channel => definitions.CurrentOfKind(kind, channel).Select(v => new GatewayConsumer(kind, v.Name, v.DependsOn, channel)))),
                        .. instances.List().Select(i => instances.Resolve(i.Name)?.Instance ?? i).Select(i => new GatewayConsumer(GatewayLineageGraph.AppConsumerKind, i.Name, [.. i.Bindings.Keys.Select(model => "entity-model:" + model)], i.Channel))];
                },
                (name, text) => app.Services.GetRequiredService<Secrets.SecretsRuntime>().ResolveConnectionString($"Gateway:DataSources:{name}:ConnectionString", text, app.Services.GetRequiredService<Microsoft.Extensions.Options.IOptionsMonitor<GatewayOptions>>().CurrentValue.DataSources[name].Provider),
                app.Services.GetRequiredService<DbDataGateway.Server.State.TableReadRecorder>(), app.Services.GetRequiredService<DbDataGateway.Server.State.TableReadStore>(), instanceId,
                () => GatewayDefinitionNodes.Files(state)),
            audit: audit,
            outbound: new GatewayOutboundManagement(outboundOperations, audit),
            connectionCopies: new GatewayConnectionCopies(GatewayConnectionCopies.In(state),
                app.Services.GetRequiredService<Secrets.SecretsRuntime>().ResolverWith(GatewayConnectionCopies.Vaults(GatewayConnectionCopies.In(state))),
                app.Services.GetRequiredService<GatewayOutboundParts>().Gate.IsAllowed, audit),
            cache: cacheApi,
            accessKeys: accessKeys = new GatewayAccessManagement(app.Services.GetRequiredService<DbDataGateway.Server.State.GroupMaskKey>(), servingCache, audit, inspector: new Serving.GatewayAccessInspector(
                app.Services.GetRequiredService<Serving.GatewayAccess>(), () => app.Services.GetRequiredService<DbDataKit.Serving.Semantic.SemanticModels>(), app.Services.GetRequiredService<Serving.PublishedEntityModels>(), state,
                app.Services.GetRequiredService<Secrets.SecretsRuntime>(), () => app.Services.GetRequiredService<Microsoft.Extensions.Options.IOptionsMonitor<GatewayOptions>>().CurrentValue)),
            groupKey: new GatewayGroupKeyManagement(() => app.Services.GetRequiredService<DbDataGateway.Server.State.GroupSessionKey>().Key, audit),
            definitions: new GatewayDefinitionsManagement(state, copy, audit, handovers: handovers, isClient: id => clients.Find(id) is not null, publishers: new DbDataKit.State.Api.PolicyPublisherKeys(trust), hooks: GatewayDefinitionsManagement.HooksOf(copy, semanticModels, app.Services.GetRequiredService<Serving.PublishedSemanticModels>(), dataSources, entityModels)),
            serverSettings: serverSettings,
            export: export = new GatewayExportManagement(new Export.ExportInstaller(Export.ExportInstaller.DefaultFetcher(), dataDirectory, GatewayHost.Version),
                () => app.Services.GetRequiredService<Microsoft.Extensions.Options.IOptionsMonitor<GatewayOptions>>().CurrentValue, dataDirectory, serverSettings, audit),
            entityModels: entityModels,
            apps: DisposedWhenStopped(app, new GatewayApps(DbDataGateway.Server.Serving.ServingKinds.StoreOf(state), () => HomeApprovers.Open(state, app.Services.GetRequiredService<Microsoft.Extensions.Options.IOptionsMonitor<GatewayOptions>>().CurrentValue), audit,
                appsAddress: () => { var current = app.Services.GetRequiredService<Microsoft.Extensions.Options.IOptionsMonitor<GatewayOptions>>().CurrentValue; return GatewayModules.Has(current, GatewayModules.Apps) ? GatewayAppsModule.PublicUrlOf(current, app.Services.GetRequiredService<GatewayHostNames>()) : null; },
                instanceSaved: name => AppClient(app, state, name, remove: false), instanceRemoved: name => AppClient(app, state, name, remove: true),
                hostBindings: () => app.Services.GetRequiredService<Serving.GatewayHostBindings>().Current(),
                releaseChannels: () => ReleaseChannels(app))),
            hostNames: new GatewayHostNamesManagement(app.Services.GetRequiredService<PublicCertificates>(), holder,
                () => app.Services.GetRequiredService<Microsoft.Extensions.Options.IOptionsMonitor<GatewayOptions>>().CurrentValue, audit,
                hostBindings: () => app.Services.GetRequiredService<Serving.GatewayHostBindings>().Current()),
            hostBindings: new GatewayHostBindingsManagement(app.Services.GetRequiredService<Serving.GatewayHostBindings>(), () => app.Services.GetRequiredService<GatewayHostNames>().Current(),
                name => new DbDataKit.Apps.AppInstanceStore(DbDataGateway.Server.Serving.ServingKinds.StoreOf(state), ReleaseChannels(app)).BindingProblem(name), audit,
                changed: instances => { foreach (var instance in instances) AppClient(app, state, instance, remove: false); },
                elsewhere: () =>
                {
                    var current = app.Services.GetRequiredService<Microsoft.Extensions.Options.IOptionsMonitor<GatewayOptions>>().CurrentValue;
                    return !GatewayModules.Has(current, GatewayModules.Apps) || string.IsNullOrWhiteSpace(current.Apps.Home.Authority) ? null
                        : new SignInElsewhere(current.Apps.Home.Authority.TrimEnd('/'), current.Apps.Home.ClientId!, GatewayAppsModule.PublicUrlOf(current, app.Services.GetRequiredService<GatewayHostNames>()),
                            GatewayAppsModule.HomeOutsideGroup(current, app.Services.GetRequiredService<GatewayHostNames>().Current()) is not null);
                }),
            kerberos: kerberosAccounts,
            copy: copy, reload: provider.ReloadNow, group: groupCopy)
        {
            ModelMoves = new GatewayModelMoves(state, new DbDataKit.Views.UserViewStore(state), app.Services.GetRequiredService<DbDataGateway.Server.State.SavedQueryStore>(), instanceId, audit),
        };
        checks = management;
        var followLog = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("DbDataGateway.Configuration");
        string? lastProblem = null;
        // started once the host listens, so a host that fails to start leaves no timer behind; a look already under way when the host stops ends
        // without logging, since the loggers are being disposed
        var stopping = app.Lifetime.ApplicationStopping;
        app.Lifetime.ApplicationStarted.Register(() =>
        {
            var follower = new Timer([DbDataKit.Failures.FailureEdge("each look at the group's configuration")] (_) =>
            {
                if (stopping.IsCancellationRequested) return;
                try
                {
                    // logged once when it changes, not on every look
                    var why = groupCopy.Follow();
                    if (why is not null && why != lastProblem && !stopping.IsCancellationRequested) followLog.LogWarning("This instance does not hold its group's configuration: {Why}", why);
                    lastProblem = why;
                }
                catch (Exception ex) when (!stopping.IsCancellationRequested) { DbDataKit.Failures.FailureLog.Fail(followLog, ex, "following the group's configuration", level: Microsoft.Extensions.Logging.LogLevel.Warning); }
            }, null, TimeSpan.FromSeconds(3), GroupConfigCopy.Interval);
            stopping.Register(() => follower.Dispose());
        });
        // a token one instance of a group accepted is refused by every other (plan 20 O02b): the used ids are in the state they share
        var used = new DbDataKit.State.IdentityOneTimeValues(app.Services.GetRequiredService<DbDataKit.State.StateDatabase>());
        var validator = new ConsoleTokenValidator(instanceId, clients, new StateReplayCache(used, "management:" + instanceId));
        var log = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("DbDataGateway.Management");

        app.UseManagementApiVersion();
        app.UseManagementAuthentication(validator, refused => log.LogWarning("A management call was refused ({Failure}): {Detail}", refused.Failure, refused.Detail), development: options.Development,
            suite: new SuiteAccess(trust, PeerAreas));
        // after the token check, so an administrator's call is known: everything else is refused with 503 while the server is in maintenance
        app.UseMaintenance(maintenance, context => context.ManagementTokenOrNull() is { } token && ManagementAuthorization.Authorize(token, ServerRole.Admin).Allowed);
        // the console's callback during the join step, on the management listener the join names
        app.MapJoinCallback(app.Services.GetRequiredService<PendingJoins>());
        app.MapSuiteTrust(app.Services.GetRequiredService<SuiteTrustService>());
        var joinTarget = app.Services.GetRequiredService<GatewayJoinTarget>();
        (joinTarget.State, joinTarget.InstanceId) = (state, instanceId);

        // what restoring this Gateway depends on: its folders, keys, configuration and state, for the console's restore screens
        app.MapRecoveryReport(() => RecoverySources(app, options, hostDirectory, dataDirectory, serverYaml, configDirectory, instanceId, holder, state));
        // the server upgrades itself when the console says so (plan 24a UC09); its own route wins over the catch-all below
        DbDataKit.Upgrade.UpgradeSetup.MapUpgrade(app, DbDataKit.Hosting.Startup.SuiteServices.Gateway.Program, GatewayHost.Version, DbDataKit.Hosting.Startup.SuiteServices.Gateway.WindowsName, GatewayListeners.Parsed(options.Management.Listen).FirstOrDefault()?.Port ?? 0, audit);
        // the shared publish API's uploads (plan 30 PB02): streamed, so they are not the JSON calls below
        var definitionsApi = new DbDataGateway.Server.Management.GatewayDefinitionsManagement(state, copy, audit);
        app.MapMethods($"{GatewayManagement.Prefix}/artifacts/{{sha256}}", ["HEAD", "GET", "PUT"], async (string sha256, HttpContext context) =>
        {
            var caller = new ManagementCaller(context.ManagementToken());
            if (context.Request.Method == "GET")
                return caller.Holds(ServerRole.Viewer) || caller.Holds(ServerRole.Publisher) ? (definitionsApi.OpenArtifact(sha256) is { } stream ? Results.Stream(stream, "application/octet-stream") : Results.NotFound()) : Results.StatusCode(StatusCodes.Status403Forbidden);
            if (context.Request.Method == "HEAD")
                return caller.Holds(ServerRole.Viewer) || caller.Holds(ServerRole.Publisher) ? (definitionsApi.HasArtifact(sha256) ? Results.Ok() : Results.NotFound()) : Results.StatusCode(StatusCodes.Status403Forbidden);
            var result = await definitionsApi.StoreArtifactAsync(sha256, context.Request.Body, context.Request.ContentType, caller, context.RequestAborted);
            return Results.Json(result.Body, statusCode: result.Status);
        });
        // the group's master data for the console's screens (plan 33 SC24): the store module's paths under /api/v1/store/models, as the person the token names, with the module's own rules; a write clears what this Gateway caches of it
        if (GatewayModules.Has(options, GatewayModules.Store))
            app.MapMethods($"{GatewayStoreManagement.Prefix}/{{**rest}}", ["GET", "POST", "DELETE"], async (HttpContext context) =>
            {
                var sp = app.Services;
                var api = Hosting.GatewayStoreModule.ApiOf(sp.GetRequiredService<Microsoft.Extensions.Options.IOptionsMonitor<GatewayOptions>>(), sp.GetRequiredService<DbDataKit.State.StateDatabase>(), sp.GetRequiredService<DbDataGateway.Server.Secrets.SecretsRuntime>(),
                    sp.GetRequiredService<Serving.PublishedEntityModels>(), sp.GetService<Serving.GatewayCache>());
                var body = await GatewayStoreManagement.BodyAsync(context.Request.Body, context.Request.Method, context.RequestAborted);
                var result = await GatewayStoreManagement.HandleAsync(api, context.ManagementToken(), context.Request.Method, context.Request.Path.Value! + context.Request.QueryString, body, context.RequestAborted);
                return Results.Json(result.Body, statusCode: result.Status);
            });
        // the approvals of the mcp module, for the console's inbox (plan 27a AG33): the person the token names answers, with the module's own rules
        if (GatewayModules.Has(options, GatewayModules.Mcp))
            app.MapMethods($"{GatewayMcpManagement.Prefix}/{{**rest}}", ["GET", "POST"], async (HttpContext context) =>
            {
                using var reader = new StreamReader(context.Request.Body, Encoding.UTF8);
                var body = context.Request.Method == "POST" ? await reader.ReadToEndAsync(context.RequestAborted) : null;
                var result = await GatewayMcpManagement.HandleAsync(app.Services.GetRequiredService<Serving.McpServices>().Approvals, context.ManagementToken(), context.Request.Method, context.Request.Path.Value! + context.Request.QueryString, body, context.RequestAborted);
                return Results.Json(result.Body, statusCode: result.Status);
            });
        // the Gateway's own operations, its administrators' (its data sources) and those of the identity home it serves, which the console offers to agents on its MCP endpoint: run here as the
        // person the console's token names, with their roles on this server, and recorded in the audit; the mcp module offers only the Gateway's own operations to the Gateway's end users' agents
        var http = app.Services.GetRequiredService<IHttpContextAccessor>();
        var adminOperations = GatewayAdminOperations.FromToken(dataSources, () => http.HttpContext?.ManagementTokenOrNull());
        var publishOperations = GatewayPublishOperations.FromToken(management, () => http.HttpContext?.ManagementTokenOrNull());
        // the detail of a failure by its id (the driver's message, the stack): the operation failure show, and its route for the screens
        var failureOperations = new DbDataKit.Web.FailureOperations(app.Services.GetRequiredService<DbDataKit.Failures.IFailureDetails>());
        var operationPipeline = new DbDataKit.Operations.OperationPipeline(new DbDataKit.Operations.OperationPipelineOptions { Audit = new ServerOperationAudit(audit, http), Results = [Serving.ChangeRequestDecisionStage.Instance] });
        Func<ManagementCaller> callerOfRequest = () => http.HttpContext?.ManagementTokenOrNull() is { } held ? new ManagementCaller(held) : throw new DbDataKit.Operations.OperationFailedException("The call carries no token of this Gateway.");
        var accessOperations = new GatewayAccessOperations(accessKeys, callerOfRequest);
        var exportOperations = new GatewayExportOperations(export, callerOfRequest);
        app.MapServerOperations(new DbDataKit.Operations.OperationCatalog([.. GatewayMcpManagement.Operations(app.Services, () => http.HttpContext?.ManagementTokenOrNull()).All, .. adminOperations.All, .. outboundOperations.All, .. publishOperations.All, .. accessOperations.All, .. exportOperations.All, .. identityAdmin?.Operations.All ?? [], .. failureOperations.All]),
            operationPipeline);
        failureOperations.MapFailureRoute(app, operationPipeline, ServerOperations.CallerOf);
        app.MapMethods($"{GatewayManagement.Prefix}/{{**rest}}", ["GET", "POST", "PUT", "DELETE"], async (HttpContext context) =>
        {
            var caller = new ManagementCaller(context.ManagementToken());
            using var reader = new StreamReader(context.Request.Body, Encoding.UTF8);
            var body = context.Request.Method is "POST" or "PUT" ? await reader.ReadToEndAsync(context.RequestAborted) : null;
            var result = await management.HandleAsync(context.Request.Method, context.Request.Path.Value! + context.Request.QueryString, body, caller, context.RequestAborted);
            return result.Status == StatusCodes.Status204NoContent ? Results.NoContent() : Results.Json(result.Body, statusCode: result.Status);
        });

        if (options.Management.LocalChannel)
        {
            var channel = new LocalChannelServer(new LocalChannelOptions("dbdatakit-gateway") { Directory = string.IsNullOrWhiteSpace(options.Management.LocalChannelDirectory) ? null : options.Management.LocalChannelDirectory }, (request, ct) => HandleLocalAsync(management, request, ct));
            channel.Start();
            app.Lifetime.ApplicationStopping.Register(() => channel.DisposeAsync().AsTask().GetAwaiter().GetResult());
            log.LogInformation("The local channel is {Endpoint}.", channel.Endpoint);
        }
        return management;
    }

    /// <summary>A local-channel message is <c>{"method":"GET","path":"/api/v1/config","body":"..."}</c>; the answer is <c>{"status":200,"body":{...}}</c>. The operating system decided who could connect, so the caller holds every role.</summary>
    // the identity home's client of an app instance follows the instance (plan 26 AP19); a failure here never fails the save: the apps module makes the missing ones when it starts
    /// <summary><paramref name="value"/>, disposed once the application has stopped (its requests are over by then).</summary>
    private static T DisposedWhenStopped<T>(WebApplication app, T value) where T : IDisposable
    {
        app.Lifetime.ApplicationStopped.Register(value.Dispose);
        return value;
    }

    private static void AppClient(WebApplication app, DbDataKit.State.StateDatabase state, string instance, bool remove)
    {
        try
        {
            var current = app.Services.GetRequiredService<Microsoft.Extensions.Options.IOptionsMonitor<GatewayOptions>>().CurrentValue;
            if (!GatewayModules.Has(current, GatewayModules.Apps)) return;
            var clients = new DbDataKit.Identity.OidcClients(state);
            if (remove) Serving.AppInstanceClients.Remove(clients, instance);
            else if (new DbDataKit.Apps.AppInstanceStore(DbDataGateway.Server.Serving.ServingKinds.StoreOf(state), ReleaseChannels(app)) is var store && store.Get(instance) is not null)
                Serving.AppInstanceClients.SyncRedirects(clients, instance, app.Services.GetRequiredService<Serving.GatewayHostBindings>().Served().NamesOf, GatewayAppsModule.PublicUrlOf(current, app.Services.GetRequiredService<GatewayHostNames>()),
                    current.Apps.Home.ClientId, [.. store.List().Select(i => i.Name)]);
            else Serving.AppInstanceClients.Ensure(clients, instance, Serving.AppInstanceClients.CallbackOf(GatewayAppsModule.PublicUrlOf(current, app.Services.GetRequiredService<GatewayHostNames>())));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // recovery: the instance is saved; its OpenID client follows at its next change
            app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("DbDataGateway.Management").LogWarning(ex, "The OpenID client of the app instance {Instance} could not be {Change}.", instance, remove ? "removed" : "registered");
        }
    }

    internal static async Task<byte[]> HandleLocalAsync(GatewayManagement management, byte[] request, CancellationToken cancellationToken)
    {
        try
        {
            var message = JsonNode.Parse(request)?.AsObject();
            var result = await management.HandleAsync((string?)message?["method"] ?? "GET", (string?)message?["path"] ?? "", (string?)message?["body"], ManagementCaller.Local(Environment.UserName), cancellationToken);
            return JsonSerializer.SerializeToUtf8Bytes(new JsonObject { ["status"] = result.Status, ["body"] = result.Body });
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return JsonSerializer.SerializeToUtf8Bytes(new JsonObject { ["status"] = 400, ["body"] = new JsonObject { ["error"] = "The message is not a JSON object with a method and a path." } });
        }
    }
}

/// <summary>What the management API made the join step with: the state and the instance id; empty while the management API is off.</summary>
public sealed class GatewayJoinTarget
{
    public DbDataKit.State.StateDatabase? State { get; set; }

    public string? InstanceId { get; set; }
}
