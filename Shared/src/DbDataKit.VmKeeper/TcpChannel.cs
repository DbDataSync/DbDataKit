using System.Net;
using System.Net.Sockets;

namespace DbDataKit.VmKeeper;

/// <summary>
/// The host side of the channel under Hyper-V: a TCP connection to the VM's address on the keeper's network and the channel's port.
/// Design: docs/vm-keeper.md#the-channel
/// </summary>
public sealed class TcpGuestConnector(string address, uint port) : IGuestConnector
{
    /// <summary>How long a connection may take before the guest counts as not answering.</summary>
    public static readonly TimeSpan ConnectLimit = TimeSpan.FromSeconds(5);

    public async Task<GuestConnection> ConnectAsync(CancellationToken ct)
    {
        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(ConnectLimit);
        try
        {
            await socket.ConnectAsync(new IPEndPoint(IPAddress.Parse(address), (int)port), limit.Token);
        }
        catch (Exception e) when (e is SocketException or OperationCanceledException && !ct.IsCancellationRequested)
        {
            socket.Dispose();
            var why = e is SocketException s ? s.SocketErrorCode.ToString() : $"no answer within {ConnectLimit.TotalSeconds} s";
            throw new VmKeeperException($"The VM's channel ({address}, TCP port {port}) does not answer ({why}): the VM is not running, or its host service's channel is not up yet.", e);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
        var stream = new NetworkStream(socket, ownsSocket: true);
        return new GuestConnection(stream, () => socket.Shutdown(SocketShutdown.Send));
    }
}

/// <summary>
/// The guest side of the channel under Hyper-V: listens on the channel's TCP port and takes connections from the keeper's address alone, closing any
/// other at once, so the containers in the VM and the other VMs on the keeper's network cannot reach it. The key still guards every command.
/// Design: docs/vm-keeper.md#the-channel
/// </summary>
public sealed class TcpChannelListener : IDisposable
{
    /// <summary>The option of <c>dbdatakit channel listen</c> that names the keeper's address and makes the channel listen on TCP.</summary>
    public const string FromOption = "--tcp-from";

    private readonly Socket socket;
    private readonly IPAddress from;
    private readonly TextWriter log;
    private volatile bool disposed;

    /// <summary>Listens on <paramref name="port"/> of every address of <paramref name="bind"/>'s family, taking connections from <paramref name="keeper"/>.</summary>
    public TcpChannelListener(IPAddress keeper, uint port, TextWriter log, IPAddress? bind = null)
    {
        from = keeper;
        this.log = log;
        socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        try
        {
            socket.Bind(new IPEndPoint(bind ?? IPAddress.Any, (int)port));
            socket.Listen(16);
        }
        catch (SocketException e)
        {
            socket.Dispose();
            throw new VmKeeperException($"The channel cannot listen on TCP port {port} ({e.SocketErrorCode}).", e);
        }
    }

    /// <summary>The port it listens on.</summary>
    public int Port => ((IPEndPoint)socket.LocalEndPoint!).Port;

    /// <summary>The next connection from the keeper's address; <see cref="Dispose"/> ends a wait with an <see cref="ObjectDisposedException"/>.</summary>
    public async Task<Stream> AcceptAsync(CancellationToken ct)
    {
        while (true)
        {
            Socket connection;
            try
            {
                connection = await socket.AcceptAsync(ct);
            }
            catch (SocketException e) when (disposed)
            {
                throw new ObjectDisposedException(nameof(TcpChannelListener), e);
            }
            var remote = ((IPEndPoint)connection.RemoteEndPoint!).Address;
            if (remote.IsIPv4MappedToIPv6) remote = remote.MapToIPv4();
            if (remote.Equals(from))
            {
                connection.NoDelay = true;
                return new NetworkStream(connection, ownsSocket: true);
            }
            await log.WriteLineAsync($"The keeper's channel closed a connection from {remote}: it takes connections from {from} alone.");
            connection.Dispose();
        }
    }

    public void Dispose()
    {
        disposed = true;
        socket.Dispose();
    }
}
