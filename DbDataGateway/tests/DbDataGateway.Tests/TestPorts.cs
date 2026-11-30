using System.Net;
using System.Net.Sockets;
using Microsoft.AspNetCore.Connections;

namespace DbDataGateway.Tests;

/// <summary>
/// Ports for the listeners of a test's gateway.
/// <para>
/// A host with one listener whose port the test does not need before the start is given port 0 and reads the bound port back from the server
/// (<c>IServerAddressesFeature</c>, as <c>GatewayFixture</c> does). A host whose ports must be known before it starts (a module of its own, a
/// public address or a sign-in callback written into its settings or its state) takes them from <see cref="Free"/> and starts through
/// <see cref="StartAsync"/>.
/// </para>
/// <para>
/// A port from <see cref="Free"/> is found by binding port 0 and letting it go, so it is free only at that moment: the system hands ports for port 0
/// out of the same range it takes the local port of every outgoing connection from (on Windows, one port after the other), and another connection
/// or another process can take it before the host binds it. The host then fails to start with "address already in use", and
/// <see cref="StartAsync"/> builds it again with new ports. Within one process the system may also hand the same port to two binds one after the
/// other, and a gateway given the same port for two modules refuses its configuration ("The feeds module has its own port; it is the mcp module's
/// here"), so <see cref="Free"/> hands a port out once per test process.
/// </para>
/// </summary>
internal static class TestPorts
{
    /// <summary>How many times <see cref="StartAsync"/> builds a host before it lets an "address already in use" through.</summary>
    public const int Attempts = 5;

    private static readonly HashSet<int> HandedOut = [];

    /// <summary>A free loopback port that this process has not handed out before.</summary>
    public static int Free()
    {
        while (true)
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            lock (HandedOut) if (HandedOut.Add(port)) return port;
        }
    }

    /// <summary>
    /// Builds a host with <paramref name="build"/> and starts it. <paramref name="build"/> takes its ports from <see cref="Free"/> each time it is
    /// called (and writes anything that names them, such as a sign-in callback, again), because a start that fails since one of them was taken in
    /// the meantime builds the host again, up to <see cref="Attempts"/> times. A host that fails to start is disposed; any other failure, and the
    /// last "address already in use", reaches the test unchanged.
    /// </summary>
    public static async Task<WebApplication> StartAsync(Func<WebApplication> build)
    {
        for (var attempt = 1; ; attempt++)
        {
            var app = build();
            try
            {
                await app.StartAsync();
                return app;
            }
            catch (Exception failure)
            {
                try
                {
                    await app.DisposeAsync();
                }
                catch (Exception cleanup)
                {
                    throw new AggregateException("The host failed to start, and disposing it failed too.", failure, cleanup);
                }
                if (attempt < Attempts && IsAddressInUse(failure)) continue;
                throw;
            }
        }
    }

    /// <summary>Whether a host's start failed because a port it was given is bound by something else (Kestrel's <c>AddressInUseException</c> or the socket's own error).</summary>
    public static bool IsAddressInUse(Exception failure) => failure switch
    {
        AddressInUseException or SocketException { SocketErrorCode: SocketError.AddressAlreadyInUse } => true,
        AggregateException aggregate => aggregate.InnerExceptions.Any(IsAddressInUse),
        _ => failure.InnerException is { } inner && IsAddressInUse(inner),
    };
}
