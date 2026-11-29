using System.Net;
using System.Net.Sockets;

namespace DbDataGateway.Tests;

/// <summary>
/// Free loopback ports for the listeners of a test's gateway. A port is found by binding port 0 and letting it go, and the system may hand the same
/// port back to the next bind, so two ports asked for one after the other can be equal: a gateway given the same port for two modules refuses its
/// configuration ("The feeds module has its own port; it is the mcp module's here"). A port is therefore handed out once per test process.
/// </summary>
internal static class TestPorts
{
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
}
