using System.Net.Sockets;

namespace DbDataKit.Sandbox.Relay;

/// <summary>
/// The relay inside a container: it listens on a Unix socket in the container and carries every connection made to it over its own standard input
/// and output, which the program that started it reads and writes (<see cref="RelayChannel"/>). In a run's container on wslc these two streams are
/// the container's one way out, and they lead only to the socket the caller named. Given a target, it also connects each connection the starter
/// opens to that Unix socket in the container, on the same streams. It says it is ready once it listens, and it ends when the starter closes its
/// standard input.
/// Design: docs/sandbox.md#the-relays-framing
/// </summary>
public static class ContainerRelay
{
    /// <summary>
    /// Listens on <paramref name="socketPath"/> and relays over <paramref name="input"/> and <paramref name="output"/> until <paramref name="input"/>
    /// ends; connections the starter opens go to the Unix socket <paramref name="target"/>, or break the channel when it is null. Returns the
    /// program's exit code.
    /// </summary>
    public static async Task<int> RunAsync(string socketPath, string? target, Stream input, Stream output, TextWriter error, CancellationToken cancel)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(socketPath)!);
        if (File.Exists(socketPath)) File.Delete(socketPath);
        using var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            listener.Bind(new UnixDomainSocketEndPoint(socketPath));
            listener.Listen(64);
        }
        catch (SocketException e)
        {
            await error.WriteLineAsync($"The relay could not listen on {socketPath}: {e.Message}").ConfigureAwait(false);
            return 2;
        }
        await using var channel = new RelayChannel(input, output, RelayEnd.Relay, target is null ? null : c => ConnectAsync(target, c));
        var reading = channel.Start();
        await channel.SendReadyAsync(cancel).ConfigureAwait(false);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        var accepting = AcceptAsync(listener, channel, stop.Token);
        await reading.ConfigureAwait(false);
        await stop.CancelAsync().ConfigureAwait(false);
        await accepting.ConfigureAwait(false);
        if (channel.Broken is { } broken) await error.WriteLineAsync(broken).ConfigureAwait(false);
        return channel.Broken is null ? 0 : 1;
    }

    private static async Task<Stream> ConnectAsync(string path, CancellationToken cancel)
    {
        var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            await socket.ConnectAsync(new UnixDomainSocketEndPoint(path), cancel).ConfigureAwait(false);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private static async Task AcceptAsync(Socket listener, RelayChannel channel, CancellationToken cancel)
    {
        while (!cancel.IsCancellationRequested)
        {
            try
            {
                var client = await listener.AcceptAsync(cancel).ConfigureAwait(false);
                await channel.AddAsync(new NetworkStream(client, ownsSocket: true), cancel).ConfigureAwait(false);
            }
            catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException or SocketException or IOException)
            {
                // the relay is ending, or one connection could not be carried: that program sees its connection closed
                if (cancel.IsCancellationRequested) return;
            }
        }
    }
}
