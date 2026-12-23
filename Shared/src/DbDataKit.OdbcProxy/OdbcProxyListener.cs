using System.Net;
using Apache.Arrow.Flight.Server;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;

namespace DbDataKit.OdbcProxy;

/// <summary>
/// How a host serves the proxy: HTTP/2 over TLS with the proxy's suite certificate (<see cref="DbDataKit.Web.Trust.SuiteListener"/>), and the caller's
/// suite certificate taken from the handshake, which must chain to the suite's root; each call is then decided by <see cref="OdbcProxyAccess"/>. The proxy listens on the machine's addresses, so a container reaches it the way a caller on another
/// machine does, never through a container platform's loopback to the host.
/// Design: docs/odbc-proxy.md#the-protocol
/// </summary>
public static class OdbcProxyListener
{
    /// <summary>The largest message a call may carry.</summary>
    public const int MaxMessageBytes = 64 * 1024 * 1024;

    /// <summary>Listens on <paramref name="port"/> of every address of the machine, or of <paramref name="address"/> when given, presenting what <paramref name="suite"/> serves at each handshake.</summary>
    public static void Listen(KestrelServerOptions kestrel, int port, DbDataKit.Web.Trust.SuiteListener suite, IPAddress? address = null)
    {
        ArgumentNullException.ThrowIfNull(kestrel);
        ArgumentNullException.ThrowIfNull(suite);
        kestrel.AddServerHeader = false;
        kestrel.Limits.MinResponseDataRate = null;
        void Https(ListenOptions listen)
        {
            listen.Protocols = HttpProtocols.Http2;
            DbDataKit.Web.Trust.SuiteListeners.UseSuiteHttps(listen, suite);
        }
        if (address is null) kestrel.ListenAnyIP(port, Https);
        else kestrel.Listen(address, port, Https);
    }

    /// <summary>Adds the proxy's Flight server and what it needs: who may read, the sources and the options.</summary>
    public static IServiceCollection AddOdbcProxy(this IServiceCollection services, OdbcProxyAccess access, IOdbcProxySources sources, OdbcProxyServerOptions? options = null)
    {
        services.AddSingleton(access);
        services.AddSingleton(sources);
        services.AddSingleton(options ?? new OdbcProxyServerOptions());
        services.AddGrpc(o => o.MaxReceiveMessageSize = MaxMessageBytes).AddFlightServer<OdbcProxyFlightServer>();
        return services;
    }

    /// <summary>Maps the proxy's Flight endpoint.</summary>
    public static WebApplication MapOdbcProxy(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);
        app.MapFlightEndpoint();
        return app;
    }
}
