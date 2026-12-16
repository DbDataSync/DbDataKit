using System.Buffers.Binary;
using System.Collections.Concurrent;

namespace DbDataKit.Sandbox.Relay;

/// <summary>What one frame on a relay's streams says.</summary>
public enum RelayFrameType : byte
{
    /// <summary>The relay inside the container listens; its one byte is the version of the framing it speaks (<see cref="RelayChannel.Version"/>).</summary>
    Ready = 1,

    /// <summary>One end opened a connection; the other end connects it to its own target.</summary>
    Open = 2,

    /// <summary>Bytes of one connection, in either direction.</summary>
    Data = 3,

    /// <summary>One side of a connection ended it; the other side closes its end.</summary>
    Close = 4,
}

/// <summary>Which end of a relay's channel a <see cref="RelayChannel"/> is, which decides the numbers of the connections it opens.</summary>
public enum RelayEnd
{
    /// <summary>The program that starts the relay and holds its standard streams (the sandbox launcher, the host service); it numbers the connections it opens 1, 3, 5 and on.</summary>
    Starter,

    /// <summary>The relay program inside the container; it numbers the connections it opens 2, 4, 6 and on.</summary>
    Relay,
}

/// <summary>
/// Many connections carried over one pair of streams, each byte in a frame: a type (<see cref="RelayFrameType"/>), the connection's number and the
/// length of the bytes that follow, in nine bytes, then at most <see cref="MaxPayload"/> bytes. Either end opens a connection (<see cref="AddAsync"/>)
/// and the other end connects it to its own target (<c>connect</c>), so one channel carries the container's calls out and the starter's calls in.
/// The two ends number the connections they open apart, the starter odd and the relay even, so both can open at once without asking each other.
/// Each end reads what the other sends as untrusted: a frame it does not expect, one longer than <see cref="MaxPayload"/>, an Open for a number the
/// other end does not give or for one that is open, or an Open to an end with no target ends the channel and every connection on it, and a
/// connection the other end opens beyond <c>maxConnections</c> of its own is closed as it opens. The relay's Ready frame names the framing's version, and the starter refuses a
/// relay of another version.
/// Design: docs/sandbox.md#the-relays-framing
/// </summary>
public sealed class RelayChannel : IAsyncDisposable
{
    /// <summary>The most bytes one frame carries.</summary>
    public const int MaxPayload = 64 * 1024;

    /// <summary>The version of the framing this code speaks, carried by the Ready frame. Version 1 carried connections opened inside the container only.</summary>
    public const int Version = 2;

    private const int HeaderBytes = 9;

    private readonly Stream input;
    private readonly Stream output;
    private readonly RelayEnd end;
    private readonly Func<CancellationToken, Task<Stream>>? connect;
    private readonly int maxConnections;
    private readonly SemaphoreSlim writing = new(1, 1);
    private readonly ConcurrentDictionary<uint, Stream> connections = new();
    private readonly List<Task> pumps = [];
    private readonly CancellationTokenSource stop = new();
    private readonly TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Task? reading;
    private uint last;
    // set under the write lock once the channel stops writing: no frame is written after it, so the owner may close the output
    private bool writesEnded;

    /// <param name="input">The frames the other end sends.</param>
    /// <param name="output">Where this end's frames go.</param>
    /// <param name="end">Which end this is: the starter numbers the connections it opens odd, the relay even.</param>
    /// <param name="connect">Opens this end's target for each connection the other end opens (on the launcher's end, the caller's socket); null for an end that takes no connections, where an Open from the other end breaks the channel.</param>
    /// <param name="maxConnections">The most connections the other end may have open at once; one more is closed as it opens. Connections this end opens do not count.</param>
    public RelayChannel(Stream input, Stream output, RelayEnd end, Func<CancellationToken, Task<Stream>>? connect = null, int maxConnections = 64)
    {
        this.input = input;
        this.output = output;
        this.end = end;
        last = end == RelayEnd.Starter ? uint.MaxValue : 0;
        this.connect = connect;
        this.maxConnections = maxConnections;
    }

    /// <summary>Completes when the other end said it is ready (<see cref="RelayFrameType.Ready"/>) in this framing's version; fails when the channel ends first.</summary>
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

    /// <summary>Tells the other end this end is ready, naming the framing's version.</summary>
    public Task SendReadyAsync(CancellationToken cancel) => WriteAsync(RelayFrameType.Ready, 0, new[] { (byte)Version }, cancel);

    /// <summary>Carries a connection opened on this end: the other end connects it to its own target.</summary>
    public async Task AddAsync(Stream connection, CancellationToken cancel)
    {
        uint id;
        do
        {
            // this end's next number of its own parity; 0 is no connection's, and a number still open after the count wrapped is skipped
            id = Interlocked.Add(ref last, 2u);
        }
        while (id == 0 || !connections.TryAdd(id, connection));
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
        // a write is cancelled with the channel too, so ending the channel's writing never waits on a caller's write
        using var linked = cancel.CanBeCanceled && cancel != stop.Token ? CancellationTokenSource.CreateLinkedTokenSource(cancel, stop.Token) : null;
        cancel = linked?.Token ?? (cancel.CanBeCanceled ? cancel : stop.Token);
        await writing.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            if (writesEnded) throw new IOException("The relay's channel has ended, so it writes no more frames.");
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
                if (type == RelayFrameType.Ready) CheckVersion(payload.AsSpan(0, length));
                else if (type != RelayFrameType.Data && length != 0) throw new InvalidDataException($"a {type} frame with bytes");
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
        catch (VersionException e)
        {
            Broken = e.Message;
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

    // version 1 sent a Ready frame with no bytes; a relay of another release says so here, before any connection is carried
    private static void CheckVersion(ReadOnlySpan<byte> payload)
    {
        if (payload.Length > 1) throw new InvalidDataException($"a Ready frame of {payload.Length} bytes; it carries one, the framing's version");
        var version = payload.Length == 0 ? 1 : payload[0];
        if (version != Version)
            throw new VersionException($"The other end of the relay speaks version {version} of the relay's framing and this end version {Version}; the relay program and the program that started it come from different releases.");
    }

    private sealed class VersionException(string message) : Exception(message);

    // the starter's connections are odd, the relay's even
    private bool OpensItself(uint id) => (id % 2 == 1) == (end == RelayEnd.Starter);

    private async Task OpenAsync(uint id)
    {
        if (id == 0 || OpensItself(id) || connections.ContainsKey(id))
            throw new InvalidDataException($"an Open frame for the connection {id}, which is open or not a number the other end gives");
        if (connect is null) throw new InvalidDataException("an Open frame to an end that takes no connections");
        // only the other end's connections count, so connections this end opens never use up what the other end may open
        if (connections.Keys.Count(c => !OpensItself(c)) >= maxConnections)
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

    /// <summary>
    /// Ends the channel's writing: a frame being written is cancelled with the channel, and no frame is written after this returns, not even the
    /// Close of a connection that ends at the same moment. An owner that closes the output before it disposes the channel (to end the relay, or
    /// because a read of its stream does not end when cancelled) calls this first, so the channel never writes into a closed stream.
    /// </summary>
    public async Task EndWritingAsync()
    {
        if (!stop.IsCancellationRequested) await stop.CancelAsync().ConfigureAwait(false);
        await writing.WaitAsync().ConfigureAwait(false);
        try
        {
            writesEnded = true;
        }
        finally
        {
            writing.Release();
        }
    }

    /// <summary>
    /// How an owner ends a channel and the streams it reads and writes: the channel stops writing first, then the streams close, then the channel
    /// is disposed. A Close frame is therefore never written into a closed stream. An error <paramref name="ignorable"/> accepts while a stream
    /// closes (the relay ended with its container already) is dropped.
    /// </summary>
    public static async Task CloseOwnedAsync(RelayChannel? channel, IEnumerable<Stream> streams, Func<Exception, bool> ignorable)
    {
        if (channel is not null) await channel.EndWritingAsync().ConfigureAwait(false);
        foreach (var stream in streams)
        {
            try
            {
                await stream.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception e) when (ignorable(e))
            {
                // the relay ended with its container already
            }
        }
        if (channel is not null) await channel.DisposeAsync().ConfigureAwait(false);
    }

    /// <summary>Ends the channel and every connection on it.</summary>
    public async ValueTask DisposeAsync()
    {
        await EndWritingAsync().ConfigureAwait(false);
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
