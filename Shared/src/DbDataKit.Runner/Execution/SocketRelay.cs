using System.IO.Pipes;
using System.Net.Sockets;
using DbDataKit.Runner.Protocol;

namespace DbDataKit.Runner.Execution;

/// <summary>
/// A Unix socket in a sandboxed run's folder that passes every connection on to the Runner's protocol endpoint, byte for byte. The run's container has no network and sees only its own folder, so this socket is its one
/// way to the Runner; the run token in each call still decides what the run may do. On Linux the socket allows its owner and its group (0660): the sandbox account runs with the caller's group, and no other account
/// reaches the run's folder. On Windows the socket keeps the run folder's access list (the launcher's account and the Runner's), and the launcher's relay connects to it for the run (docs/sandbox.md, "The run's one
/// channel on Windows"); the Runner's endpoint there is its named pipe.
/// </summary>
internal sealed class SocketRelay : IAsyncDisposable
{
    private readonly Socket _listener;
    private readonly RunnerEndpoint _target;
    private readonly CancellationTokenSource _stop = new();
    private readonly List<Task> _pumps = [];
    private readonly Task _accepting;

    private SocketRelay(Socket listener, RunnerEndpoint target)
    {
        _listener = listener;
        _target = target;
        _accepting = Task.Run(AcceptAsync);
    }

    /// <summary>Listens on <paramref name="path"/> and relays to the Runner's endpoint <paramref name="target"/>.</summary>
    public static SocketRelay Start(string path, RunnerEndpoint target)
    {
        var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            listener.Bind(new UnixDomainSocketEndPoint(path));
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.GroupWrite);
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
        await using var inside = new NetworkStream(client, ownsSocket: true);
        try
        {
            await using var runner = await ConnectAsync().ConfigureAwait(false);
            var outward = inside.CopyToAsync(runner, _stop.Token);
            var inward = runner.CopyToAsync(inside, _stop.Token);
            await Task.WhenAny(outward, inward).ConfigureAwait(false);
            // one side is done: both ends close, so the other copy ends too and is awaited here rather than left running
            await runner.DisposeAsync().ConfigureAwait(false);
            client.Shutdown(SocketShutdown.Both);
            await Task.WhenAll(outward, inward).ConfigureAwait(false);
        }
        catch (Exception e) when (e is IOException or SocketException or OperationCanceledException or ObjectDisposedException or UnauthorizedAccessException)
        {
            // one side closed or the relay is closing: the connection ends, and the task sees its call fail as with any closed socket
        }
    }

    // the Runner's endpoint: its Unix socket, or its named pipe on Windows
    private async Task<Stream> ConnectAsync()
    {
        if (_target.Kind == RunnerEndpointKind.NamedPipe)
        {
            var pipe = new NamedPipeClientStream(".", _target.Address, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            try
            {
                await pipe.ConnectAsync(_stop.Token).ConfigureAwait(false);
                return pipe;
            }
            catch
            {
                await pipe.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }

        var upstream = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            await upstream.ConnectAsync(new UnixDomainSocketEndPoint(_target.Address), _stop.Token).ConfigureAwait(false);
            return new NetworkStream(upstream, ownsSocket: true);
        }
        catch
        {
            upstream.Dispose();
            throw;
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
