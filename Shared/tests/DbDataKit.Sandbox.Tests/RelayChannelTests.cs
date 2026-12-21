using System.IO.Pipelines;
using System.Net.Sockets;
using DbDataKit.Sandbox.Relay;

namespace DbDataKit.Sandbox.Tests;

/// <summary>
/// The relay of a run on wslc, without wslc: the relay that runs inside the container (<see cref="ContainerRelay"/>) and the launcher's side of its
/// channel, joined by two in-memory pipes where wslc gives the relay's standard input and output. A program connects to the relay's socket and
/// reaches the caller's socket through the launcher, and the launcher opens connections to a socket inside the container on the same channel;
/// what the other end sends is checked, and a frame an end does not take ends the channel.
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
    private (Socket Listener, Task Serving) Caller(string path, CancellationToken stop) => Server(path, line => line.ToUpperInvariant(), stop);

    // a socket that answers each line with what answer makes of it
    private static (Socket Listener, Task Serving) Server(string path, Func<string, string> answer, CancellationToken stop)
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
                    while (await reader.ReadLineAsync(stop) is { } line) await writer.WriteLineAsync(answer(line));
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
    public async Task After_its_writing_ends_a_channel_writes_nothing_so_its_owner_may_close_the_output_while_a_connection_ends()
    {
        var input = new Pipe();
        var output = new Pipe();
        var channel = new RelayChannel(input.Reader.AsStream(), output.Writer.AsStream(), RelayEnd.Starter);
        _ = channel.Start();
        // a connection this end opened, as the host opens one into a container: its other half is what the host's caller holds
        using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        using var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        var path = Path.Combine(root, "pair.sock");
        listener.Bind(new UnixDomainSocketEndPoint(path));
        listener.Listen();
        var accepting = listener.AcceptAsync(Cancel);
        await socket.ConnectAsync(new UnixDomainSocketEndPoint(path), Cancel);
        using var theirs = await accepting;
        await channel.AddAsync(new NetworkStream(theirs, ownsSocket: false), Cancel);
        var opened = await output.Reader.ReadAsync(Cancel);
        Assert.Equal((byte)RelayFrameType.Open, opened.Buffer.FirstSpan[0]);
        output.Reader.AdvanceTo(opened.Buffer.End);

        // the owner ends the channel's writing, then closes its output: a pipe's writer refuses a write after that with InvalidOperationException
        await channel.EndWritingAsync();
        await output.Writer.CompleteAsync();
        // the connection ends at that moment: its Close is not written into the closed output
        socket.Shutdown(SocketShutdown.Both);
        socket.Close();
        // a connection opened after the end is refused, not written
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => channel.AddAsync(new MemoryStream(), Cancel));
        await input.Writer.CompleteAsync();

        await channel.DisposeAsync();
        Assert.Null(channel.Broken);
        Assert.Equal(0, channel.OpenConnections);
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
        var relay = ContainerRelay.RunAsync(inside, null, toContainer.Reader.AsStream(), fromContainer.Writer.AsStream(), TextWriter.Null, Cancel);
        await using (var launcher = new RelayChannel(fromContainer.Reader.AsStream(), toContainer.Writer.AsStream(), RelayEnd.Starter, c => ConnectUnix(callerSocket, c)))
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
        var relay = ContainerRelay.RunAsync(inside, null, toContainer.Reader.AsStream(), fromContainer.Writer.AsStream(), TextWriter.Null, Cancel);
        await using var launcher = new RelayChannel(fromContainer.Reader.AsStream(), toContainer.Writer.AsStream(), RelayEnd.Starter, c => ConnectUnix(Path.Combine(root, "nobody.sock"), c));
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
    [InlineData(new byte[] { 2, 0, 0, 0, 0, 0, 0, 0, 0 }, "The relay's channel sent an Open frame for the connection 0, which is open or not a number the other end gives.")]
    [InlineData(new byte[] { 2, 0, 0, 0, 3, 0, 0, 0, 0 }, "The relay's channel sent an Open frame for the connection 3, which is open or not a number the other end gives.")]
    [InlineData(new byte[] { 4, 0, 0, 0, 2, 0, 0, 0, 1, 0 }, "The relay's channel sent a Close frame with bytes.")]
    [InlineData(new byte[] { 1, 0, 0, 0, 0, 0, 0, 0, 2, 0, 0 }, "The relay's channel sent a Ready frame of 2 bytes; it carries one, the framing's version.")]
    [InlineData(new byte[] { 1, 0, 0, 0, 0, 0, 0, 0, 0 }, "The other end of the relay speaks version 1 of the relay's framing and this end version 2; the relay program and the program that started it come from different releases.")]
    [InlineData(new byte[] { 1, 0, 0, 0, 0, 0, 0, 0, 1, 3 }, "The other end of the relay speaks version 3 of the relay's framing and this end version 2; the relay program and the program that started it come from different releases.")]
    [InlineData(new byte[] { 3, 0, 0, 0, 1 }, "The relay's channel ended inside a frame.")]
    public async Task A_frame_the_launcher_does_not_take_ends_the_channel_naming_it(byte[] sent, string broken)
    {
        var fromContainer = new MemoryStream(sent);
        await using var launcher = new RelayChannel(fromContainer, Stream.Null, RelayEnd.Starter, _ => throw new InvalidOperationException("no connection is opened"));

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
        var open = new byte[] { 2, 0, 0, 0, 8, 0, 0, 0, 0 };
        var opened = 0;
        await using var launcher = new RelayChannel(new MemoryStream([.. open, .. open]), Stream.Null, RelayEnd.Starter, async c =>
        {
            Interlocked.Increment(ref opened);
            return await ConnectUnix(callerSocket, c);
        });

        await launcher.Start().WaitAsync(TimeSpan.FromSeconds(10), Cancel);

        Assert.Equal("The relay's channel sent an Open frame for the connection 8, which is open or not a number the other end gives.", launcher.Broken);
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
        for (byte id = 2; id <= 6; id += 2) opens.Write([2, 0, 0, 0, id, 0, 0, 0, 0]);
        opens.Position = 0;
        var back = new MemoryStream();
        var opened = 0;
        var launcher = new RelayChannel(opens, back, RelayEnd.Starter, async c =>
        {
            Interlocked.Increment(ref opened);
            return await ConnectUnix(callerSocket, c);
        }, maxConnections: 2);

        await launcher.Start().WaitAsync(TimeSpan.FromSeconds(10), Cancel);
        await launcher.DisposeAsync();

        Assert.Null(launcher.Broken);
        Assert.Equal(2, opened);
        Assert.Contains(Convert.ToHexString([4, 0, 0, 0, 6, 0, 0, 0, 0]), Convert.ToHexString(back.ToArray()), StringComparison.Ordinal);
        await stop.CancelAsync();
        listener.Dispose();
        await serving;
    }

    [Fact]
    public async Task Connections_this_end_opens_leave_the_other_end_its_whole_allowance()
    {
        var callerSocket = Path.Combine(root, "runner.sock");
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Cancel);
        var (listener, serving) = Caller(callerSocket, stop.Token);
        // the relay opens 2 and 4 after the launcher opened three of its own
        var opens = new Pipe();
        var back = new MemoryStream();
        var opened = 0;
        var launcher = new RelayChannel(opens.Reader.AsStream(), back, RelayEnd.Starter, async c =>
        {
            Interlocked.Increment(ref opened);
            return await ConnectUnix(callerSocket, c);
        }, maxConnections: 2);
        // connections that stay open until the channel ends
        var mine = new List<Stream>();
        for (var i = 0; i < 3; i++)
        {
            var (here, carried) = await SocketPairAsync();
            mine.Add(here);
            await launcher.AddAsync(carried, Cancel);
        }
        Assert.Equal(3, launcher.OpenConnections);
        await opens.Writer.WriteAsync(new byte[] { 2, 0, 0, 0, 2, 0, 0, 0, 0, 2, 0, 0, 0, 4, 0, 0, 0, 0 }, Cancel);
        await opens.Writer.CompleteAsync();

        await launcher.Start().WaitAsync(TimeSpan.FromSeconds(10), Cancel);
        await launcher.DisposeAsync();

        Assert.Null(launcher.Broken);
        Assert.Equal(2, opened);
        foreach (var stream in mine) await stream.DisposeAsync();
        await stop.CancelAsync();
        listener.Dispose();
        await serving;
    }

    [Fact]
    public async Task Inside_a_container_with_no_target_an_open_from_the_launcher_is_refused()
    {
        await using var inside = new RelayChannel(new MemoryStream([2, 0, 0, 0, 1, 0, 0, 0, 0]), Stream.Null, RelayEnd.Relay);

        await inside.Start().WaitAsync(TimeSpan.FromSeconds(10), Cancel);

        Assert.Equal("The relay's channel sent an Open frame to an end that takes no connections.", inside.Broken);
    }

    [Fact]
    public async Task Inside_the_container_an_open_with_a_number_the_relay_gives_is_refused()
    {
        await using var inside = new RelayChannel(new MemoryStream([2, 0, 0, 0, 2, 0, 0, 0, 0]), Stream.Null, RelayEnd.Relay, _ => throw new InvalidOperationException("no connection is opened"));

        await inside.Start().WaitAsync(TimeSpan.FromSeconds(10), Cancel);

        Assert.Equal("The relay's channel sent an Open frame for the connection 2, which is open or not a number the other end gives.", inside.Broken);
    }

    [Theory]
    [InlineData(RelayEnd.Starter, "01", "03", "05")]
    [InlineData(RelayEnd.Relay, "02", "04", "06")]
    public async Task Each_end_numbers_the_connections_it_opens_apart_from_the_other(RelayEnd end, string first, string second, string third)
    {
        var sent = new MemoryStream();
        await using var channel = new RelayChannel(new MemoryStream(), sent, end);
        for (var i = 0; i < 3; i++) await channel.AddAsync(new MemoryStream(), Cancel);

        var frames = Convert.ToHexString(sent.ToArray());

        Assert.Contains($"02000000{first}00000000", frames, StringComparison.Ordinal);
        Assert.Contains($"02000000{second}00000000", frames, StringComparison.Ordinal);
        Assert.Contains($"02000000{third}00000000", frames, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_ready_frame_names_the_framing_s_version()
    {
        var sent = new MemoryStream();
        await using var channel = new RelayChannel(new MemoryStream(), sent, RelayEnd.Relay);

        await channel.SendReadyAsync(Cancel);

        Assert.Equal("01000000000000000102", Convert.ToHexString(sent.ToArray()));
    }

    // two ends of a Unix socket: the launcher hands one to its channel and talks on the other
    private async Task<(Stream Mine, Stream Carried)> SocketPairAsync()
    {
        var path = Path.Combine(root, "pair-" + Guid.NewGuid().ToString("N")[..8] + ".sock");
        using var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        listener.Bind(new UnixDomainSocketEndPoint(path));
        listener.Listen();
        var accepting = listener.AcceptAsync(Cancel).AsTask();
        var mine = await ConnectUnix(path, Cancel);
        var carried = await accepting;
        return (mine, new NetworkStream(carried, ownsSocket: true));
    }

    // what one connection says and hears: a line, then one longer than a frame, then one naming the connection
    private static async Task<List<string>> TalkAsync(Stream stream, string name)
    {
        using var reader = new StreamReader(stream);
        await using var writer = new StreamWriter(stream) { AutoFlush = true };
        var lines = new List<string>();
        foreach (var word in new[] { "orders", new string('x', RelayChannel.MaxPayload * 2), name })
        {
            await writer.WriteLineAsync(word);
            lines.Add((await reader.ReadLineAsync(Cancel))!);
        }
        return lines;
    }

    [Fact]
    public async Task Connections_opened_from_both_ends_of_one_channel_at_once_pass_data_both_ways()
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Cancel);
        // the caller's socket outside, which the container's connections reach; the Runner's socket inside, which the launcher's connections reach
        var callerSocket = Path.Combine(root, "runner.sock");
        var (callerListener, callerServing) = Caller(callerSocket, stop.Token);
        var target = Path.Combine(root, "inside", "service.sock");
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var (targetListener, targetServing) = Server(target, line => "inside: " + line, stop.Token);
        var toContainer = new Pipe();
        var fromContainer = new Pipe();
        var inside = Path.Combine(root, "inside", "relay.sock");
        var relay = ContainerRelay.RunAsync(inside, target, toContainer.Reader.AsStream(), fromContainer.Writer.AsStream(), TextWriter.Null, Cancel);
        await using (var launcher = new RelayChannel(fromContainer.Reader.AsStream(), toContainer.Writer.AsStream(), RelayEnd.Starter, c => ConnectUnix(callerSocket, c)))
        {
            _ = launcher.Start();
            await launcher.Ready.WaitAsync(TimeSpan.FromSeconds(10), Cancel);

            // three connections out of the container and three into it, all open at once
            var outward = Enumerable.Range(1, 3).Select(async n =>
            {
                await using var stream = await ConnectWhenListening(inside);
                return await TalkAsync(stream, "out " + n);
            });
            var inward = Enumerable.Range(1, 3).Select(async n =>
            {
                var (mine, carried) = await SocketPairAsync();
                await using (mine)
                {
                    await launcher.AddAsync(carried, Cancel);
                    return await TalkAsync(mine, "in " + n);
                }
            });
            var answers = await Task.WhenAll(outward.Concat(inward)).WaitAsync(TimeSpan.FromSeconds(60), Cancel);

            for (var n = 1; n <= 3; n++)
            {
                Assert.Equal(["ORDERS", new string('X', RelayChannel.MaxPayload * 2), "OUT " + n], answers[n - 1]);
                Assert.Equal(["inside: orders", "inside: " + new string('x', RelayChannel.MaxPayload * 2), "inside: in " + n], answers[n + 2]);
            }
            Assert.Null(launcher.Broken);
        }
        await toContainer.Writer.CompleteAsync();
        Assert.Equal(0, await relay.WaitAsync(TimeSpan.FromSeconds(10), Cancel));
        await stop.CancelAsync();
        callerListener.Dispose();
        targetListener.Dispose();
        await Task.WhenAll(callerServing, targetServing);
    }

    [Fact]
    public async Task A_connection_the_launcher_opens_into_a_container_whose_target_refuses_is_closed()
    {
        var toContainer = new Pipe();
        var fromContainer = new Pipe();
        var inside = Path.Combine(root, "inside", "relay.sock");
        var relay = ContainerRelay.RunAsync(inside, Path.Combine(root, "inside", "nobody.sock"), toContainer.Reader.AsStream(), fromContainer.Writer.AsStream(), TextWriter.Null, Cancel);
        await using var launcher = new RelayChannel(fromContainer.Reader.AsStream(), toContainer.Writer.AsStream(), RelayEnd.Starter, c => ConnectUnix(Path.Combine(root, "nobody.sock"), c));
        _ = launcher.Start();
        await launcher.Ready.WaitAsync(TimeSpan.FromSeconds(10), Cancel);

        var (mine, carried) = await SocketPairAsync();
        await using (mine)
        {
            await launcher.AddAsync(carried, Cancel);
            var read = await mine.ReadAsync(new byte[16], Cancel).AsTask().WaitAsync(TimeSpan.FromSeconds(10), Cancel);
            Assert.Equal(0, read);
        }

        Assert.Null(launcher.Broken);
        await toContainer.Writer.CompleteAsync();
        Assert.Equal(0, await relay.WaitAsync(TimeSpan.FromSeconds(10), Cancel));
    }

    [Fact]
    public async Task A_stream_that_fails_with_another_error_ends_the_channel_naming_the_error_and_closes_cleanly()
    {
        await using var launcher = new RelayChannel(new FailingStream(), Stream.Null, RelayEnd.Starter, _ => throw new InvalidOperationException("no connection is opened"));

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

    // a stream that refuses a write once it was disposed, and ends the channel's connection while it is being disposed
    private sealed class ClosedPipeStream(Stream inner, Action whenClosing) : Stream
    {
        public int WritesAfterClose { get; private set; }
        private bool closed;
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => inner.Flush();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => inner.Write(buffer, offset, count);
        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (closed)
            {
                WritesAfterClose++;
                throw new InvalidOperationException("a write into a closed pipe");
            }
            await inner.WriteAsync(buffer, cancellationToken);
        }
        protected override void Dispose(bool disposing)
        {
            closed = true;
            // the connection ends now, while the owner is closing the stream, and the channel would write its Close frame
            whenClosing();
            // on purpose: the channel's reader must have time to see the connection end and try its Close frame while this stream is closed
            Thread.Sleep(300);
            base.Dispose(disposing);
        }
    }

    [Fact]
    public async Task An_owner_ends_the_channel_s_writing_before_it_closes_the_streams_so_no_Close_frame_is_written_into_a_closed_pipe()
    {
        var input = new Pipe();
        var output = new Pipe();
        using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        var guarded = new ClosedPipeStream(output.Writer.AsStream(), () =>
        {
            socket.Shutdown(SocketShutdown.Both);
            socket.Close();
        });
        var channel = new RelayChannel(input.Reader.AsStream(), guarded, RelayEnd.Starter);
        _ = channel.Start();
        using var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        var path = Path.Combine(root, "owned.sock");
        listener.Bind(new UnixDomainSocketEndPoint(path));
        listener.Listen();
        var accepting = listener.AcceptAsync(Cancel);
        await socket.ConnectAsync(new UnixDomainSocketEndPoint(path), Cancel);
        using var theirs = await accepting;
        await channel.AddAsync(new NetworkStream(theirs, ownsSocket: false), Cancel);
        var opened = await output.Reader.ReadAsync(Cancel);
        output.Reader.AdvanceTo(opened.Buffer.End);

        await RelayChannel.CloseOwnedAsync(channel, [guarded], _ => false);

        Assert.Equal(0, guarded.WritesAfterClose);
        await input.Writer.CompleteAsync();
    }
}
