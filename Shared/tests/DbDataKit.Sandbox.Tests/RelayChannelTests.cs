using System.IO.Pipelines;
using System.Net.Sockets;
using DbDataKit.Sandbox.Relay;

namespace DbDataKit.Sandbox.Tests;

/// <summary>
/// The relay of a run on wslc, without wslc: the relay that runs inside the container (<see cref="ContainerRelay"/>) and the launcher's side of its
/// channel, joined by two in-memory pipes where wslc gives the relay's standard input and output. A program connects to the relay's socket and
/// reaches the caller's socket through the launcher; what the container sends is checked, and a frame the launcher does not take ends the channel.
/// </summary>
public sealed class RelayChannelTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("relay-").FullName;

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        try { Directory.Delete(root, recursive: true); }
        catch (IOException) { /* a socket file the system still holds */ }
    }

    // the caller's socket: it answers each line with the line in upper case, so a test sees its bytes went there and back
    private (Socket Listener, Task Serving) Caller(string path, CancellationToken stop)
    {
        var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        listener.Bind(new UnixDomainSocketEndPoint(path));
        listener.Listen();
        return (listener, Task.Run(async () =>
        {
            var served = new List<Task>();
            while (!stop.IsCancellationRequested)
            {
                Socket client;
                try { client = await listener.AcceptAsync(stop); }
                catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException or SocketException) { break; }
                served.Add(Task.Run(async () =>
                {
                    using var stream = new NetworkStream(client, ownsSocket: true);
                    using var reader = new StreamReader(stream);
                    await using var writer = new StreamWriter(stream) { AutoFlush = true };
                    while (await reader.ReadLineAsync(stop) is { } line) await writer.WriteLineAsync(line.ToUpperInvariant());
                }, CancellationToken.None));
            }
            await Task.WhenAll(served).WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None).ContinueWith(_ => { }, TaskScheduler.Default);
        }, CancellationToken.None));
    }

    private static async Task<Stream> ConnectUnix(string path, CancellationToken cancel)
    {
        var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        await socket.ConnectAsync(new UnixDomainSocketEndPoint(path), cancel);
        return new NetworkStream(socket, ownsSocket: true);
    }

    private static async Task<Stream> ConnectWhenListening(string path)
    {
        for (var i = 0; ; i++)
        {
            try { return await ConnectUnix(path, Cancel); }
            catch (SocketException) when (i < 100) { await Task.Delay(50, Cancel); }
        }
    }

    [Fact]
    public async Task Connections_inside_the_container_reach_the_caller_s_socket_through_the_launcher_and_back()
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Cancel);
        var callerSocket = Path.Combine(root, "runner.sock");
        var (listener, serving) = Caller(callerSocket, stop.Token);
        var toContainer = new Pipe();
        var fromContainer = new Pipe();
        var inside = Path.Combine(root, "inside", "relay.sock");
        var relay = ContainerRelay.RunAsync(inside, toContainer.Reader.AsStream(), fromContainer.Writer.AsStream(), TextWriter.Null, Cancel);
        await using (var launcher = new RelayChannel(fromContainer.Reader.AsStream(), toContainer.Writer.AsStream(), c => ConnectUnix(callerSocket, c)))
        {
            _ = launcher.Start();
            await launcher.Ready.WaitAsync(TimeSpan.FromSeconds(10), Cancel);

            // two connections at once, each with its own answers
            var answers = await Task.WhenAll(Enumerable.Range(1, 2).Select(async n =>
            {
                await using var stream = await ConnectWhenListening(inside);
                using var reader = new StreamReader(stream);
                await using var writer = new StreamWriter(stream) { AutoFlush = true };
                var lines = new List<string>();
                foreach (var word in new[] { "orders", "batch " + n, new string('x', RelayChannel.MaxPayload * 2) })
                {
                    await writer.WriteLineAsync(word);
                    lines.Add((await reader.ReadLineAsync(Cancel))!);
                }
                return lines;
            }));

            Assert.Equal(["ORDERS", "BATCH 1", new string('X', RelayChannel.MaxPayload * 2)], answers[0]);
            Assert.Equal("BATCH 2", answers[1][1]);
            Assert.Null(launcher.Broken);
        }
        // the launcher closed the relay's standard input: the relay ends
        await toContainer.Writer.CompleteAsync();
        Assert.Equal(0, await relay.WaitAsync(TimeSpan.FromSeconds(10), Cancel));
        await stop.CancelAsync();
        listener.Dispose();
        await serving;
    }

    [Fact]
    public async Task A_connection_the_caller_s_socket_refuses_is_closed_inside_the_container()
    {
        var toContainer = new Pipe();
        var fromContainer = new Pipe();
        var inside = Path.Combine(root, "inside", "relay.sock");
        var relay = ContainerRelay.RunAsync(inside, toContainer.Reader.AsStream(), fromContainer.Writer.AsStream(), TextWriter.Null, Cancel);
        await using var launcher = new RelayChannel(fromContainer.Reader.AsStream(), toContainer.Writer.AsStream(), c => ConnectUnix(Path.Combine(root, "nobody.sock"), c));
        _ = launcher.Start();
        await launcher.Ready.WaitAsync(TimeSpan.FromSeconds(10), Cancel);

        await using var stream = await ConnectWhenListening(inside);
        var read = await stream.ReadAsync(new byte[16], Cancel).AsTask().WaitAsync(TimeSpan.FromSeconds(10), Cancel);

        Assert.Equal(0, read);
        Assert.Null(launcher.Broken);
        await toContainer.Writer.CompleteAsync();
        await relay.WaitAsync(TimeSpan.FromSeconds(10), Cancel);
    }

    [Theory]
    [InlineData(new byte[] { 3, 0, 0, 0, 1, 0, 1, 0, 1 }, "The relay's channel sent a frame of 65537 bytes; a frame carries at most 65536.")]
    [InlineData(new byte[] { 9, 0, 0, 0, 1, 0, 0, 0, 0 }, "The relay's channel sent a frame of the unknown type 9.")]
    [InlineData(new byte[] { 2, 0, 0, 0, 0, 0, 0, 0, 0 }, "The relay's channel sent an Open frame for the connection 0, which is open or not a number a connection takes.")]
    [InlineData(new byte[] { 1, 0, 0, 0, 0, 0, 0, 0, 2, 0, 0 }, "The relay's channel sent a Ready frame with bytes.")]
    [InlineData(new byte[] { 3, 0, 0, 0, 1 }, "The relay's channel ended inside a frame.")]
    public async Task A_frame_the_launcher_does_not_take_ends_the_channel_naming_it(byte[] sent, string broken)
    {
        var fromContainer = new MemoryStream(sent);
        await using var launcher = new RelayChannel(fromContainer, Stream.Null, _ => throw new InvalidOperationException("no connection is opened"));

        await launcher.Start().WaitAsync(TimeSpan.FromSeconds(10), Cancel);

        Assert.Equal(broken, launcher.Broken);
        await Assert.ThrowsAsync<IOException>(() => launcher.Ready);
    }

    [Fact]
    public async Task The_same_connection_opened_twice_ends_the_channel_and_closes_the_first()
    {
        var callerSocket = Path.Combine(root, "runner.sock");
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Cancel);
        var (listener, serving) = Caller(callerSocket, stop.Token);
        var open = new byte[] { 2, 0, 0, 0, 7, 0, 0, 0, 0 };
        var opened = 0;
        await using var launcher = new RelayChannel(new MemoryStream([.. open, .. open]), Stream.Null, async c =>
        {
            Interlocked.Increment(ref opened);
            return await ConnectUnix(callerSocket, c);
        });

        await launcher.Start().WaitAsync(TimeSpan.FromSeconds(10), Cancel);

        Assert.Equal("The relay's channel sent an Open frame for the connection 7, which is open or not a number a connection takes.", launcher.Broken);
        Assert.Equal(1, opened);
        Assert.Equal(0, launcher.OpenConnections);
        await stop.CancelAsync();
        listener.Dispose();
        await serving;
    }

    [Fact]
    public async Task A_connection_over_the_most_is_closed_as_it_opens_and_never_reaches_the_caller()
    {
        var callerSocket = Path.Combine(root, "runner.sock");
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Cancel);
        var (listener, serving) = Caller(callerSocket, stop.Token);
        var opens = new MemoryStream();
        for (byte id = 1; id <= 3; id++) opens.Write([2, 0, 0, 0, id, 0, 0, 0, 0]);
        opens.Position = 0;
        var back = new MemoryStream();
        var opened = 0;
        var launcher = new RelayChannel(opens, back, async c =>
        {
            Interlocked.Increment(ref opened);
            return await ConnectUnix(callerSocket, c);
        }, maxConnections: 2);

        await launcher.Start().WaitAsync(TimeSpan.FromSeconds(10), Cancel);
        await launcher.DisposeAsync();

        Assert.Null(launcher.Broken);
        Assert.Equal(2, opened);
        Assert.Contains(Convert.ToHexString([4, 0, 0, 0, 3, 0, 0, 0, 0]), Convert.ToHexString(back.ToArray()), StringComparison.Ordinal);
        await stop.CancelAsync();
        listener.Dispose();
        await serving;
    }

    [Fact]
    public async Task Inside_the_container_an_open_from_the_launcher_is_refused()
    {
        await using var inside = new RelayChannel(new MemoryStream([2, 0, 0, 0, 1, 0, 0, 0, 0]), Stream.Null);

        await inside.Start().WaitAsync(TimeSpan.FromSeconds(10), Cancel);

        Assert.Equal("The relay's channel sent an Open frame to the side that accepts connections.", inside.Broken);
    }

    [Fact]
    public async Task A_stream_that_fails_with_another_error_ends_the_channel_naming_the_error_and_closes_cleanly()
    {
        await using var launcher = new RelayChannel(new FailingStream(), Stream.Null, _ => throw new InvalidOperationException("no connection is opened"));

        await launcher.Start().WaitAsync(TimeSpan.FromSeconds(10), Cancel);

        Assert.Equal("The relay's channel broke (COMException): the projection failed", launcher.Broken);
        await Assert.ThrowsAsync<IOException>(() => launcher.Ready);
        await launcher.DisposeAsync();
    }

    // a read stream that fails the way a Windows stream of the WinRT projection does
    private sealed class FailingStream : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new System.Runtime.InteropServices.COMException("the projection failed", unchecked((int)0x80004005));
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            ValueTask.FromException<int>(new System.Runtime.InteropServices.COMException("the projection failed", unchecked((int)0x80004005)));
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
