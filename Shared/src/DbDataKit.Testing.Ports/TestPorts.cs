using System.Net;
using System.Net.Sockets;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Connections;

namespace DbDataKit.Testing;

/// <summary>
/// Ports for the hosts a test starts.
/// <para>
/// A host whose port the test does not need before it starts is given port 0 and the test reads the bound port back from it (Kestrel's
/// <c>IServerAddressesFeature</c>, <c>app.Urls</c>, a <c>TcpListener</c>'s <c>LocalEndpoint</c>). A host whose ports must be known before it
/// starts (written into its settings, its state or another host's settings) takes them from <see cref="Free"/> and starts through
/// <see cref="StartAsync(Func{WebApplication})"/>, or <see cref="StartHttpListener"/> for an <see cref="HttpListener"/>, which cannot bind port 0.
/// </para>
/// <para>
/// A port from <see cref="Free"/> is free only when it is handed out: another process or another test can bind it before the host does, and the
/// host then fails to start with "address already in use". The start methods build the host again on new ports when that happens, up to
/// <see cref="Attempts"/> times. <see cref="Free"/> hands out ports below the range the system takes the local ports of outgoing connections and
/// of port-0 binds from (32768 and up on Linux, 49152 and up on Windows), so a client connection never holds one, and hands each out once per
/// process, so two hosts of one test never share one.
/// </para>
/// </summary>
public static class TestPorts
{
    /// <summary>How many times a start method builds a host before it lets an "address already in use" through.</summary>
    public const int Attempts = 5;

    /// <summary>The first port <see cref="Free"/> hands out.</summary>
    public const int First = 20000;

    /// <summary>The port after the last one <see cref="Free"/> hands out.</summary>
    public const int Last = 30000;

    private static readonly object Gate = new();
    private static readonly HashSet<int> HandedOut = [];
    private static int next = First + Random.Shared.Next(Last - First);

    /// <summary>A loopback port between <see cref="First"/> and <see cref="Last"/> that is free now and that this process has not handed out before.</summary>
    public static int Free()
    {
        lock (Gate)
        {
            for (var tried = 0; tried < Last - First; tried++)
            {
                var port = next;
                next = next + 1 >= Last ? First : next + 1;
                if (!HandedOut.Contains(port) && IsFree(port))
                {
                    HandedOut.Add(port);
                    return port;
                }
            }
        }

        throw new InvalidOperationException($"No free loopback port between {First} and {Last} that this process has not handed out.");
    }

    private static bool IsFree(int port)
    {
        try
        {
            var probe = new TcpListener(IPAddress.Loopback, port);
            probe.Start();
            probe.Stop();
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
    }

    /// <summary>
    /// Builds a host with <paramref name="build"/> and starts it. <paramref name="build"/> takes its ports from <see cref="Free"/> each time it is
    /// called (and writes anything that names them, such as a sign-in callback, again), because a start that fails since one of them was taken in
    /// the meantime builds the host again, up to <see cref="Attempts"/> times. A host that fails to start is disposed; any other failure, and the
    /// last "address already in use", reaches the test unchanged.
    /// </summary>
    public static Task<WebApplication> StartAsync(Func<WebApplication> build) =>
        StartAsync(build, app => app.StartAsync(), app => app.DisposeAsync());

    /// <summary>
    /// <see cref="StartAsync(Func{WebApplication})"/> for any host: <paramref name="build"/> makes it on new ports, <paramref name="start"/> starts
    /// it, and <paramref name="dispose"/> cleans up one that failed to start.
    /// </summary>
    public static async Task<T> StartAsync<T>(Func<T> build, Func<T, Task> start, Func<T, ValueTask> dispose)
    {
        for (var attempt = 1; ; attempt++)
        {
            var host = build();
            try
            {
                await start(host).ConfigureAwait(false);
                return host;
            }
            catch (Exception failure)
            {
                try
                {
                    await dispose(host).ConfigureAwait(false);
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

    /// <summary>
    /// Starts an <see cref="HttpListener"/> on a port from <see cref="Free"/>, with the prefix <paramref name="prefix"/> makes of the port
    /// (<c>port => $"http://127.0.0.1:{port}/"</c>); a port taken in the meantime is replaced by a new one, up to <see cref="Attempts"/> times.
    /// </summary>
    public static (HttpListener Listener, int Port) StartHttpListener(Func<int, string> prefix)
    {
        for (var attempt = 1; ; attempt++)
        {
            var port = Free();
            var listener = new HttpListener();
            listener.Prefixes.Add(prefix(port));
            try
            {
                listener.Start();
                return (listener, port);
            }
            catch (HttpListenerException failure) when (attempt < Attempts)
            {
                // the managed listener says "address already in use" in words that differ by system, and a refused prefix is not retried forever
                try { listener.Close(); }
                catch (ObjectDisposedException cleanup) { throw new AggregateException("The listener failed to start, and closing it failed too.", failure, cleanup); }
            }
        }
    }

    /// <summary>
    /// A loopback port nothing answers on, for a test of a call to an address that does not answer: a socket bound to port 0 that never listens, so
    /// a connection to it is refused, and the system does not hand the port to another bind of port 0 until the test disposes the socket.
    /// </summary>
    public static Socket Unanswered(out int port)
    {
        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        socket.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        port = ((IPEndPoint)socket.LocalEndPoint!).Port;
        return socket;
    }

    /// <summary>Whether a host's start failed because a port it was given is bound by something else (Kestrel's <c>AddressInUseException</c> or the socket's own error).</summary>
    public static bool IsAddressInUse(Exception failure) => failure switch
    {
        AddressInUseException or SocketException { SocketErrorCode: SocketError.AddressAlreadyInUse } => true,
        AggregateException aggregate => aggregate.InnerExceptions.Any(IsAddressInUse),
        _ => failure.InnerException is { } inner && IsAddressInUse(inner),
    };
}
