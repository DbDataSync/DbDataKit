using System.Net;
using DbDataKit.Apps;
using DbDataKit.Identity;
using DbDataKit.Secrets;
using DbDataKit.Web.Trust;
using DbDataKit.State;
using DbDataKit.Serving;
using DbDataGateway.Server.Configuration;
using DbDataGateway.Server.Secrets;
using DbDataGateway.Server.Serving;
using DbDataGateway.Server.State;
using DbDataGateway.Server.Tls;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Options;

namespace DbDataGateway.Server.Hosting;

/// <summary>
/// The <c>apps</c> module of the serving layer (plan 26, AP05): the published apps of the group's state, each instance served by subpath (<c>/apps/&lt;instance&gt;/</c>) on the public listener (or a listener of its own when <c>apps.port</c> is set), with the Gateway's certificate.
/// Like the identity home it is a web application of its own inside the process, so its pipeline never touches the Flight or management listeners. It serves an instance's bundle with the egress policy of its manifest
/// (<see cref="AppSite"/>); an app's data calls (<c>/-/apps/&lt;instance&gt;/api/v1/data/...</c>) are answered by the group's published entity models in this process (<see cref="GroupAppData"/>, plan 20 O08c), and its semantic calls (<c>_data/api/v1/semantic/...</c>) by the semantic module as the signed-in person (<see cref="GroupAppSemantic"/>, plan 22a GP35c), so the store module's listener need not be on. A person is signed in through the identity home (<see cref="OpenIdClient"/>) and needs a role on <c>app:&lt;instance&gt;</c> to see the shell page; the token broker is the next slice (AP05c).
/// </summary>
public sealed class GatewayAppsModule(IOptionsMonitor<GatewayOptions> options, StateDatabase state, GatewayOwnCertificate certificate, SecretsRuntime secrets, PublishedEntityModels models, DbDataKit.Serving.IServingServices serving, DbDataKit.Serving.Semantic.SemanticModels semanticModels, HomeCallers homeCallers, GroupSessionKey sessionKey, ILoggerFactory loggers, GatewayCache? servingCache = null, PublicMounts? mounts = null, PublicCertificates? publicCertificates = null, GatewayHostNames? hostNames = null, DbDataGateway.Server.Serving.GatewayViews? views = null, GatewayHostBindings? hostBindings = null, DbDataKit.Connections.Bindings.ReleaseChannelsSource? releaseChannels = null) : IHostedService, IServingModule, IAsyncDisposable
{
    /// <summary>The folder next to the program that holds the runtime for apps of views only (<c>views-app.js</c>, <c>views-app.css</c>; plan 26, AP25), copied there by the build from <c>Shared/web/view-app/dist</c>.</summary>
    public const string ViewsRuntimeFolder = "apps-views";

    private WebApplication? _app;

    /// <inheritdoc />
    public string Name => GatewayModules.Apps;

    // the module starts itself as a hosted service (its listener is its own); the contract's start is that start
    Task IServingModule.StartAsync(IServingServices services, CancellationToken cancellationToken) => StartAsync(cancellationToken);

    public Task DrainAsync(CancellationToken cancellationToken = default)
    {
        _draining = true;
        return Task.CompletedTask;
    }

    public ServingHealth Health() => ServingModuleHealth.Of(_app is not null, _draining, state, ServingHealthState.Down);

    private volatile bool _draining;

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        var current = options.CurrentValue;
        // the Flight listener loads the certificate when Kestrel starts, which is after the hosted services: this module may be first
        certificate.Load();

        // the list is read at each use, so a change the console sends applies without a restart
        var instances = new AppInstanceStore(ServingKinds.StoreOf(state), releaseChannels is null ? null : () => releaseChannels.Current);
        // instances an earlier release kept in the channel prod are not read: say so, naming them
        if (instances.LeftInOldPlace() is { } left) loggers.CreateLogger("Apps").LogWarning("{Problem}", left);
        // the group's host bindings, those whose name the host-name list covers
        var bindings = new AppBindings(() => hostBindings?.Served() ?? HostBindingList.Empty);
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { Args = ["--hostBuilder:reloadConfigOnChange=false"], ContentRootPath = AppContext.BaseDirectory });
        DbDataKit.Hosting.ServiceLogging.ForwardTo(builder.Logging, loggers);
        var inProcess = ModuleListener.Configure(builder, current.Apps.Listen,
            // by the name the client asks for (SNI): the certificate the host-name list gives the name
            (_, name) => publicCertificates?.Select(name) ?? certificate.Current);

        var approvals = new AppApprovalStore(new DefinitionStore(state));
        var home = HomeOf(current);
        var local = string.IsNullOrWhiteSpace(current.Apps.Home.Authority);
        // a home this instance serves itself has the certificate this instance has; any other home is checked as usual
        if (HomeOutsideGroup(current, Names()) is { } outside)
            loggers.CreateLogger("Apps").LogWarning("apps.home.authority names {Home}, which is not this Gateway group's identity home. People sign in there, but apps get no token and no data: app tokens come only from the identity home in this Gateway's own group.", outside);
        string? NoAccess() => NoAppAccess(current, Names());
        var handler = new HttpClientHandler();
        if (local) handler.ServerCertificateCustomValidationCallback = (_, cert, _, _) => cert is not null
            && ((certificate.Current is { } own && cert.Thumbprint == own.Thumbprint) || (publicCertificates?.Select(home.Host) is { } served && cert.Thumbprint == served.Thumbprint));
        var secret = string.IsNullOrWhiteSpace(current.Apps.Home.ClientSecret) ? null : secrets.ResolveSecret(SecretsRuntime.AppsHomeSecretKey, current.Apps.Home.ClientSecret);
        var client = new OpenIdClient(
            new OpenIdClientOptions(home.AbsoluteUri, current.Apps.Home.ClientId!, secret, AppInstanceClients.CallbackOf(PublicUrlOf(current, Names()))),
            new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(10) });
        // the tokens of an app are the identity home's: the host trades a person's refresh token for one at the home (the home's client for this host must be one the home lets exchange, plan 26 AP19) and checks the home's signature
        // against the keys the home publishes; it holds no signing key of its own
        var homeHttp = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(10) };
        var jwks = new JwksTokenVerifier(home.AbsoluteUri, homeHttp, failed: ex => loggers.CreateLogger("Apps").LogWarning(ex, "{Problem}", ex.Message));
        // an instance the home has no client for yet (saved with the offline command, or at another instance of the group) gets one now
        try
        {
            foreach (var made in AppInstanceClients.Reconcile(state, instances, bindings.NamesOf, PublicUrlOf(current, Names()), current.Apps.Home.ClientId))
                loggers.CreateLogger("Apps").LogInformation("Registered an OpenID client for the app instance {Instance} at the identity home.", made);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // recovery: the Gateway serves on; apps get no token until their clients are registered
            loggers.CreateLogger("Apps").LogWarning(ex, "The app instances' OpenID clients could not be registered; apps get no token until they are.");
        }
        // an instance saved with the offline command while this host runs has no client at the home yet (the reconcile above ran at the start): when the home says so, this host's own home gets it now and the trade is asked once more
        async Task<(string AccessToken, int ExpiresInSeconds)> ExchangeAsync(string refreshToken, string instance, CancellationToken ct)
        {
            try { return await client.ExchangeForAppAsync(refreshToken, instance, ct); }
            catch (OpenIdClientException e) when (local && e.Error == "invalid_target")
            {
                if (!AppInstanceClients.Reconcile(state, instances, bindings.NamesOf, PublicUrlOf(options.CurrentValue, Names()), options.CurrentValue.Apps.Home.ClientId).Contains(instance)) throw;
                loggers.CreateLogger("Apps").LogInformation("Registered an OpenID client for the app instance {Instance} at the identity home when its first token was asked for.", instance);
                return await client.ExchangeForAppAsync(refreshToken, instance, ct);
            }
        }
        var app = builder.Build();
        // on the public listener the listener has applied the trusted proxies' headers already; on a port of its own the module applies the same list
        if (inProcess is null) DbDataKit.Hosting.TrustedProxies.UseTrustedProxies(app, DbDataKit.Hosting.ForwardedHeadersPolicy.Parse(current.Public.TrustedProxies));
        app.MapGet("/health/live", () => Results.Text("Healthy"));
        // a name bound to an instance is routed to it by Host, before the routes see the request
        // the host's own routes are /apps/...; on the public listener a request under /-/apps is taken to them here, and every address the host writes is the prefix's
        var prefix = PublicPaths.Apps(current);
        app.Use(async (context, next) =>
        {
            DbDataKit.Apps.AppsPaths.Use(prefix);
            if (prefix != DbDataKit.Apps.AppsPaths.Default)
            {
                var inner = DbDataKit.Apps.AppsPaths.ToInternal(prefix, context.Request.Path.Value ?? "/");
                if (inner is not null)
                {
                    context.Request.Path = inner;
                    context.Items[AppAddressing.ModulePathKey] = true;
                }
                else if (context.Request.Path.StartsWithSegments(DbDataKit.Apps.AppsPaths.Default) && !bindings.Serves(context.Request.Host.Host))
                {
                    context.Response.StatusCode = StatusCodes.Status404NotFound;
                    return;
                }
            }
            await next(context);
        });
        // on the public listener a bound name's app is under the listener's base path; on a port of its own there is none
        app.UseAppAddresses(bindings, instances, inProcess is null ? "" : PublicPaths.Base(current));
        app.UseRouting();
        app.MapApps(instances, new AppSite(instances, name => instances.Resolve(name) is { } r ? approvals.ApprovedEgress(r) : AppEgress.None, views: ViewsRuntime.FromDirectory(Path.Combine(AppContext.BaseDirectory, ViewsRuntimeFolder)), documents: DbDataKit.Views.AppViewDocuments.Instance), client, new AppSessions(refresh: client.RefreshAsync, refreshAfter: TimeSpan.FromSeconds(current.Apps.RolesRefreshSeconds), store: new AppSessionStore(state, sessionKey), exchange: ExchangeAsync, noTokens: NoAccess),
            new AppDataGateway(instances, new GroupAppData(GatewayStoreModule.ApiOf(options, state, secrets, models, servingCache)), new AppTokenValidator(jwks), jwks, approvals: approvals, semantic: new GroupAppSemantic(serving, semanticModels, homeCallers, options), views: new GroupAppViews(serving, semanticModels, homeCallers, options, () => views?.Module.Api), noAccess: NoAccess), new AppStorage(state), approvals, () => options.CurrentValue.Apps.StorageCapMb * 1024L * 1024L, new GroupCustomPageRows(serving, homeCallers, options));
        app.MapFallback(() => Results.Text($"No such page. An app of this DbDataGateway is at {prefix}/<instance>/.", "text/plain", statusCode: StatusCodes.Status404NotFound));
        await app.StartAsync(cancellationToken);
        _app = app;
        _draining = false;
        // on the public listener the host gets its paths as the browser sent them (/-/apps/<instance>/...), and every request outside /-/ at a name bound to an instance (the listener keeps its base path for itself)
        ModuleListener.Mount(mounts, inProcess, host => new PublicMount
        {
            Name = Name, Server = host, Prefix = prefix, KeepsPath = true,
            Claims = context => bindings.Serves(context.Request.Host.Host),
        });
    }

    /// <summary>The address people reach the apps host at: the default app host of the group's host-name list (localhost when none is marked) on the list's public port (the module's port when it has none), with the host's path.</summary>
    public static Uri PublicUrlOf(GatewayOptions options, HostNameList names)
    {
        var origin = new UriBuilder(Uri.UriSchemeHttps, names.DefaultAppHost ?? "localhost", names.PublicPort ?? GatewayListeners.PortOf(options.Apps.Listen, options)).Uri;
        // the host's path rides on the address: the callback and the links of an instance are under it
        return new Uri(origin.GetLeftPart(UriPartial.Authority) + PublicPaths.Apps(options) + "/");
    }

    /// <inheritdoc cref="PublicUrlOf(GatewayOptions, HostNameList)"/>
    public static Uri PublicUrlOf(GatewayOptions options, GatewayHostNames names) => PublicUrlOf(options, names.Current());

    /// <summary>
    /// The address <c>apps.home.authority</c> names when it is not the identity home of this Gateway's own group; null when it is, or when none is set. The group's home answers at one address for every instance (the sign-in host of the
    /// host-name list), which is also the issuer a sign-in checks, so the two addresses are compared as they are. Such a home signs people in, and the apps here get no token and no data from it: an app gets them only from the home of its own
    /// group, which holds the instance, its approved manifest and its approval.
    /// Design: docs/apps.md#a-home-on-another-server
    /// </summary>
    public static string? HomeOutsideGroup(GatewayOptions options, HostNameList names)
    {
        if (string.IsNullOrWhiteSpace(options.Apps.Home.Authority)) return null;
        var named = options.Apps.Home.Authority.TrimEnd('/');
        var own = GatewayIdentityModule.PublicUrlOf(options, names).AbsoluteUri.TrimEnd('/');
        return Uri.TryCreate(named, UriKind.Absolute, out var other) && Uri.Compare(other, new Uri(own), UriComponents.SchemeAndServer | UriComponents.Path, UriFormat.Unescaped, StringComparison.OrdinalIgnoreCase) == 0 ? null : named;
    }

    /// <summary>Why an app gets no token and no data while <see cref="HomeOutsideGroup"/> names a home; null when it names none.</summary>
    public static string? NoAppAccess(GatewayOptions options, HostNameList names) =>
        HomeOutsideGroup(options, names) is { } home
            ? $"The identity home {home} is not this Gateway group's own, so this app gets no token and no data: people sign in there, but app tokens come only from the identity home in this Gateway's own group (apps.home.authority)."
            : null;

    private Uri HomeOf(GatewayOptions options) =>
        new((string.IsNullOrWhiteSpace(options.Apps.Home.Authority) ? GatewayIdentityModule.PublicUrlOf(options, Names()).AbsoluteUri : options.Apps.Home.Authority).TrimEnd('/'));

    private HostNameList Names() => hostNames?.Current() ?? HostNameList.Empty;

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        _draining = true;
        mounts?.Remove(Name);
        // a module that was stopped is not running: its line on /health says so
        if (_app is { } running)
        {
            _app = null;
            await running.StopAsync(cancellationToken);
            await running.DisposeAsync();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_app is not null) await _app.DisposeAsync();
    }
}
