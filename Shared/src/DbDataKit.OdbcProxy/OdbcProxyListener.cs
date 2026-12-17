using System.Net;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using Apache.Arrow.Flight.Server;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.AspNetCore.Server.Kestrel.Https;
using Microsoft.Extensions.DependencyInjection;

namespace DbDataKit.OdbcProxy;

/// <summary>
/// How a host serves the proxy: HTTP/2 over TLS with the proxy's own certificate, which callers pin, and a client certificate required from every
/// caller. The client certificate is not checked against any authority: a caller's credential names the fingerprint of the certificate it must present,
/// and the proxy compares the two on every call. The proxy listens on the machine's addresses, so a container reaches it the way a caller on another
/// machine does, never through a container platform's loopback to the host.
/// Design: docs/odbc-proxy.md#the-protocol
/// </summary>
public static class OdbcProxyListener
{
    /// <summary>The largest message a call may carry.</summary>
    public const int MaxMessageBytes = 64 * 1024 * 1024;

    /// <summary>Listens on <paramref name="port"/> of every address of the machine, or of <paramref name="address"/> when given.</summary>
    public static void Listen(KestrelServerOptions kestrel, int port, X509Certificate2 certificate, IPAddress? address = null)
    {
        ArgumentNullException.ThrowIfNull(certificate);
        Listen(kestrel, port, () => certificate, address);
    }

    /// <summary>As <see cref="Listen(KestrelServerOptions, int, X509Certificate2, IPAddress?)"/>, presenting what <paramref name="certificate"/> answers at each handshake, so a renewed certificate is served without a restart.</summary>
    public static void Listen(KestrelServerOptions kestrel, int port, Func<X509Certificate2?> certificate, IPAddress? address = null)
    {
        ArgumentNullException.ThrowIfNull(kestrel);
        ArgumentNullException.ThrowIfNull(certificate);
        kestrel.AddServerHeader = false;
        kestrel.Limits.MinResponseDataRate = null;
        void Https(ListenOptions listen)
        {
            listen.Protocols = HttpProtocols.Http2;
            listen.UseHttps(new HttpsConnectionAdapterOptions
            {
                ServerCertificateSelector = (_, _) => certificate(),
                SslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                ClientCertificateMode = ClientCertificateMode.RequireCertificate,
                // the certificate's fingerprint is matched against the caller's credential on each call (OdbcProxyGrantValidator); no authority vouches for it
                ClientCertificateValidation = (presented, _, _) => presented is not null,
            });
        }
        if (address is null) kestrel.ListenAnyIP(port, Https);
        else kestrel.Listen(address, port, Https);
    }

    /// <summary>Adds the proxy's Flight server and what it needs: the validator of credentials, the sources and the options.</summary>
    public static IServiceCollection AddOdbcProxy(this IServiceCollection services, OdbcProxyGrantValidator grants, IOdbcProxySources sources, OdbcProxyServerOptions? options = null)
    {
        services.AddSingleton(grants);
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
