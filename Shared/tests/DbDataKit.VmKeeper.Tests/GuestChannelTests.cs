using System.Buffers.Binary;
using System.Net.Sockets;
using System.Text;

namespace DbDataKit.VmKeeper.Tests;

/// <summary>
/// The channel between the keeper and the Linux host, both ends over a Unix socket in place of vsock: a command's output, error and exit code come
/// back as they were, its standard input reaches it, and a request without the key, of another version or that names the channel itself is refused
/// before anything runs. Linux only: the guest end runs a program (the shell stands in for <c>dbdatakit</c>).
/// </summary>
public sealed class GuestChannelTests : IDisposable
{
    private static readonly byte[] Key = Enumerable.Range(1, 32).Select(i => (byte)i).ToArray();
    private readonly string root = Directory.CreateTempSubdirectory("vm-channel-").FullName;
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public void Dispose() => Directory.Delete(root, recursive: true);

    // a connected pair: the keeper's end, and the guest's end served as systemd hands a connection to `dbdatakit channel serve`
    private async Task<(Socket Keeper, Task<int> Served)> ServeAsync(string program = "/bin/sh")
    {
        var path = Path.Combine(root, "channel.sock");
        using var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        listener.Bind(new UnixDomainSocketEndPoint(path));
        listener.Listen(1);
        var keeper = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        await keeper.ConnectAsync(new UnixDomainSocketEndPoint(path), Cancel);
        var guest = await listener.AcceptAsync(Cancel);
        File.Delete(path);
        var served = Task.Run(async () =>
        {
            await using var stream = new NetworkStream(guest, ownsSocket: true);
            return await GuestChannel.ServeAsync(stream, stream, Key, program, Cancel);
        }, Cancel);
        return (keeper, served);
    }

    private static async Task<(int Code, string Out, string Error)> RunAsync(Socket keeper, byte[] key, string[] args, string? input)
    {
        await using var stream = new NetworkStream(keeper, ownsSocket: true);
        var output = new MemoryStream();
        var error = new MemoryStream();
        var code = await GuestChannel.RunAsync(stream, key, args, input is null ? null : new MemoryStream(Encoding.UTF8.GetBytes(input)), output, error,
            () => keeper.Shutdown(SocketShutdown.Send), Cancel);
        return (code, Encoding.UTF8.GetString(output.ToArray()), Encoding.UTF8.GetString(error.ToArray()));
    }

    [Fact]
    public async Task A_commands_output_error_exit_code_and_input_pass_through_the_channel()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the guest end runs in a Linux VM");
        var (keeper, served) = await ServeAsync();
        var (code, output, error) = await RunAsync(keeper, Key, ["-c", "echo first; echo wrong >&2; cat; exit 3"], "piped in\n");
        Assert.Equal(3, code);
        Assert.Equal("first\npiped in\n", output);
        Assert.Equal("wrong\n", error);
        Assert.Equal(3, await served);
    }

    [Fact]
    public async Task A_command_with_no_input_reads_its_end_at_once()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the guest end runs in a Linux VM");
        var (keeper, served) = await ServeAsync();
        var (code, output, _) = await RunAsync(keeper, Key, ["-c", "cat; echo done"], null);
        Assert.Equal((0, "done\n"), (code, output));
        Assert.Equal(0, await served);
    }

    [Fact]
    public async Task A_command_that_runs_on_ends_when_the_keeper_goes_away()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the guest end runs in a Linux VM");
        var marker = Path.Combine(root, "still-running");
        var (keeper, served) = await ServeAsync();
        await using (var stream = new NetworkStream(keeper, ownsSocket: true))
        {
            // the command writes a line each tenth of a second until it is ended; the keeper reads its first line, then closes the connection
            var request = Encoding.UTF8.GetBytes($$"""{"channel":1,"key":"{{Convert.ToBase64String(Key)}}","args":["-c","while true; do echo tick; touch {{marker}}; sleep 0.1; done"]}""");
            var length = new byte[4];
            BinaryPrimitives.WriteInt32BigEndian(length, request.Length);
            await stream.WriteAsync(length, Cancel);
            await stream.WriteAsync(request, Cancel);
            keeper.Shutdown(SocketShutdown.Send);
            var first = new byte[16];
            Assert.True(await stream.ReadAsync(first, Cancel) > 0);
        }
        await Assert.ThrowsAnyAsync<Exception>(() => served);
        File.Delete(marker);
        // on purpose: a command that still ran would touch the marker again within a tenth of a second; five of those pass without it
        await Task.Delay(500, Cancel);
        Assert.False(File.Exists(marker), "the command ran on after the keeper closed the connection");
    }

    [Fact]
    public async Task A_request_without_the_key_is_refused_and_runs_nothing()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the guest end runs in a Linux VM");
        var marker = Path.Combine(root, "ran");
        var (keeper, served) = await ServeAsync();
        var refused = await Assert.ThrowsAsync<VmKeeperException>(() => RunAsync(keeper, new byte[32], ["-c", $"touch {marker}"], null));
        Assert.Contains("does not carry the channel's key", refused.Message);
        Assert.Equal(2, await served);
        Assert.False(File.Exists(marker));
    }

    [Fact]
    public async Task The_channel_itself_is_not_passed()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the guest end runs in a Linux VM");
        var (keeper, served) = await ServeAsync();
        var refused = await Assert.ThrowsAsync<VmKeeperException>(() => RunAsync(keeper, Key, ["channel", "serve"], null));
        Assert.Contains("does not pass the command channel itself", refused.Message);
        Assert.Equal(2, await served);
    }

    [Fact]
    public async Task The_listener_serves_connections_side_by_side_and_stops_when_cancelled()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the guest end runs in a Linux VM");
        var path = Path.Combine(root, "listen.sock");
        using var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        listener.Bind(new UnixDomainSocketEndPoint(path));
        listener.Listen(4);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Cancel);
        var log = new StringWriter();
        var listening = GuestChannel.ListenAsync(async ct => new NetworkStream(await listener.AcceptAsync(ct), ownsSocket: true), Key, "/bin/sh", log, stop.Token);

        async Task<Socket> Connect()
        {
            var keeper = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            await keeper.ConnectAsync(new UnixDomainSocketEndPoint(path), Cancel);
            return keeper;
        }
        // the first command waits for its input while the second runs to its end
        var first = await Connect();
        await using var firstStream = new NetworkStream(first, ownsSocket: true);
        var firstOutput = new MemoryStream();
        var waiting = new SemaphoreSlim(0);
        var firstRun = GuestChannel.RunAsync(firstStream, Key, ["-c", "cat"], new GateStream(waiting, "late\n"), firstOutput, new MemoryStream(), () => first.Shutdown(SocketShutdown.Send), Cancel);
        var (code, output, _) = await RunAsync(await Connect(), Key, ["-c", "echo second"], null);
        Assert.Equal((0, "second\n"), (code, output));
        waiting.Release();
        Assert.Equal(0, await firstRun);
        Assert.Equal("late\n", Encoding.UTF8.GetString(firstOutput.ToArray()));

        await stop.CancelAsync();
        await listening;
        Assert.Equal("", log.ToString());
    }

    // standard input that gives its text only once the test lets it
    private sealed class GateStream(SemaphoreSlim gate, string text) : MemoryStream(Encoding.UTF8.GetBytes(text))
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            await gate.WaitAsync(ct);
            gate.Release();
            return await base.ReadAsync(buffer, ct);
        }

        public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct)
        {
            await gate.WaitAsync(ct);
            gate.Release();
            return await base.ReadAsync(buffer, offset, count, ct);
        }
    }

    [Fact]
    public async Task A_request_of_another_version_is_refused_naming_both()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the guest end runs in a Linux VM");
        var (keeper, served) = await ServeAsync();
        await using var stream = new NetworkStream(keeper, ownsSocket: true);
        var body = Encoding.UTF8.GetBytes($$"""{"channel":2,"key":"{{Convert.ToBase64String(Key)}}","args":["status"]}""");
        var length = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(length, body.Length);
        await stream.WriteAsync(length, Cancel);
        await stream.WriteAsync(body, Cancel);
        keeper.Shutdown(SocketShutdown.Send);
        var answer = new MemoryStream();
        await stream.CopyToAsync(answer, Cancel);
        var bytes = answer.ToArray();
        Assert.Equal(GuestChannel.Refused, bytes[0]);
        Assert.Contains("version 2 of the channel; this host speaks version 1", Encoding.UTF8.GetString(bytes, 5, bytes.Length - 5));
        Assert.Equal(2, await served);
    }

    // the guest's answer as far as it came, then a connection that fails as a TCP connection whose peer stopped answering does
    private sealed class DroppedStream(byte[] answered) : MemoryStream(answered)
    {
        public override void Write(ReadOnlySpan<byte> buffer) { }
        public override void Write(byte[] buffer, int offset, int count) { }
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default) => ValueTask.CompletedTask;
        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken ct) => Task.CompletedTask;

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            var n = await base.ReadAsync(buffer, ct);
            return n > 0 ? n : throw new IOException("Unable to read data from the transport connection.", new SocketException((int)SocketError.TimedOut));
        }
    }

    [Fact]
    public async Task A_connection_that_fails_during_the_command_ends_it_with_a_message_and_the_output_that_came()
    {
        var frame = new byte[5 + 6];
        frame[0] = GuestChannel.Out;
        BinaryPrimitives.WriteInt32BigEndian(frame.AsSpan(1), 6);
        Encoding.UTF8.GetBytes("joined").CopyTo(frame, 5);
        var output = new MemoryStream();
        var failed = await Assert.ThrowsAsync<VmKeeperException>(() =>
            GuestChannel.RunAsync(new DroppedStream(frame), Key, ["status"], null, output, new MemoryStream(), null, Cancel));
        Assert.StartsWith("The channel closed during the command, so its end and exit code are not known: Unable to read data", failed.Message);
        Assert.IsType<IOException>(failed.InnerException);
        Assert.Equal("joined", Encoding.UTF8.GetString(output.ToArray()));
    }
}
