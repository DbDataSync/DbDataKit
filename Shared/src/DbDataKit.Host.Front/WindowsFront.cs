using System.Net;
using System.Net.Security;
using DbDataKit.Secrets.Store;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.HttpSys;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Yarp.ReverseProxy.Forwarder;

namespace DbDataKit.Host.Front;

/// <summary>
/// One port the front answers on and where it forwards what arrives there: a listener of one service.
/// </summary>
/// <param name="Service">The service's short name (<c>gateway</c>), whose key signs the header.</param>
/// <param name="Listener">The listener's name, for the log (<c>public</c>, <c>flight</c>, <c>management</c>).</param>
/// <param name="Port">The port on the machine's addresses, the service's own port.</param>
/// <param name="Destination">The service's listener: <c>https://127.0.0.1:&lt;port&gt;/</c> on the machine, or the VM's address.</param>
/// <param name="Grpc">Whether the listener speaks gRPC (Flight SQL), which is forwarded as HTTP/2 only.</param>
/// <param name="Tunnel">
/// Whether the front passes the listener's connections through unopened, so TLS runs from the client to the service: a management listener, whose
/// certificate the console pins.
/// </param>
public sealed record FrontRoute(string Service, string Listener, int Port, Uri Destination, bool Grpc = false, bool Tunnel = false);

/// <summary>What the front serves and how.</summary>
public sealed class FrontOptions
{
    /// <summary>The ports the front answers on, one route each.</summary>
    public required IReadOnlyList<FrontRoute> Routes { get; init; }

    /// <summary>The key a service's header is signed with (<see cref="HostFrontHeader.KeyFrom"/>), asked for each request, so a rotated key is taken at once.</summary>
    public required Func<string, byte[]> Key { get; init; }

    /// <summary>
    /// The web server: HTTP.sys, with Windows sign-in, on Windows; Kestrel, which signs nobody in and answers over HTTP only, elsewhere (tests of the
    /// forwarding on Linux).
    /// </summary>
    public bool HttpSys { get; init; } = OperatingSystem.IsWindows();

    /// <summary>Whether the front answers over TLS (the certificates of <see cref="FrontCertificates"/>); a test of the sign-in alone may answer over HTTP.</summary>
    public bool Tls { get; init; } = true;

    /// <summary>The addresses Kestrel listens on when <see cref="HttpSys"/> is false; HTTP.sys answers on every address of the machine.</summary>
    public IPAddress KestrelAddress { get; init; } = IPAddress.Loopback;
}

/// <summary>
/// The host service's Windows front: one web application that answers on each route's port on the machine's addresses, signs people in with Windows
/// (Negotiate: Kerberos, and NTLM where a browser falls back to it) when a service asks for it, and forwards each request to its service's listener with
/// the header <see cref="HostFrontHeader"/>, signed with the service's key, which names the client's address and, after a sign-in, the person.
/// HTTP/1.1, HTTP/2, WebSockets and gRPC pass through.
/// Design: docs/host-service.md#the-windows-front
/// </summary>
public static class WindowsFront
{
    /// <summary>The front's web application, not yet started.</summary>
    public static WebApplication Build(FrontOptions options, ILoggerFactory? logging = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        var routes = options.Routes.Where(r => !r.Tunnel).ToDictionary(r => r.Port);
        if (options.Routes.DistinctBy(r => r.Port).Count() != options.Routes.Count)
            throw new ArgumentException("Two routes of the front name the same port: " + string.Join(", ", options.Routes.GroupBy(r => r.Port).Where(g => g.Count() > 1).Select(g => g.Key)) + ".", nameof(options));

        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { Args = ["--hostBuilder:reloadConfigOnChange=false"], ContentRootPath = AppContext.BaseDirectory });
        builder.Logging.ClearProviders();
        if (logging is not null) builder.Services.AddSingleton(logging);
        var scheme = options.Tls ? "https" : "http";
        builder.Services.AddSingleton(new FrontTunnels(options.Routes.Where(r => r.Tunnel).ToList(), options.HttpSys ? IPAddress.IPv6Any : options.KestrelAddress));
        builder.Services.AddHostedService(services => services.GetRequiredService<FrontTunnels>());
        if (routes.Count == 0)
        {
            // every listener is passed through: no web server answers
            builder.Services.AddSingleton<Microsoft.AspNetCore.Hosting.Server.IServer, NoServer>();
        }
        else if (options.HttpSys)
        {
            if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("HTTP.sys is part of Windows; the front serves through it on Windows only.");
            UseHttpSys(builder, options, scheme);
        }
        else
        {
            if (options.Tls) throw new ArgumentException("The front on Kestrel answers over HTTP only; HTTP.sys serves the machine's certificates.", nameof(options));
            builder.WebHost.ConfigureKestrel(kestrel =>
            {
                kestrel.AddServerHeader = false;
                kestrel.Limits.MaxRequestBodySize = null;
                // without TLS a client speaks HTTP/2 only by prior knowledge, as gRPC does
                foreach (var route in routes.Values)
                    kestrel.Listen(options.KestrelAddress, route.Port, listen => listen.Protocols = route.Grpc
                        ? Microsoft.AspNetCore.Server.Kestrel.Core.HttpProtocols.Http2
                        : Microsoft.AspNetCore.Server.Kestrel.Core.HttpProtocols.Http1AndHttp2);
            });
        }
        builder.Services.AddHttpForwarder();

        var app = builder.Build();
        var log = (logging ?? app.Services.GetRequiredService<ILoggerFactory>()).CreateLogger(typeof(WindowsFront).FullName!);
        var forwarder = app.Services.GetRequiredService<IHttpForwarder>();
        var client = Client();
        var web = new ForwarderRequestConfig { ActivityTimeout = TimeSpan.FromMinutes(15) };
        // gRPC needs HTTP/2 to the service; the service's listener answers it over TLS
        var grpc = new ForwarderRequestConfig { Version = HttpVersion.Version20, VersionPolicy = HttpVersionPolicy.RequestVersionExact, ActivityTimeout = TimeSpan.FromMinutes(15) };
        app.Run(async context =>
        {
            if (!routes.TryGetValue(context.Connection.LocalPort, out var route))
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }
            var transformer = new FrontTransformer(route, options.Key, options.HttpSys, TimeProvider.System);
            var error = await forwarder.SendAsync(context, route.Destination.GetLeftPart(UriPartial.Authority), client, route.Grpc ? grpc : web, transformer);
            if (error != ForwarderError.None)
            {
                var failure = context.Features.Get<IForwarderErrorFeature>();
                log.LogWarning(failure?.Exception, "The front could not forward a request on port {Port} to the {Service}'s {Listener} listener at {Destination}: {Error}.",
                    route.Port, route.Service, route.Listener, route.Destination, error);
            }
        });
        return app;
    }

    // HTTP.sys's types are loaded only when the front serves through it: a runtime built from source (a Linux distribution's) carries the
    // assembly without them, and a front on Kestrel must still start there
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void UseHttpSys(WebApplicationBuilder builder, FrontOptions options, string scheme)
    {
        builder.WebHost.UseHttpSys(httpSys =>
        {
            httpSys.Authentication.Schemes = Microsoft.AspNetCore.Server.HttpSys.AuthenticationSchemes.Negotiate | Microsoft.AspNetCore.Server.HttpSys.AuthenticationSchemes.NTLM;
            httpSys.Authentication.AllowAnonymous = true;
            httpSys.MaxRequestBodySize = null;
            foreach (var route in options.Routes.Where(r => !r.Tunnel)) httpSys.UrlPrefixes.Add($"{scheme}://+:{route.Port}/");
        });
        builder.Services.AddAuthentication(HttpSysDefaults.AuthenticationScheme);
    }

    /// <summary>
    /// The client the front reaches the services with. It reaches only listeners on this machine (its loopback, or its VM on the keeper's internal
    /// switch), so it takes the services' own certificates, which no client can check against a public authority.
    /// </summary>
    private static HttpMessageInvoker Client() => new(new SocketsHttpHandler
    {
        UseProxy = false,
        AllowAutoRedirect = false,
        AutomaticDecompression = DecompressionMethods.None,
        UseCookies = false,
        EnableMultipleHttp2Connections = true,
        ActivityHeadersPropagator = null,
        ConnectTimeout = TimeSpan.FromSeconds(15),
        // The services' listeners present certificates they made themselves, and the front reaches them only on this machine: its loopback, or its
        // VM's address on the keeper's internal switch, which no other machine and no program of this machine but the VM answers on.
        #pragma warning disable CA5359 // a listener of this machine's own services, reached on this machine only (above)
        SslOptions = new SslClientAuthenticationOptions { RemoteCertificateValidationCallback = (_, _, _, _) => true },
        #pragma warning restore CA5359
    });
}

/// <summary>
/// Each request's way through the front: the client's front header, challenge header and Negotiate token are never passed on; the original
/// <c>Host</c> is kept, so a service sees the name the client asked for; and the front's own header, signed with the service's key, is added. A
/// service's 401 that carries <see cref="HostFrontHeader.ChallengeName"/> becomes the front's own Negotiate challenge.
/// </summary>
internal sealed class FrontTransformer(FrontRoute route, Func<string, byte[]> key, bool httpSys, TimeProvider clock) : HttpTransformer
{
    public override async ValueTask TransformRequestAsync(HttpContext httpContext, HttpRequestMessage proxyRequest, string destinationPrefix, CancellationToken cancellationToken)
    {
        await base.TransformRequestAsync(httpContext, proxyRequest, destinationPrefix, cancellationToken);
        proxyRequest.Headers.Remove(HostFrontHeader.Name);
        proxyRequest.Headers.Remove(HostFrontHeader.ChallengeName);
        // the token of a Windows sign-in is the front's: HTTP.sys took it, and a service never sees it
        if (proxyRequest.Headers.Authorization is { Scheme: var authScheme } && (authScheme.Equals("Negotiate", StringComparison.OrdinalIgnoreCase) || authScheme.Equals("NTLM", StringComparison.OrdinalIgnoreCase)))
            proxyRequest.Headers.Authorization = null;
        proxyRequest.Headers.Host = httpContext.Request.Host.Value;
        var claims = new FrontClaims(
            httpContext.Connection.RemoteIpAddress?.ToString() ?? "",
            httpContext.Connection.RemotePort,
            httpContext.Request.Host.Value ?? "",
            httpSys && OperatingSystem.IsWindows() ? FrontAccounts.Of(httpContext.User) : null,
            clock.GetUtcNow().ToUnixTimeMilliseconds());
        proxyRequest.Headers.TryAddWithoutValidation(HostFrontHeader.Name, HostFrontHeader.Sign(claims, key(route.Service)));
    }

    public override async ValueTask<bool> TransformResponseAsync(HttpContext httpContext, HttpResponseMessage? proxyResponse, CancellationToken cancellationToken)
    {
        var copy = await base.TransformResponseAsync(httpContext, proxyResponse, cancellationToken);
        if (proxyResponse is null || !proxyResponse.Headers.Contains(HostFrontHeader.ChallengeName)) return copy;
        httpContext.Response.Headers.Remove(HostFrontHeader.ChallengeName);
        if (!httpSys || httpContext.User.Identity is { IsAuthenticated: true }) return copy;
        // the service asked for the person's Windows account: the front answers with its own challenge, and the browser negotiates with HTTP.sys
        httpContext.Response.Headers.ContentLength = 0;
        httpContext.Response.Headers.ContentType = default;
        await httpContext.ChallengeAsync(HttpSysDefaults.AuthenticationScheme);
        return false;
    }
}
