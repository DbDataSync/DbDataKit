using DbDataKit.State.Api;
using DbDataKit.Identity;
using System.Net;
using System.Reflection;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json.Serialization;
using DbDataKit.Hosting;
using Microsoft.AspNetCore.DataProtection;
using DbDataKit.Hosting.Certificates;
using DbDataKit.Secrets.Store;
using DbDataKit.State;
using DbDataKit.Web.Auth;
using DbDataKit.Web.Auth.Controllers;
using DbDataKit.Web.Trust;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace DbDataKit.Server;

/// <summary>
/// The dbdatakit console host: Kestrel over HTTPS serving the console's web app and the API behind it, with the shared sign-in (<see cref="SessionAuthRegistration"/>).
/// People sign in through the identity home of the first Gateway that joined the console; the console's own accounts are its break-glass administrators, kept in its own
/// state database, and the first of them is made by redeeming the invitation the console writes to <c>FIRST-RUN.txt</c> when it first starts.
/// </summary>
public static class ConsoleHost
{
    public static readonly AuthProduct Auth = new("DbDataKit", "dbdatakit-console user invite", "dbdatakit-console setup link");

    public static string Version { get; } =
        (typeof(ConsoleHost).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0").Split('+')[0];

    /// <summary>
    /// The console's certificate, made when there is none. It is never renewed here, even when it is due: the console renews it itself while it runs
    /// (<see cref="ConsoleCertificateRenewal"/>), after it has told each server its next one, so a command line never replaces it under the servers.
    /// </summary>
    public static X509Certificate2 Certificate(string directory) => DirectoryCertificate.Load(ConsoleSettings.VolumeOf(directory), () => ConsoleSecrets.Open(directory), renewWhenDue: false);

    /// <param name="webRoot">The built web app; the folder <c>wwwroot</c> beside the program when null. Without it the host serves the API and a page that says the app is not installed.</param>
    public static WebApplication Build(ConsoleSettings settings, X509Certificate2 certificate, Action<string> log, string? webRoot = null, Action<IServiceCollection>? configure = null)
    {
        if (settings.Listen.Scheme != Uri.UriSchemeHttps) throw new ArgumentException("The console listens on HTTPS only.", nameof(settings));
        webRoot ??= Path.Combine(AppContext.BaseDirectory, "wwwroot");

        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.Logging.AddProvider(new LineLoggerProvider(log));
        // service and systemd modes, draining on stop, /health and /version: the host every DbData server shares
        builder.UseDbDataHost(host =>
        {
            host.Product = ConsoleSettings.Product;
            if (settings.SkipFolderPermissionsCheck) host.Loosened.Add(DbDataKit.Hosting.Startup.FolderPermissions.Setting);
            host.Telemetry = DbDataKit.Telemetry.TelemetrySettings.Load(settings.SettingsPath);   // the telemetry: section; off unless it says enabled (plan 22a GP28)
            host.Version = Version;
        });
        if (settings.AnnounceListen is { } announce && (announce.Scheme != Uri.UriSchemeHttp || (settings.ListenAll.Count > 0 ? settings.ListenAll : [settings.Listen]).Any(l => l.Port == announce.Port)))
            throw new ArgumentException("The announce address is a plain http address on a port of its own.", nameof(settings));
        // the certificate it presents, renewed in place by its own renewal: each handshake asks for the one served now
        var management = DirectoryCertificate.Manage(settings.Volume, () => ConsoleSecrets.Open(settings.Directory), certificate, log);
        builder.Services.AddSingleton(management);
        // the listener for members: servers and machines join, renew and fetch the policy there, over TLS with the console's suite certificate
        // Design: docs/suite-trust.md#the-consoles-listener-for-members
        var members = new ConsoleMembersListener(settings.MembersAddress);
        builder.Services.AddSingleton(members);
        builder.WebHost.ConfigureKestrel(o =>
        {
            foreach (var each in settings.ListenAll.Count > 0 ? settings.ListenAll : [settings.Listen])
                o.Listen(AddressOf(each), each.Port, listen => listen.UseHttps(management.Served));
            if (settings.AnnounceListen is { } announce) o.Listen(AddressOf(announce), announce.Port);
            o.Listen(AddressOf(members.Address), members.Address.Port, listen =>
            {
                members.Bound = listen;
                listen.UseHttps(new Microsoft.AspNetCore.Server.Kestrel.Https.TlsHandshakeCallbackOptions
                {
                    OnConnection = context => o.ApplicationServices.GetRequiredService<ConsoleSuiteTrust>().ServerOptionsAsync(context.CancellationToken),
                });
            });
        });

        // A passkey belongs to a host name; unless the configuration says otherwise it is the one people open the console at.
        var relyingParty = $"{Auth.Section}:Passkeys:RelyingPartyId";
        if (string.IsNullOrWhiteSpace(builder.Configuration[relyingParty]))
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { [relyingParty] = settings.Public.Host });

        // The framework's key ring is kept with the rest of what the console owns, so a container that is replaced does not lose it and the log does not warn about it.
        builder.Services.AddDataProtection().SetApplicationName("dbdatakit-console").PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(settings.Volume, "dataprotection")));

        builder.Services.AddControllers()
            // controller discovery starts from the entry assembly, which is not always this one (the tests): name the one that holds the sign-in controllers
            .AddApplicationPart(typeof(AuthController).Assembly)
            .AddApplicationPart(typeof(ConsoleHost).Assembly)
            .AddJsonOptions(options => options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()));
        // an install policy with an error stops the console at start, naming the file and the error; while it runs, the rule stage stops every agent's call until the file reads
        ConsoleAgents.RefuseUnreadablePolicy(settings.Volume);
        // the file an earlier release kept the delivery channels' confirmations in stops the start, naming it: a confirmation is a field of bindings.yml now
        ConsoleBindings.RefuseEarlierChoicesFile(settings.Volume);
        builder.Services.AddSingleton(_ => ConsoleState.Open(settings.Directory, settings.State));
        // the console's own state's retention and snapshot, in its process (plan 35 I1): state.housekeeping of settings.yaml. Packages run on a paired Runner, never here
        builder.Services.AddSingleton<Microsoft.Extensions.Hosting.IHostedService>(sp => new DbDataKit.State.Engines.Housekeeping.StateHousekeeping(sp.GetRequiredService<StateDatabase>(), ConsoleState.Modules, ConsoleState.Scope,
            ConsoleState.ServiceId, settings.State ?? ConsoleState.Resolve(settings.Directory).Settings, settings.Directory, sp.GetRequiredService<ILoggerFactory>().CreateLogger("DbDataKit.Server.Housekeeping")));
        builder.Services.AddSingleton(sp => new NotificationFeedStore(sp.GetRequiredService<StateDatabase>(), ConsoleState.ServiceId));
        builder.Services.AddSingleton(sp => new AuditLog(sp.GetRequiredService<StateDatabase>(), ConsoleState.ServiceId));
        builder.Services.AddSingleton<DbDataKit.Monitoring.INotificationFeed>(sp => sp.GetRequiredService<NotificationFeedStore>());
        // how long a sign-in lasts: the session: section of settings.yaml (plan 13a U22); a file that sets it out of range stops the console from starting, with a message naming the setting
        builder.Services.AddSingleton(SessionSettingsFile.Load(settings.SettingsPath));
        // how long the setup link of a new install lives: the setup: section (plan 23a FQ19, QF5)
        builder.Services.AddSingleton(SetupLinkSettingsFile.Load(settings.SettingsPath, ConsoleSetupMembers.Settings));
        // where the console's operations record a call an agent or a command made (a person's web call is the audit trail's)
        builder.Services.AddSingleton<DbDataKit.Operations.IOperationAudit, ConsoleOperationAudit>();
        // the console's one path for its operations: an agent's call meets the install policy's agent data rules and its prompting, read again on every call; registered before the sign-in's default
        builder.Services.AddSingleton(sp => new DbDataKit.Operations.OperationPipelineOptions
        {
            Audit = sp.GetRequiredService<DbDataKit.Operations.IOperationAudit>(),
            Rules = [new DbDataKit.Agents.AgentDataRuleStage(() => DbDataKit.Agents.AgentDataRules.From(sp.GetRequiredService<ConsoleAgents>().ReadPolicy(), "agent-policy.yml",
                sp.GetRequiredService<ConsoleModels>().ReadProviders().Where(p => p.Result.Ok).Select(p => p.Result.Definition!)))],
            Prompting = (operation, caller) => DbDataKit.Agents.OperationPrompting.From(sp.GetRequiredService<ConsoleAgents>().Policy(out _).Prompting)(operation, caller),
        });
        builder.Services.AddSingleton(sp => new DbDataKit.Operations.OperationPipeline(sp.GetRequiredService<DbDataKit.Operations.OperationPipelineOptions>()));
        // the operations of the servers the console manages, offered on its MCP endpoint beside its own and relayed to each server as the person
        builder.Services.AddSingleton<ConsoleServerOperations>();
        // each server's operations listed at the start and when it is paired or joins, so a definition's check knows them before any call
        builder.Services.AddHostedService<ConsoleServerOperationsListing>();
        builder.Services.AddSingleton<ConsoleMcp>();
        builder.Services.AddSessionAuth(Auth,
            sp => sp.GetRequiredService<StateDatabase>(),
            sp => PasskeyOptions.FromConfiguration(sp.GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>(), Auth, settings.Public.GetLeftPart(UriPartial.Authority), [], []));
        // the first-run link is a whole address: the one people open the console at (plan 23a FQ19)
        builder.Services.AddSingleton(new BootstrapInviteLocation(settings.Directory, settings.Public.GetLeftPart(UriPartial.Authority)));
        if (settings.Development)
            // every request without a session is the development administrator, made below; nobody redeems a first-run invitation
            builder.Services.AddSingleton<DevelopmentSignIn>();
        else
            builder.Services.AddHostedService<BootstrapInvite>();
        // the servers this console manages, and the key it signs for them with
        builder.Services.AddSingleton(_ => ConsoleSecrets.Open(settings.Directory));
        builder.Services.AddSingleton(sp => new ConsoleKeyStore(sp.GetRequiredService<EncryptedFileSecretStore>(), sp.GetRequiredService<EncryptedFileSecretStore>()));
        builder.Services.AddSingleton(_ => new InstanceRegistry(settings.InstancesPath));
        builder.Services.AddSingleton<ConsoleInstances>();
        // servers that join by a single-use token: the tokens are rows of the console's state, a joined server is pinned in instances.yaml
        builder.Services.AddSingleton(sp => new ConsoleJoins(sp.GetRequiredService<StateDatabase>(), sp.GetRequiredService<ConsoleKeyStore>(), sp.GetRequiredService<InstanceRegistry>(), sp.GetService<TimeProvider>(),
            sp.GetRequiredService<ConsoleSuiteTrust>(), sp.GetRequiredService<EncryptedFileSecretStore>(), () => members.Port));
        // machines whose host service joins their services: a machine's token, the machines that joined and the service tokens their hosts ask for
        builder.Services.AddSingleton(sp => new ConsoleHosts(sp.GetRequiredService<StateDatabase>(), sp.GetRequiredService<ConsoleJoins>(), sp.GetRequiredService<InstanceRegistry>(), sp.GetService<TimeProvider>(),
            sp.GetRequiredService<ConsoleSuiteTrust>()));
        // the suite's authority: the root, the issuing and policy keys, the certificates of the members and the policy it publishes to them
        // Design: docs/suite-trust.md#the-suites-authority
        builder.Services.AddSingleton(sp => new ConsoleSuiteTrust(sp.GetRequiredService<StateDatabase>(), sp.GetRequiredService<EncryptedFileSecretStore>(), sp.GetRequiredService<EncryptedFileSecretStore>(),
            sp.GetRequiredService<ConsoleKeyStore>(), settings.Volume, () => PairingProof.CertificateFingerprint(management.Current!),
            () => [.. new[] { settings.Public.Host, settings.MembersAddress.Host, "console", "localhost" }.Where(IsName).Distinct(StringComparer.OrdinalIgnoreCase)],
            sp.GetService<TimeProvider>(), sp.GetService<DbDataKit.Monitoring.INotificationFeed>()));
        builder.Services.AddSingleton(_ => new DbDataKit.Monitoring.LinkBook());
        builder.Services.AddSingleton<ConsoleTrustUpkeep>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<ConsoleTrustUpkeep>());
        // the renewal of every server's management certificate and of the console's own, over the links the old certificates authenticate
        builder.Services.AddSingleton<ConsoleCertificateRenewal>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<ConsoleCertificateRenewal>());
        builder.Services.AddSingleton<ConsoleUpgrades>(sp => new ConsoleUpgrades(settings, sp.GetRequiredService<ConsoleInstances>()));
        // state databases as connections of kind state, and the move of a server's state onto one (plan 29b, C06)
        builder.Services.AddSingleton(settings);
        builder.Services.AddSingleton(_ => ConsoleHostServices.FromEnvironment());   // what the host service runs, for the posture page
        builder.Services.AddSingleton(_ => ConsoleFront.FromEnvironment());   // the certificates the host on Windows serves in front of the console, which joins pin
        // what restoring the suite depends on, for the restore screens: the console's own report and each server's, the last one of each kept in the volume
        builder.Services.AddSingleton(sp => new ConsoleRecovery(settings, certificate, sp.GetRequiredService<ConsoleInstances>(), sp.GetRequiredService<ConsoleRelay>(),
            sp.GetRequiredService<EncryptedFileSecretStore>(), sp.GetRequiredService<StateDatabase>(), sp.GetService<TimeProvider>(), sp.GetService<ILogger<ConsoleRecovery>>())
        {
            Config = sp.GetRequiredService<ConsoleConfigRepository>(),
            Distribution = sp.GetRequiredService<ConsoleConfigDistribution>(),
        });
        builder.Services.AddSingleton(sp => new ConsoleStateConnections(settings.Volume, sp.GetRequiredService<EncryptedFileSecretStore>()));
        builder.Services.AddSingleton(_ => new PendingInstances(settings.PendingPath));
        builder.Services.AddSingleton(RelayTimeouts.Default);
        builder.Services.AddSingleton<ConsoleRelay>();
        builder.Services.AddSingleton(sp => new ConsolePublisherKeyStore(sp.GetRequiredService<EncryptedFileSecretStore>(), sp.GetRequiredService<EncryptedFileSecretStore>()));
        builder.Services.AddSingleton<ConsoleTrust>();   // the console's publisher key in the trust store of every Runner and Gateway group it manages
        builder.Services.AddSingleton<ConsoleTrustService>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<ConsoleTrustService>());
        builder.Services.AddSingleton<ConsoleConfigDistribution>();   // each server's part of the central configuration, kept up to date on the server, and what the server changed taken in
        builder.Services.AddSingleton(sp => new ConsoleHostEgress(sp.GetRequiredService<ConsoleConfigDistribution>(), sp.GetRequiredService<ConsoleInstances>(), sp.GetRequiredService<ILogger<ConsoleHostEgress>>()));   // each service's outbound list, given to the host's egress sidecar
        builder.Services.AddSingleton<ConsoleConfigDistributionService>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<ConsoleConfigDistributionService>());
        builder.Services.AddSingleton<ConsoleGroupKeys>();   // plan 28c E20d: the keys of the groups this console manages, handed to each instance it joins
        builder.Services.TryAddSingleton<IBuildRelay>(sp => sp.GetRequiredService<ConsoleRelay>());   // an agent's Build commands run on a server as the person (plan 27a AG14)
        builder.Services.AddSingleton<ConsoleLineage>();
        // the agents the console hosts and the knowledge its screens read (plan 27a AG14 to AG17, AG29 to AG32, KN28, KN36 to KN38); the model an agent's slot is bound to comes from IAgentModels (none until model providers are connections, AG05)
        // the model providers (connections of kind model-provider) and the slots of bindings.yml (plan 27a AG05, IX23): what an agent's slot is bound to; a test gives its own IAgentModels and ModelHttp
        builder.Services.TryAddSingleton<ModelHttp>();
        // the connections of outside systems (plan 27a IX01): connections/ in the console's directory
        builder.Services.AddSingleton<ServerAreaOperations>();
        builder.Services.AddSingleton<KnowledgeOperations>();
        builder.Services.AddSingleton<ReleaseOperations>();
        builder.Services.AddSingleton<ConnectionOperations>();
        builder.Services.AddSingleton<DeliveryOperations>();
        builder.Services.AddSingleton(sp => new ConsoleConfigRepository(settings.Volume, sp.GetService<ILogger<ConsoleConfigRepository>>()));
        builder.Services.AddSingleton(sp => new ConsoleConnections(settings, sp.GetRequiredService<EncryptedFileSecretStore>()) { Config = sp.GetRequiredService<ConsoleConfigRepository>() });
        builder.Services.AddSingleton(sp => new ConsoleBindings(settings, sp.GetRequiredService<ConsoleConnections>(), sp.GetRequiredService<AuditLog>()) { Config = sp.GetRequiredService<ConsoleConfigRepository>() });
        builder.Services.AddSingleton<ConsoleRunnerBindings>();
        builder.Services.AddSingleton<ConsoleCatalogRead>();   // the shape of a Workspace project's connection, read from a Runner channel as the signed-in person
        builder.Services.AddSingleton<ConsoleDevelopmentLogins>();   // a development login a Workspace screen sends, put on a Runner as the signed-in person; the Workspace server never receives it
        builder.Services.AddSingleton<ConsoleChannelConnections>();   // a connection put on a Runner for a channel as the signed-in person: its login, its copy, the bind of a package's slot
        builder.Services.AddSingleton<ConsoleDraftBindingTest>();   // the Runner's test of a draft's connection slot in a channel, asked as the signed-in person; no version is needed
        builder.Services.AddSingleton<ConsoleBindingCompare>();   // plan 27a IX25: compare, adopt and publish of bindings and connections against a Runner or a Gateway, and the combined posture list
        builder.Services.AddSingleton<ConsolePromotions>();   // plan 30 PB06: a package promoted from one runner group to another as the signed-in person
        builder.Services.AddSingleton<ConsoleDeploys>();   // the deploy of a build from a Workspace server to a Runner or a Gateway, as the person, signed with the console's publisher key
        builder.Services.AddSingleton<ConsoleDeployRuns>();   // the runs, run results, binding tests and contract of what a deploy put on a Runner, as the person
        builder.Services.AddSingleton<ConsoleReleases>();   // plan 21 CH02: releases, one approval, run as the person who starts them
        builder.Services.AddSingleton<ConsoleModels>(sp => new ConsoleModels(settings, sp.GetRequiredService<ConsoleConnections>(), sp.GetRequiredService<ConsoleBindings>(), sp.GetRequiredService<ModelHttp>()));
        builder.Services.TryAddSingleton<IAgentModels>(sp => sp.GetRequiredService<ConsoleModels>());
        // the console's agents call the operations its MCP endpoint offers, as their person; a test gives its own
        builder.Services.TryAddSingleton<IAgentOperations, ConsoleAgentOperations>();
        builder.Services.AddSingleton<ConsoleKnowledge>();
        builder.Services.AddSingleton(sp => new ConsoleKnowledgeIndex(settings, sp.GetRequiredService<ConsoleKnowledge>(), sp.GetRequiredService<ConsoleModels>(), log: sp.GetRequiredService<ILoggerFactory>().CreateLogger("DbDataKit.Server.KnowledgeIndex")));
        builder.Services.AddSingleton<ConsoleAgents>();
        builder.Services.AddSingleton<ConsoleEvaluation>();   // the evaluation sets of the agents (plan 27a AG23, AG24)
        // an outside agent that connects through a registered MCP client signs in as the person who registered it, with the client's token as a bearer token
        // a client is registered through an external model connection; removing the connection removes its clients
        builder.Services.AddSingleton<McpClientConnections>();
        builder.Services.TryAddSingleton<IIdentityHomeCalls, RelayedIdentityHome>();
        builder.Services.AddSingleton<HomeAccessTokens>();
        builder.Services.AddSingleton<IAgentClientCredentials, McpClientCredentials>();
        builder.Services.AddSingleton<ConsoleQuality>();
        builder.Services.AddSingleton(sp => new ConsoleBacklog(sp.GetRequiredService<StateDatabase>()));   // the backlog (plan 27a BK01, BK03, BK04): DbDataKit.Backlog over the backlog module
        // delivery: the channels of settings.yaml, the outbox, the subscriptions and the sender that works through the outbox (plan 22a GP07 to GP09, GP17, GP18)
        builder.Services.AddSingleton(sp => new ConsoleDelivery(settings, sp.GetRequiredService<StateDatabase>(), sp.GetRequiredService<ConsoleConnections>(), sp.GetRequiredService<ConsoleBindings>(), sp.GetRequiredService<IUserAccounts>(), sp.GetService<DbDataKit.Delivery.ISubscriptionRenderer>(), null, sp.GetService<DbDataKit.Monitoring.INotificationFeed>()));
        builder.Services.AddHostedService<ConsoleDeliverySender>();
        builder.Services.AddHostedService<ConsoleAlertSender>();
        builder.Services.AddSingleton<ConsoleQualityAlerts>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<ConsoleQualityAlerts>());
        builder.Services.AddSingleton(sp => new SetupItems(sp.GetRequiredService<StateDatabase>()));
        // People sign in through the identity home of the Gateway that joined first (ConsoleHome); the console's own accounts are its break-glass administrators, who sign in with a passkey
        // when the home cannot be reached. Both kinds of session go through the same cookie and handler: the stores below answer for the console's accounts and then for the home's people.
        builder.Services.AddSingleton(sp =>
        {
            // the home's tokens are kept protected by the framework's key ring, which is kept with the rest of what the console owns
            var protector = sp.GetRequiredService<IDataProtectionProvider>().CreateProtector("dbdatakit-console.federated-session");
            return new FederatedUsers(sp.GetRequiredService<StateDatabase>(), FederationPolicy.With(protector.Protect, protector.Unprotect), sp.GetService<SessionSettings>(), sp.GetService<TimeProvider>());
        });
        builder.Services.AddSingleton<ConsoleHome>();
        builder.Services.AddSingleton(sp => new SignInMethod(SignInMethod.IdentityHome.Name) { Offered = () => sp.GetRequiredService<ConsoleHome>().Record is not null });
        builder.Services.AddSingleton<ISignOutHandler, FederationSignOut>();
        // what a person may do at the console: admin for its own accounts, the home's assignments in its app for everyone else
        ConsolePeople.Register(builder.Services);
        configure?.Invoke(builder.Services);

        var app = builder.Build();
        // the configuration repository is opened at the start, so a file changed or deleted on the machine while the console was stopped shows as uncommitted
        if (!app.Services.GetRequiredService<ConsoleConfigRepository>().Available)
            log("The console's directory could not be kept as a git repository; changes to its configuration files are saved but not committed. The log says why.");
        if (settings.Development)
        {
            DevelopmentAdministrator.Ensure(app.Services.GetRequiredService<IUserAccounts>());
            log($"Development mode: every request without a session is the user '{DevelopmentAdministrator.Name}', with the role admin.");
        }
        if (app.Services.GetRequiredService<PasskeyOptions>().Problem() is { } problem)
            log($"Passkeys are misconfigured and will not work: {problem}");

        // The private port answers announcements and nothing else; the announcement path answers on no other port
        var announcePort = settings.AnnounceListen?.Port;
        app.Use(async (context, next) =>
        {
            var onAnnouncePort = announcePort is { } port && context.Connection.LocalPort == port;
            var isAnnouncement = context.Request.Path.Equals(ConsoleAnnouncer.Path, StringComparison.Ordinal);
            if (!onAnnouncePort && !isAnnouncement) { await next(); return; }
            if (!onAnnouncePort || !isAnnouncement || !HttpMethods.IsPost(context.Request.Method)) { context.Response.StatusCode = StatusCodes.Status404NotFound; return; }
            if (context.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit) limit.MaxRequestBodySize = 4096;
            Announcement? announcement;
            try { announcement = await context.Request.ReadFromJsonAsync<Announcement>(new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web), context.RequestAborted); }
            catch (Exception ex) when (ex is System.Text.Json.JsonException or Microsoft.AspNetCore.Http.BadHttpRequestException) { announcement = null; }
            var resolves = announcement?.Host is { } host && PendingInstances.HostPattern().IsMatch(host) && await ResolvesAsync(host);
            var refusal = announcement is null ? "the body is not an announcement" : context.RequestServices.GetRequiredService<PendingInstances>().Announce(announcement, context.Connection.RemoteIpAddress, resolves);
            if (refusal is null)
            {
                // plan 23a FQ18: a server of the single-machine bundle (the token, from this machine) is paired at once; any other waits for an administrator
                if (announcement is not null) await AutoPairAsync(context.RequestServices, announcement, context.Connection.RemoteIpAddress, context.RequestAborted);
                context.Response.StatusCode = StatusCodes.Status204NoContent;
                return;
            }
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            await context.Response.WriteAsJsonAsync(new { error = refusal }, context.RequestAborted);
        });

        app.UseDbDataPipeline();
        app.MapDbDataEndpoints();

        // The web app is code, public on GitHub; the data is behind /api, which the fallback policy closes. Served before authentication so the sign-in screen can be.
        if (Directory.Exists(webRoot))
        {
            var files = new Microsoft.Extensions.FileProviders.PhysicalFileProvider(webRoot);
            app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = files });
            // The docs of the modules are Markdown files the viewer fetches (plan 13a, U11); the static file provider has no type for them, and an unknown type is not served.
            var types = new Microsoft.AspNetCore.StaticFiles.FileExtensionContentTypeProvider();
            types.Mappings[".md"] = "text/markdown; charset=utf-8";
            app.UseStaticFiles(new StaticFileOptions { FileProvider = files, ContentTypeProvider = types });
        }

        app.UseWebSockets();
        // A session that came from the identity home asks the home again for the person's roles when the last answer is old (plan 13a U17); before authentication, so a session the home ended is refused on this very request.
        app.UseFederationRefresh();
        app.UseAuthentication();
        app.Use(async (context, next) =>
        {
            // the person a request acts for names the commits of the configuration files it changes
            var user = context.User;
            if (user.Identity?.IsAuthenticated == true)
                ConsoleConfigRepository.Current = new ConfigActor(user.FindFirst(Auth.UserIdClaim)?.Value ?? user.Identity.Name ?? "unknown", user.Identity.Name ?? "unknown");
            await next();
        });
        // a request signed in with a token rather than a session is not a person at a screen: it reaches the MCP endpoint and the answer to who it is, nothing else
        app.Use(async (context, next) =>
        {
            if ((context.User.HasClaim(PasswordCredentials.MethodClaim, PasswordCredentials.Method) || context.User.HasClaim(PasswordCredentials.MethodClaim, AgentClientClaims.Method))
                && !McpClientCredentials.Allows(context.Request.Path))
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                await context.Response.WriteAsJsonAsync(new { error = "A token made for an outside agent reaches only what an outside agent needs. Sign in to use the rest of the console." });
                return;
            }
            await next();
        });
        // what the console records (UI05): sign-ins, invitations, servers, its own changes and the writes relayed to a server; after authentication, so the person is known
        app.UseConsoleAuditTrail(Auth);
        // maintenance mode (plan 29b, C05): an administrator's session still works, so does the sign-in; the web app's own files are served before this and stay up
        var maintenance = new DbDataKit.State.Api.MaintenanceGate();
        app.UseMaintenance(maintenance, context => RoleClaims.IsAdmin(context.User), ["/api/auth"]);
        app.UseAuthorization();
        app.MapControllers();
        MapState(app, settings, maintenance);
        // the console's MCP endpoint: an MCP client's token signs the agent in as its person; the endpoint answers anyone else itself (401 with the bearer challenge, or 403)
        app.MapPost(ConsoleMcp.Path, (Func<HttpContext, Task<IResult>>)(context => context.RequestServices.GetRequiredService<ConsoleMcp>().PostAsync(context))).AllowAnonymous();
        app.MapGet(ConsoleMcp.Path, DbDataKit.Web.McpHttp.NoStream).AllowAnonymous();
        // the certificate this console presents: days left and subject, for its own Monitoring row (UI10); the shape of every server's `GET /api/v1/certificate`
        // with how its own renewal stands (when it was last checked, and what stopped it), which the Servers page shows beside the servers'
        app.MapGet(CertificateStatusEndpoint.Path, (ConsoleCertificateRenewal renewal) =>
        {
            var described = ManagementCertificateEndpoints.Describe(management, "self-signed", TimeProvider.System.GetUtcNow());
            if (renewal.States.GetValueOrDefault(ConsoleCertificateRenewal.Own) is { } state)
            {
                described["checked"] = state.Checked;
                described["problem"] = state.Problem;
            }
            return Results.Json(described);
        }).RequireAuthorization(DbDataKit.Web.Auth.Policies.Viewer);
        // a joining server has no sign-in, only the signature its token makes: the route is outside the sign-in, and the join checks the signature itself;
        // it answers on the listener for members only, whose certificate chains to the suite's root the join command pinned
        app.MapJoin((http, ct) => http.RequestServices.GetRequiredService<ConsoleJoins>().ServiceAsync(ct),
            async (server, ct) =>
            {
                await app.Services.GetRequiredService<ConsoleJoins>().RecordAsync(server, ct);
                // a further instance of a registered group is not recorded again, yet its trust store may lack the key: the pass retries until the server has it
                app.Services.GetRequiredService<ConsoleTrustService>().Request(server.InstanceId);
                // its configuration is taken into the central repository and its part sent back at once
                app.Services.GetRequiredService<ConsoleConfigDistributionService>().Request();
            }).AllowAnonymous().OnMembersListener(members);
        app.MapSuiteRoot(() => app.Services.GetRequiredService<ConsoleSuiteTrust>().RootPem).AllowAnonymous().OnMembersListener(members);
        // a machine's host service has no sign-in either, only the signature of the machine's token, then of its own key: the routes check them themselves
        foreach (var route in ConsoleHostJoinRoutes.Map(app, () => app.Services.GetRequiredService<ConsoleSuiteTrust>())) route.OnMembersListener(members);
        // a member's renewal and its fetch of the policy, with the certificate its TLS handshake presented
        ConsoleSuiteTrustRoutes.Map(app, members);
        app.MapGet(DbDataKit.Web.Trust.SuiteTrustEndpoints.LinksPath, async (HttpContext http, DbDataKit.Monitoring.LinkBook links, Microsoft.AspNetCore.Authorization.IAuthorizationService authorization) =>
            Results.Json(DbDataKit.Web.Trust.SuiteTrustEndpoints.Describe(links, TimeProvider.System.GetUtcNow(),
                (await Microsoft.AspNetCore.Authorization.AuthorizationServiceExtensions.AuthorizeAsync(authorization, http.User, DbDataKit.Web.Auth.Policies.Admin)).Succeeded)))
            .RequireAuthorization(DbDataKit.Web.Auth.Policies.Viewer);
        app.MapRelay();
        app.MapFederation();

        // Deep links are the web app's routes, not this server's: /users has to return the app. An unmatched /api route is a 404, never the app.
        RequestDelegate webApp = async context =>
        {
            var path = context.Request.Path.Value ?? "";
            if (path.StartsWith("/api", StringComparison.OrdinalIgnoreCase)) { context.Response.StatusCode = StatusCodes.Status404NotFound; return; }
            var index = Path.Combine(webRoot, "index.html");
            if (File.Exists(index))
            {
                context.Response.ContentType = "text/html; charset=utf-8";
                await context.Response.SendFileAsync(index);
                return;
            }
            context.Response.ContentType = "text/plain; charset=utf-8";
            await context.Response.WriteAsync("The dbdatakit console is running, but its web app is not installed here (no wwwroot).");
        };
        app.MapFallback(webApp).AllowAnonymous();
        // The default fallback leaves out a path whose last segment has an extension, as a missing file's address does. A server's own names are routes too, and one with a dot in it (a Sync table mapping `dbo.Orders`)
        // is a deep link under /servers/<id>/, so those paths are matched on their own: nothing under /servers/ is a file, which the static files above would have served before the routes saw it.
        app.MapFallback("/servers/{*path}", webApp).AllowAnonymous();
        return app;
    }

    /// <summary>
    /// <c>GET /api/v1/state</c> and the maintenance mode of this console, for its signed-in people: a viewer reads, an administrator changes (the role is checked in the call so a refusal is audited). The audit is the state's own.
    /// </summary>
    private static void MapState(WebApplication app, ConsoleSettings settings, DbDataKit.State.Api.IMaintenanceGate maintenance)
    {
        var api = new DbDataKit.State.Api.StateManagement(new DbDataKit.State.Api.StateManagementOptions(
            ConsoleSettings.Product, ConsoleCli.Program, "the console",
            () =>
            {
                var resolved = ConsoleState.Resolve(settings.Directory);
                return new DbDataKit.State.Cli.StateTarget(settings.State ?? resolved.Settings, settings.StatePath,
                    () => new DbDataKit.Secrets.SecretResolverChain([ConsoleSecrets.Open(settings.Directory), new DbDataKit.Secrets.EnvSecretProvider()]),
                    ConsoleState.SettingsFileIn(settings.Directory), settings.StateSources ?? resolved.Sources);
            },
            ConsoleState.Modules, ConsoleState.Scope, maintenance, DbDataKit.State.Api.StateAuditLog.Maintenance(app.Services.GetRequiredService<StateDatabase>(), ConsoleState.ServiceId),
            Version: Version));
        app.MapState(api, context =>
        {
            var user = context.User;
            var id = user.FindFirst(Auth.UserIdClaim)?.Value ?? user.Identity?.Name ?? "unknown";
            var held = RoleClaims.Of(user);
            return DbDataKit.State.Api.StateCaller.FromSession(id, user.Identity?.Name, role => DbDataKit.Web.Trust.ServerRoles.Allows(held, role));
        }).RequireAuthorization(DbDataKit.Web.Auth.Policies.Viewer);
    }

    /// <summary>
    /// The single-machine bundle's automatic pairing (plan 23a FQ18, D8, QF6): an announcement that carries the bundle token and comes from this machine is confirmed at once, as an administrator's Confirm would, and the audit records it (the server and its
    /// address, never the token). Anything else, and any failure of the pairing, leaves the server where it is: waiting in the pending list for a person. Without a <c>bundle.json</c> this does nothing.
    /// </summary>
    private static async Task AutoPairAsync(IServiceProvider services, Announcement announcement, IPAddress? from, CancellationToken ct)
    {
        var settings = services.GetRequiredService<ConsoleSettings>();
        var (bundle, problem) = ConsoleBundle.Load(settings.Directory);
        if (bundle is null)
        {
            if (problem is not null) services.GetRequiredService<ILoggerFactory>().CreateLogger("DbDataKit.Bundle").LogWarning("bundle: {Problem}", problem);
            return;
        }

        if (!bundle.Accepts(announcement.BundleToken, announcement.Product, from)) return;
        var audit = services.GetRequiredService<AuditLog>();
        try
        {
            var paired = await services.GetRequiredService<ConsoleInstances>().ConfirmAsync(services.GetRequiredService<PendingInstances>(), announcement.InstanceId, ct);
            audit.Record(new AuditEvent("system", "console", "pairing.auto", AuditEvent.Ok, ViaKind: "bundle", TargetKind: "server", TargetId: paired.InstanceId,
                Detail: System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, object?> { ["product"] = announcement.Product, ["name"] = announcement.Name, ["address"] = paired.Url.ToString() })));
        }
        catch (Exception ex) when (ex is PairingFailedException or IncompatibleServerException or HttpRequestException or TaskCanceledException)
        {
            audit.Record(new AuditEvent("system", "console", "pairing.auto", AuditEvent.Failed, ViaKind: "bundle", TargetKind: "server", TargetId: announcement.InstanceId,
                Detail: System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, object?> { ["product"] = announcement.Product, ["problem"] = ex.GetType().Name })));
        }
    }

    /// <summary>Whether the console can look the name up, which a name on the network the servers share with it can.</summary>
    private static async Task<bool> ResolvesAsync(string host)
    {
        try
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            return (await Dns.GetHostAddressesAsync(host, limit.Token)).Length > 0;
        }
        catch (Exception ex) when (ex is System.Net.Sockets.SocketException or OperationCanceledException) { return false; }
    }

    // a DNS name or an address a certificate may name: not a listener on every address
    private static bool IsName(string host) => host is { Length: > 0 } && host is not ("0.0.0.0" or "[::]" or "::" or "*" or "+");

    private static IPAddress AddressOf(Uri listen) =>
        listen.Host == "localhost" ? IPAddress.Loopback
        : listen.HostNameType == UriHostNameType.Dns ? IPAddress.Any
        : IPAddress.Parse(listen.Host);

    /// <summary>Sends the host's log lines to one callback (the command's error stream), with the level.</summary>
    private sealed class LineLoggerProvider(Action<string> write) : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName) => new Line(write);
        public void Dispose() { }

        private sealed class Line(Action<string> write) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
                write($"{logLevel.ToString().ToLowerInvariant()}: {formatter(state, exception)}");
        }
    }
}
