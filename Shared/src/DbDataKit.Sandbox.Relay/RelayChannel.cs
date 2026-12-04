using System.Buffers.Binary;
using System.Collections.Concurrent;

namespace DbDataKit.Sandbox.Relay;

/// <summary>What one frame on a relay's streams says.</summary>
public enum RelayFrameType : byte
{
    /// <summary>The relay inside the container listens: the launcher may start the run's command.</summary>
    Ready = 1,

    /// <summary>A program inside the container opened a connection; the launcher connects it to the caller's socket.</summary>
    Open = 2,

    /// <summary>Bytes of one connection, in either direction.</summary>
    Data = 3,

    /// <summary>One side of a connection ended it; the other side closes its end.</summary>
    Close = 4,
}

/// <summary>
/// Many connections carried over one pair of streams, each byte in a frame: a type (<see cref="RelayFrameType"/>), the connection's number and the
/// length of the bytes that follow, in nine bytes, then at most <see cref="MaxPayload"/> bytes. Inside a run's container the relay program accepts
/// connections on a Unix socket and opens each one here (<see cref="AddAsync"/>); on the launcher's side each connection the other side opens is
/// connected to the caller's socket by <c>connect</c>. The launcher's side reads what a run's container sends as untrusted: a frame it does not
/// expect, one longer than <see cref="MaxPayload"/> or a connection number given twice ends the channel and every connection on it, and a
/// connection over <c>maxConnections</c> is closed as it opens.
/// Design: docs/sandbox.md#the-runs-one-channel-on-windows
/// </summary>
public sealed class RelayChannel : IAsyncDisposable
{
    /// <summary>The most bytes one frame carries.</summary>
    public const int MaxPayload = 64 * 1024;

    private const int HeaderBytes = 9;

    private readonly Stream input;
    private readonly Stream output;
    private readonly Func<CancellationToken, Task<Stream>>? connect;
    private readonly int maxConnections;
    private readonly SemaphoreSlim writing = new(1, 1);
    private readonly ConcurrentDictionary<uint, Stream> connections = new();
    private readonly List<Task> pumps = [];
    private readonly CancellationTokenSource stop = new();
    private readonly TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Task? reading;
    private uint next;

    /// <param name="input">The frames the other side sends.</param>
    /// <param name="output">Where this side's frames go.</param>
    /// <param name="connect">On the launcher's side, opens the connection to the caller's socket for each connection the other side opens; null inside the container, where only <see cref="AddAsync"/> opens one.</param>
    /// <param name="maxConnections">The most connections open at once; one more is closed as it opens.</param>
    public RelayChannel(Stream input, Stream output, Func<CancellationToken, Task<Stream>>? connect = null, int maxConnections = 64)
    {
        this.input = input;
        this.output = output;
        this.connect = connect;
        this.maxConnections = maxConnections;
    }

    /// <summary>Completes when the other side said it is ready (<see cref="RelayFrameType.Ready"/>); fails when the channel ends first.</summary>
    public Task Ready => ready.Task;

    /// <summary>Why the channel ended, when it ended on a frame it did not take or on a broken stream; null while it runs or when it ended cleanly.</summary>
    public string? Broken { get; private set; }

    /// <summary>The connections open now.</summary>
    public int OpenConnections => connections.Count;

    /// <summary>Starts reading the other side's frames; the task ends when its stream ends or the channel is disposed.</summary>
    public Task Start()
    {
        reading ??= Task.Run(ReadAsync);
        return reading;
    }

    /// <summary>Tells the other side this side is ready.</summary>
    public Task SendReadyAsync(CancellationToken cancel) => WriteAsync(RelayFrameType.Ready, 0, ReadOnlyMemory<byte>.Empty, cancel);

    /// <summary>Carries a connection accepted on this side: the other side connects it to its own target.</summary>
    public async Task AddAsync(Stream connection, CancellationToken cancel)
    {
        var id = Interlocked.Increment(ref next);
        connections[id] = connection;
        try
        {
            await WriteAsync(RelayFrameType.Open, id, ReadOnlyMemory<byte>.Empty, cancel).ConfigureAwait(false);
        }
        catch
        {
            connections.TryRemove(id, out _);
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
        Pump(id, connection);
    }

    private void Pump(uint id, Stream connection)
    {
        lock (pumps)
        {
            pumps.RemoveAll(p => p.IsCompleted);
            pumps.Add(Task.Run(() => PumpAsync(id, connection)));
        }
    }

    // what one connection sends goes to the other side in Data frames; when it ends, a Close frame says so
    private async Task PumpAsync(uint id, Stream connection)
    {
        var buffer = new byte[MaxPayload];
        try
        {
            while (true)
            {
                var n = await connection.ReadAsync(buffer, stop.Token).ConfigureAwait(false);
                if (n == 0) break;
                await WriteAsync(RelayFrameType.Data, id, buffer.AsMemory(0, n), stop.Token).ConfigureAwait(false);
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or OperationCanceledException or System.Net.Sockets.SocketException)
        {
            // the connection or the channel closed; the other side hears of it below, or the channel is ending
        }
        catch (Exception e)
        {
            // a stream that fails with another error (a COM error of a Windows stream) breaks the channel; the error is kept as its reason
            Broken ??= $"The relay's channel broke ({e.GetType().Name}): {e.Message}";
            await StopAsync().ConfigureAwait(false);
        }
        await EndAsync(id, tell: true).ConfigureAwait(false);
    }

    private async Task EndAsync(uint id, bool tell)
    {
        if (!connections.TryRemove(id, out var connection)) return;
        await connection.DisposeAsync().ConfigureAwait(false);
        if (!tell || stop.IsCancellationRequested) return;
        try
        {
            await WriteAsync(RelayFrameType.Close, id, ReadOnlyMemory<byte>.Empty, stop.Token).ConfigureAwait(false);
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or OperationCanceledException)
        {
            // the channel itself is closing: the other side closes every connection with it
        }
    }

    private async Task WriteAsync(RelayFrameType type, uint id, ReadOnlyMemory<byte> payload, CancellationToken cancel)
    {
        var header = new byte[HeaderBytes];
        header[0] = (byte)type;
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(1), id);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(5), payload.Length);
        await writing.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            await output.WriteAsync(header, cancel).ConfigureAwait(false);
            if (payload.Length > 0) await output.WriteAsync(payload, cancel).ConfigureAwait(false);
            await output.FlushAsync(cancel).ConfigureAwait(false);
        }
        finally
        {
            writing.Release();
        }
    }

    private async Task ReadAsync()
    {
        var header = new byte[HeaderBytes];
        var payload = new byte[MaxPayload];
        try
        {
            while (!stop.IsCancellationRequested)
            {
                if (!await FillAsync(header).ConfigureAwait(false)) break;
                var type = (RelayFrameType)header[0];
                var id = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(1));
                var length = BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(5));
                if (length < 0 || length > MaxPayload) throw new InvalidDataException($"a frame of {length} bytes; a frame carries at most {MaxPayload}");
                if (length > 0 && !await FillAsync(payload.AsMemory(0, length)).ConfigureAwait(false))
                    throw new EndOfStreamException();
                if (type != RelayFrameType.Data && length != 0) throw new InvalidDataException($"a {type} frame with bytes");
                switch (type)
                {
                    case RelayFrameType.Ready:
                        ready.TrySetResult();
                        break;
                    case RelayFrameType.Open:
                        await OpenAsync(id).ConfigureAwait(false);
                        break;
                    case RelayFrameType.Data:
                        if (connections.TryGetValue(id, out var connection))
                        {
                            try
                            {
                                await connection.WriteAsync(payload.AsMemory(0, length), stop.Token).ConfigureAwait(false);
                                await connection.FlushAsync(stop.Token).ConfigureAwait(false);
                            }
                            catch (Exception e) when (e is IOException or ObjectDisposedException or System.Net.Sockets.SocketException)
                            {
                                // that connection ended on this side; the other side hears of it
                                await EndAsync(id, tell: true).ConfigureAwait(false);
                            }
                        }
                        break;
                    case RelayFrameType.Close:
                        await EndAsync(id, tell: false).ConfigureAwait(false);
                        break;
                    default:
                        throw new InvalidDataException($"a frame of the unknown type {header[0]}");
                }
            }
        }
        catch (EndOfStreamException)
        {
            Broken = "The relay's channel ended inside a frame.";
        }
        catch (InvalidDataException e)
        {
            Broken = "The relay's channel sent " + e.Message + ".";
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or OperationCanceledException)
        {
            if (!stop.IsCancellationRequested) Broken = "The relay's channel broke: " + e.Message;
        }
        catch (Exception e)
        {
            // a stream that fails with another error (a COM error of a Windows stream) ends the channel too, with the error as its reason
            Broken = $"The relay's channel broke ({e.GetType().Name}): {e.Message}";
        }
        ready.TrySetException(new IOException(Broken ?? "The relay's channel ended before the relay was ready."));
        await StopAsync().ConfigureAwait(false);
    }

    private async Task OpenAsync(uint id)
    {
        if (connect is null) throw new InvalidDataException("an Open frame to the side that accepts connections");
        if (id == 0 || connections.ContainsKey(id)) throw new InvalidDataException($"an Open frame for the connection {id}, which is open or not a number a connection takes");
        if (connections.Count >= maxConnections)
        {
            await WriteAsync(RelayFrameType.Close, id, ReadOnlyMemory<byte>.Empty, stop.Token).ConfigureAwait(false);
            return;
        }
        Stream target;
        try
        {
            target = await connect(stop.Token).ConfigureAwait(false);
        }
        catch (Exception e) when (e is IOException or System.Net.Sockets.SocketException or UnauthorizedAccessException or InvalidOperationException)
        {
            // the caller's socket did not answer: the program inside sees its connection closed
            await WriteAsync(RelayFrameType.Close, id, ReadOnlyMemory<byte>.Empty, stop.Token).ConfigureAwait(false);
            return;
        }
        connections[id] = target;
        Pump(id, target);
    }

    private async Task<bool> FillAsync(Memory<byte> buffer)
    {
        var read = 0;
        while (read < buffer.Length)
        {
            var n = await input.ReadAsync(buffer[read..], stop.Token).ConfigureAwait(false);
            if (n == 0) return read == 0 ? false : throw new EndOfStreamException();
            read += n;
        }
        return true;
    }

    private async Task StopAsync()
    {
        if (!stop.IsCancellationRequested) await stop.CancelAsync().ConfigureAwait(false);
        foreach (var id in connections.Keys) await EndAsync(id, tell: false).ConfigureAwait(false);
    }

    /// <summary>Ends the channel and every connection on it.</summary>
    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        if (reading is { } r)
        {
            try
            {
                await r.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // the read ended with the channel
            }
        }
        Task[] running;
        lock (pumps) running = [.. pumps];
        await Task.WhenAll(running).ConfigureAwait(false);
    }
}
