using System.Net;
using System.Security.Cryptography.X509Certificates;
using DbDataGateway.Server.Configuration;
using DbDataGateway.Server.Secrets;
using DbDataGateway.Server.Tls;
using DbDataKit.Hosting;
using DbDataKit.Serving;
using Microsoft.AspNetCore.Connections.Features;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Options;

namespace DbDataGateway.Server.Hosting;

/// <summary>
/// One module on the public listener: the web application the module built (reached through its <see cref="InProcessServer"/>, not through a port) and which requests are its.
/// A module with a <see cref="Prefix"/> (<c>/-/store</c>) answers the paths under it as if they began at the root, with the prefix in <c>PathBase</c>, or at the path <see cref="Inner"/> makes of them (the identity home),
/// or with the path as it is when it <see cref="KeepsPath"/>; a module with <see cref="Claims"/> (the apps host) also says which requests outside <c>/-/</c> are its, and takes their paths as they are.
/// </summary>
public sealed class PublicMount
{
    public required string Name { get; init; }

    public required InProcessServer Server { get; init; }

    /// <summary>The path prefix the module is under on this listener; the prefix moves into <c>PathBase</c> for the module.</summary>
    public string? Prefix { get; init; }

    /// <summary>The path the module has for what follows the prefix (<c>/sign-in</c>, or empty for the prefix itself), or null when the module has nothing there and the listener answers 404; no function: that path as it is, <c>/</c> for none.</summary>
    public Func<string, string?>? Inner { get; init; }

    /// <summary>Which requests outside <c>/-/</c> (and under the listener's base path) are the module's besides its prefix's: the apps host's bound names. The module gets them with their paths as they are.</summary>
    public Func<HttpContext, bool>? Claims { get; init; }

    /// <summary>The module gets the requests under its prefix with the prefix still in the path (the apps host, which works out its own paths), rather than in <c>PathBase</c>.</summary>
    public bool KeepsPath { get; init; }

    /// <summary>Whether the request is under the module's prefix.</summary>
    internal bool MatchesPrefix(HttpContext context) => Prefix is { Length: > 0 } prefix && context.Request.Path.StartsWithSegments(prefix);
}

/// <summary>
/// Where each module answers on the public listener: <c>/-/&lt;module&gt;</c>, after the listener's base path (<c>public.basePath</c>) when one is set. The names are fixed, and <c>-</c> cannot start an app's
/// or an instance's name, so nothing an app or an administrator names can take a module's path. A module with a <c>listen</c> of its own has no path: it answers at the root of that listener.
/// Design: docs/serving-layer.md#the-public-listener
/// </summary>
public static class PublicPaths
{
    /// <summary>The segment every module path starts with: <c>/-</c>.</summary>
    public const string Modules = "/-";

    /// <summary>The name of the health checks under <see cref="Modules"/>: <c>/-/health/live</c> and <c>/-/health/ready</c>.</summary>
    public const string Health = "health";

    /// <summary>The listener's base path as the administrator set it (<c>/data</c>), or empty for the root.</summary>
    public static string Base(GatewayOptions o) => string.IsNullOrWhiteSpace(o.Public.BasePath) ? "" : "/" + o.Public.BasePath.Trim().Trim('/');

    /// <summary>The path of <paramref name="name"/> under the base path: <c>/-/store</c>, <c>/data/-/store</c>.</summary>
    public static string Under(GatewayOptions o, string name) => Base(o) + Modules + "/" + name;

    /// <summary>The prefix of <paramref name="module"/> on the public listener (<c>/-/store</c>, <c>/-/feeds</c>); empty for a module with a <c>listen</c> of its own.</summary>
    public static string Of(GatewayOptions o, string module) => module switch
    {
        GatewayModules.Identity => o.Identity.Listen.Count == 0 ? Under(o, module) : "",
        GatewayModules.Apps => o.Apps.Listen.Count == 0 ? Under(o, module) : "",
        GatewayModules.Store => o.Store.Listen.Count == 0 ? Under(o, module) : "",
        GatewayModules.Views => o.Views.Listen.Count == 0 ? Under(o, module) : "",
        GatewayModules.Mcp => o.Mcp.Listen.Count == 0 ? Under(o, module) : "",
        GatewayModules.Feeds => o.Rest.Listen.Count == 0 ? Under(o, module) : "",
        _ => "",
    };

    /// <summary>The apps host's prefix as the browser uses it: <c>/-/apps</c> on the public listener, <c>/apps</c> when the host has an address of its own.</summary>
    public static string Apps(GatewayOptions o) => Of(o, GatewayModules.Apps) is { Length: > 0 } p ? p : DbDataKit.Apps.AppsPaths.Default;

    /// <summary>Whether <paramref name="path"/> is a base path: <c>/</c> and one or more segments of letters, digits and <c>-._~</c>, no trailing slash, and no segment that is <c>-</c>.</summary>
    public static bool IsBasePath(string? path) => path is { Length: > 1 } && path[0] == '/' && path[^1] != '/' && !path.Contains("//", StringComparison.Ordinal)
        && path.All(c => char.IsAsciiLetterOrDigit(c) || c is '/' or '-' or '.' or '_' or '~') && !path.Split('/').Contains("-");
}

/// <summary>The modules mounted on the public listener. A module adds itself when it starts and removes itself when it stops; a request for a path nobody is mounted at is a 404.</summary>
public sealed class PublicMounts
{
    private readonly object _gate = new();
    private PublicMount[] _mounts = [];

    public IReadOnlyList<PublicMount> Snapshot => Volatile.Read(ref _mounts);

    public void Add(PublicMount mount)
    {
        lock (_gate) _mounts = [.. _mounts.Where(m => m.Name != mount.Name), mount];
    }

    public void Remove(string name)
    {
        lock (_gate) _mounts = [.. _mounts.Where(m => m.Name != name)];
    }

    /// <summary>The address the public listener answers at on this machine (<c>https://localhost:7820</c>), without a path.</summary>
    public static string AddressOf(GatewayOptions options) => $"https://localhost:{GatewayListeners.PublicPort(options)}";
}

/// <summary>
/// A server that opens no port: the web application built on it hands the pipeline to <see cref="ForwardAsync"/>, and the public listener passes each request of the module's paths to it. The module keeps its own pipeline, services,
/// sign-in and fallback policy, none of which touch another module's.
/// </summary>
public sealed class InProcessServer : IServer
{
    private volatile Func<IFeatureCollection, Task>? _handler;

    public IFeatureCollection Features { get; } = new FeatureCollection();

    public Task StartAsync<TContext>(IHttpApplication<TContext> application, CancellationToken cancellationToken) where TContext : notnull
    {
        _handler = async features =>
        {
            var context = application.CreateContext(features);
            Exception? failure = null;
            try { await application.ProcessRequestAsync(context); }
            catch (Exception ex) { failure = ex; throw; }
            finally { application.DisposeContext(context, failure); }
        };
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        _handler = null;
        return Task.CompletedTask;
    }

    public void Dispose() => _handler = null;

    /// <summary>The features the module's request is made of: the connection's and the response as they are (the same response goes back), and the request with its path as the module sees it. What a request has already cached for the listener's own pipeline
    /// (services, items, query, form, cookies, the endpoint) is left out, so the module builds its own.</summary>
    private static readonly HashSet<Type> NotCarried =
    [
        typeof(IServiceProvidersFeature), typeof(IItemsFeature), typeof(IQueryFeature), typeof(IFormFeature), typeof(IRequestCookiesFeature), typeof(IResponseCookiesFeature),
        typeof(IEndpointFeature), typeof(IRouteValuesFeature), typeof(IHttpRequestFeature), typeof(IRequestBodyPipeFeature), typeof(IHttpActivityFeature),
    ];

    public Task ForwardAsync(HttpContext context, string? stripPrefix, Func<string, string?>? inner = null)
    {
        var handler = _handler ?? throw new InvalidOperationException("The module is not running.");
        var features = new FeatureCollection();
        foreach (var (type, value) in context.Features)
            if (!NotCarried.Contains(type)) features[type] = value;
        // the connection's own features answer a lookup but are not listed above; Windows sign-in (Negotiate) keeps its handshake on the connection
        if (context.Features.Get<IConnectionItemsFeature>() is { } items) features.Set(items);
        if (context.Features.Get<IConnectionCompleteFeature>() is { } complete) features.Set(complete);
        var request = context.Features.GetRequiredFeature<IHttpRequestFeature>();
        var pathBase = new PathString(request.PathBase);
        var path = new PathString(request.Path);
        if (stripPrefix is not null && path.StartsWithSegments(stripPrefix, out var rest))
        {
            pathBase = pathBase.Add(new PathString(path.Value![..stripPrefix.Length]));
            path = inner is null ? (rest.HasValue ? rest : new PathString("/")) : new PathString(inner(rest.Value ?? "") ?? "/");
        }
        features.Set<IHttpRequestFeature>(new ForwardedRequest(request, pathBase.Value ?? "", path.Value ?? ""));
        return handler(features);
    }

    /// <summary>The listener's request, with another <c>PathBase</c> and <c>Path</c>.</summary>
    private sealed class ForwardedRequest(IHttpRequestFeature original, string pathBase, string path) : IHttpRequestFeature
    {
        public string Protocol { get; set; } = original.Protocol;
        public string Scheme { get; set; } = original.Scheme;
        public string Method { get; set; } = original.Method;
        public string PathBase { get; set; } = pathBase;
        public string Path { get; set; } = path;
        public string QueryString { get; set; } = original.QueryString;
        public string RawTarget { get; set; } = original.RawTarget;
        public IHeaderDictionary Headers { get; set; } = original.Headers;
        public Stream Body { get; set; } = original.Body;
    }
}

/// <summary>
/// The Gateway's public HTTPS listener (<c>public:</c>): one port for the modules that have none of their own, routed by path. Each module mounts itself (<see cref="PublicMounts"/>) when it starts; a request for a path that
/// no running module is mounted at, a module that is off included, is a 404. The root of a name nothing is bound to redirects to the root of the default app host when an instance is bound there, and is a 404 otherwise; a 404 is an
/// HTML page for a browser and JSON for everything else. The certificate is looked up at each handshake by the name the client asks for: the one a mounted module chooses, else the one the host-name list gives the name
/// (<see cref="PublicCertificates"/>).
/// Design: docs/serving-layer.md#the-public-listener
/// </summary>
public sealed class PublicListener(IOptionsMonitor<GatewayOptions> options, PublicMounts mounts, GatewayOwnCertificate certificate, PublicCertificates? certificates = null, IServiceProvider? services = null, Microsoft.Extensions.Logging.ILoggerFactory? loggers = null,
    GatewayHostNames? hostNames = null, DbDataGateway.Server.Serving.GatewayHostBindings? hostBindings = null) : IHostedService, IAsyncDisposable
{
    private WebApplication? _app;

    /// <summary>The modules that answer on the public listener rather than on a port of their own: the ones that are on and have no <c>port</c> set.</summary>
    public static IReadOnlyList<string> MountedModules(GatewayOptions o) => [.. new (string Name, int Own)[]
    {
        (GatewayModules.Identity, o.Identity.Listen.Count), (GatewayModules.Apps, o.Apps.Listen.Count), (GatewayModules.Store, o.Store.Listen.Count), (GatewayModules.Views, o.Views.Listen.Count),
        (GatewayModules.Feeds, o.Rest.Listen.Count), (GatewayModules.Mcp, o.Mcp.Listen.Count),
    }.Where(m => GatewayModules.Has(o, m.Name) && m.Own == 0).Select(m => m.Name)];

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        var current = options.CurrentValue;
        // no address, no listener: a Gateway built without the start sequence's choice of ports (a test) has none unless it is given one
        if (current.Public.Listen.Count == 0) return;
        // the Flight listener loads the certificate when Kestrel starts, which is after the hosted services: this listener may be first
        certificate.Load();

        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { Args = ["--hostBuilder:reloadConfigOnChange=false"], ContentRootPath = AppContext.BaseDirectory });
        DbDataKit.Hosting.ServiceLogging.ForwardTo(builder.Logging, loggers);
        builder.WebHost.ConfigureKestrel(kestrel =>
        {
            kestrel.AddServerHeader = false;
            foreach (var url in GatewayListeners.Parsed(current.Public.Listen))
                kestrel.Listen(url.Address, url.Port, listen =>
                {
                    listen.Protocols = HttpProtocols.Http1AndHttp2;
                    listen.UseHttps(https =>
                    {
                        https.ServerCertificateSelector = (_, name) => certificates?.Select(name) ?? certificate.Current;
                        https.SslProtocols = System.Security.Authentication.SslProtocols.Tls12 | System.Security.Authentication.SslProtocols.Tls13;
                    });
                });
        });
        var app = builder.Build();
        // the Windows front's header first, so the client's address is the one it names; then forwarded headers, applied once, here, before the
        // routing by host name below: every module sees the browser's name, scheme and address
        app.UseHostFront();
        app.UseTrustedProxies(ForwardedHeadersPolicy.Parse(current.Public.TrustedProxies));
        var health = PublicPaths.Under(current, PublicPaths.Health);
        var basePath = PublicPaths.Base(current);
        app.Run(async context =>
        {
            var path = context.Request.Path;
            if (path == health + "/live")
            {
                await Results.Text("Healthy").ExecuteAsync(context);
                return;
            }
            if (path == health + "/ready")
            {
                // the answer only: which component is unhealthy, and why, is the management API's to say, not the front door's
                var report = services is null ? null : await HealthEvaluator.EvaluateAsync(services.GetServices<IReadinessProbe>(), services.GetRequiredService<IDrainCoordinator>(), context.RequestAborted);
                var ready = report?.Ready ?? true;
                await Results.Json(new { ready }, statusCode: ready ? StatusCodes.Status200OK : StatusCodes.Status503ServiceUnavailable).ExecuteAsync(context);
                return;
            }
            // a module under its prefix first, on every name, so a module that claims whole host names (the apps host's bound names) never hides another module's path
            var snapshot = mounts.Snapshot;
            foreach (var mount in snapshot)
                if (mount.MatchesPrefix(context))
                {
                    var inner = mount.Inner;
                    if (inner is not null && path.StartsWithSegments(mount.Prefix, out var rest) && inner(rest.Value ?? "") is null) break;
                    await mount.Server.ForwardAsync(context, mount.KeepsPath ? null : mount.Prefix, inner);
                    return;
                }
                else if (mount.Claims?.Invoke(context) == true && (basePath.Length == 0 || path.StartsWithSegments(basePath)) && !path.StartsWithSegments(basePath + PublicPaths.Modules))
                {
                    await mount.Server.ForwardAsync(context, null);
                    return;
                }
            // the root of a name nothing is bound to: the default app host's root, when an app answers there
            if ((path == basePath + "/" || (basePath.Length > 0 && path == basePath)) && DefaultAppHost(context.Request.Host.Host, current) is { } elsewhere)
            {
                context.Response.Redirect(elsewhere);
                return;
            }
            await NotFoundAsync(context);
        });
        await app.StartAsync(cancellationToken);
        _app = app;
    }

    /// <summary>The root of the default app host to send <paramref name="host"/>'s root to, or null: when no default app host is marked, nothing is bound to it, or the request is already at it.</summary>
    private string? DefaultAppHost(string host, GatewayOptions current)
    {
        if (hostNames?.Current() is not { DefaultAppHost: { } target } list || hostBindings is null) return null;
        if (string.Equals(HostNames.Normalize(host), target, StringComparison.Ordinal) || hostBindings.Served().Find(target) is null) return null;
        var port = list.PublicPort ?? GatewayListeners.PublicPort(current);
        return new UriBuilder(Uri.UriSchemeHttps, target, port == 443 ? -1 : port, PublicPaths.Base(current) + "/").Uri.AbsoluteUri;
    }

    /// <summary>The listener's 404: an HTML page for a browser (a request that accepts <c>text/html</c>), JSON otherwise.</summary>
    internal static async Task NotFoundAsync(HttpContext context)
    {
        const string message = "There is nothing at this path: a module that is not on, or a path no module serves.";
        if (context.Request.Headers.Accept.Any(a => a?.Contains("text/html", StringComparison.OrdinalIgnoreCase) == true))
        {
            context.Response.Headers.CacheControl = "no-store";
            await Results.Content("<!DOCTYPE html><html lang=\"en\"><head><meta charset=\"utf-8\"><title>Not found</title></head><body><h1>Not found</h1><p>" + message + "</p></body></html>",
                "text/html; charset=utf-8", statusCode: StatusCodes.Status404NotFound).ExecuteAsync(context);
            return;
        }
        await Results.Json(new { error = message, code = "not_found" }, statusCode: StatusCodes.Status404NotFound).ExecuteAsync(context);
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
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

/// <summary>What a module's web application listens on: the addresses of its own when its <c>listen</c> is set, otherwise nothing, and the public listener forwards to it.</summary>
internal static class ModuleListener
{
    /// <summary>Configures <paramref name="builder"/> to listen on <paramref name="listen"/> over HTTPS, or, with no port, to be forwarded to; returns the server to mount in that case, null when the module has addresses of its own.</summary>
    public static InProcessServer? Configure(WebApplicationBuilder builder, IReadOnlyList<string> listen, Func<Microsoft.AspNetCore.Connections.ConnectionContext?, string?, X509Certificate2?> certificate)
    {
        var urls = GatewayListeners.Parsed(listen).ToList();
        if (urls.Count == 0)
        {
            var server = new InProcessServer();
            builder.Services.AddSingleton<IServer>(server);
            return server;
        }
        builder.WebHost.ConfigureKestrel(kestrel =>
        {
            kestrel.AddServerHeader = false;
            foreach (var url in urls)
                kestrel.Listen(url.Address, url.Port, endpoint =>
                {
                    endpoint.Protocols = HttpProtocols.Http1AndHttp2;
                    endpoint.UseHttps(https =>
                    {
                        https.ServerCertificateSelector = certificate;
                        https.SslProtocols = System.Security.Authentication.SslProtocols.Tls12 | System.Security.Authentication.SslProtocols.Tls13;
                    });
                });
        });
        return null;
    }

    /// <summary>Mounts a module that was given no port; refuses to start when there is nowhere to mount it.</summary>
    public static void Mount(PublicMounts? mounts, InProcessServer? server, Func<InProcessServer, PublicMount> mount)
    {
        if (server is null) return;
        if (mounts is null) throw new InvalidOperationException("The module has no port of its own and no public listener to be mounted on.");
        mounts.Add(mount(server));
    }
}
