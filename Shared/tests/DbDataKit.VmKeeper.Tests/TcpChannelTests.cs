using System.Net;
using System.Net.Sockets;
using System.Text;

namespace DbDataKit.VmKeeper.Tests;

/// <summary>
/// The channel over TCP, as it runs under Hyper-V: the keeper's connector reaches the guest's listener and a command runs through it, the listener
/// closes a connection from any address but the keeper's, and a guest that does not listen is reported as not answering. The loopback addresses
/// stand in for the keeper's network: <c>127.0.0.1</c> is the keeper, <c>127.0.0.2</c> a container or another VM.
/// </summary>
public sealed class TcpChannelTests
{
    private static readonly byte[] Key = Enumerable.Range(1, 32).Select(i => (byte)i).ToArray();
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_command_runs_through_the_keepers_connector_and_the_guests_listener()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the guest end runs a program in a Linux VM");
        var log = new StringWriter();
        using var listener = new TcpChannelListener(IPAddress.Loopback, 0, log, IPAddress.Loopback);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Cancel);
        var listening = GuestChannel.ListenAsync(listener.AcceptAsync, Key, "/bin/sh", log, stop.Token);

        await using var connection = await new TcpGuestConnector("127.0.0.1", (uint)listener.Port).ConnectAsync(Cancel);
        var output = new MemoryStream();
        var code = await GuestChannel.RunAsync(connection.Stream, Key, ["-c", "cat; echo done"], new MemoryStream(Encoding.UTF8.GetBytes("in\n")), output,
            new MemoryStream(), connection.EndSending, Cancel);

        Assert.Equal((0, "in\ndone\n"), (code, Encoding.UTF8.GetString(output.ToArray())));
        await stop.CancelAsync();
        await listening;
        Assert.Equal("", log.ToString());
    }

    [Fact]
    public async Task The_listener_closes_a_connection_from_another_address_and_waits_for_the_keepers()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the guest end runs in a Linux VM, where every 127.x.x.x address is the loopback's");
        var log = new StringWriter();
        using var listener = new TcpChannelListener(IPAddress.Loopback, 0, log, IPAddress.Any);
        var accepting = listener.AcceptAsync(Cancel);

        using var other = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        other.Bind(new IPEndPoint(IPAddress.Parse("127.0.0.2"), 0));
        await other.ConnectAsync(new IPEndPoint(IPAddress.Loopback, listener.Port), Cancel);
        // the listener closes it: the other end reads the end of the stream, or a reset
        var read = 0;
        try { read = await other.ReceiveAsync(new byte[1], SocketFlags.None, Cancel); }
        catch (SocketException) { }
        Assert.Equal(0, read);
        Assert.False(accepting.IsCompleted);
        Assert.Contains("closed a connection from 127.0.0.2: it takes connections from 127.0.0.1 alone", log.ToString());

        using var keeper = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        await keeper.ConnectAsync(new IPEndPoint(IPAddress.Loopback, listener.Port), Cancel);
        await using var stream = await accepting.WaitAsync(TimeSpan.FromSeconds(10), Cancel);
        Assert.NotNull(stream);
    }

    [Fact]
    public async Task A_guest_that_does_not_listen_does_not_answer()
    {
        int port;
        using (var free = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp))
        {
            free.Bind(new IPEndPoint(IPAddress.Loopback, 0));
            port = ((IPEndPoint)free.LocalEndPoint!).Port;
        }
        var refused = await Assert.ThrowsAsync<VmKeeperException>(() => new TcpGuestConnector("127.0.0.1", (uint)port).ConnectAsync(Cancel));
        Assert.Contains($"The VM's channel (127.0.0.1, TCP port {port}) does not answer", refused.Message);
    }

    [Fact]
    public async Task A_wait_for_a_connection_ends_when_the_listener_is_disposed()
    {
        var listener = new TcpChannelListener(IPAddress.Loopback, 0, TextWriter.Null, IPAddress.Loopback);
        var accepting = listener.AcceptAsync(Cancel);
        listener.Dispose();
        var ended = await Task.WhenAny(accepting, Task.Delay(TimeSpan.FromSeconds(5), Cancel));
        Assert.Same(accepting, ended);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => accepting);
    }
}
