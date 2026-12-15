using System.Net.Sockets;

namespace DbDataKit.Host.Tests;

/// <summary>The host API served on a socket of a test's own, as the relay in the container of a service carries it.</summary>
internal static class HostApiSocket
{
    /// <summary>Serves <paramref name="api"/> for the container of <paramref name="service"/> at <paramref name="path"/> until <paramref name="cancel"/>, and returns its endpoint.</summary>
    public static string Serve(HostApi api, string service, string path, CancellationToken cancel)
    {
        var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        listener.Bind(new UnixDomainSocketEndPoint(path));
        listener.Listen();
        _ = Task.Run(async () =>
        {
            using (listener)
                while (true)
                {
                    Socket accepted;
                    try
                    {
                        accepted = await listener.AcceptAsync(cancel);
                    }
                    catch (Exception e) when (e is OperationCanceledException or SocketException or ObjectDisposedException)
                    {
                        return;
                    }
                    _ = Task.Run(async () =>
                    {
                        using var _ = accepted;
                        await using var socket = new NetworkStream(accepted, ownsSocket: false);
                        await using var host = api.Accept(service);
                        try
                        {
                            await Task.WhenAny(socket.CopyToAsync(host, cancel), host.CopyToAsync(socket, cancel));
                        }
                        catch (Exception e) when (e is IOException or OperationCanceledException)
                        {
                            // the client closed its end
                        }
                    }, CancellationToken.None);
                }
        }, CancellationToken.None);
        return "unix:" + path;
    }
}
