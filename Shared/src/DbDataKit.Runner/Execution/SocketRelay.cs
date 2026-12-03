using System.Net.Sockets;

namespace DbDataKit.Runner.Execution;

/// <summary>
/// A Unix socket in a sandboxed run's folder that passes every connection on to the Runner's protocol socket, byte for byte. The run's container has no network and sees only its own folder, so this socket is its one
/// way to the Runner; the run token in each call still decides what the run may do. The socket allows its owner and its group (0660): the sandbox account runs with the caller's group, and no other account reaches the
/// run's folder.
/// </summary>
internal sealed class SocketRelay : IAsyncDisposable
{
    private readonly Socket _listener;
    private readonly string _target;
    private readonly CancellationTokenSource _stop = new();
    private readonly List<Task> _pumps = [];
    private readonly Task _accepting;

    private SocketRelay(Socket listener, string target)
    {
        _listener = listener;
        _target = target;
        _accepting = Task.Run(AcceptAsync);
    }

    /// <summary>Listens on <paramref name="path"/> and relays to the Unix socket <paramref name="target"/>.</summary>
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public static SocketRelay Start(string path, string target)
    {
        var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            listener.Bind(new UnixDomainSocketEndPoint(path));
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.GroupWrite);
            listener.Listen(16);
            return new SocketRelay(listener, target);
        }
        catch
        {
            listener.Dispose();
            throw;
        }
    }

    private async Task AcceptAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            Socket client;
            try
            {
                client = await _listener.AcceptAsync(_stop.Token).ConfigureAwait(false);
            }
            catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException or SocketException)
            {
                // the relay is closing
                return;
            }

            lock (_pumps) _pumps.Add(PumpAsync(client));
        }
    }

    private async Task PumpAsync(Socket client)
    {
        using var upstream = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        await using var inside = new NetworkStream(client, ownsSocket: true);
        try
        {
            await upstream.ConnectAsync(new UnixDomainSocketEndPoint(_target), _stop.Token).ConfigureAwait(false);
            await using var runner = new NetworkStream(upstream, ownsSocket: false);
            var outward = inside.CopyToAsync(runner, _stop.Token);
            var inward = runner.CopyToAsync(inside, _stop.Token);
            await Task.WhenAny(outward, inward).ConfigureAwait(false);
            // one side is done: both sockets close, so the other copy ends too and is awaited here rather than left running
            upstream.Shutdown(SocketShutdown.Both);
            client.Shutdown(SocketShutdown.Both);
            await Task.WhenAll(outward, inward).ConfigureAwait(false);
        }
        catch (Exception e) when (e is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
        {
            // one side closed or the relay is closing: the connection ends, and the task sees its call fail as with any closed socket
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync().ConfigureAwait(false);
        _listener.Dispose();
        await _accepting.ConfigureAwait(false);
        Task[] pumps;
        lock (_pumps) pumps = [.. _pumps];
        await Task.WhenAll(pumps).ConfigureAwait(false);
        _stop.Dispose();
    }
}
