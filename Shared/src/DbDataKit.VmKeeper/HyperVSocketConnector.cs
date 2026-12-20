using System.Net;
using System.Net.Sockets;
using System.Runtime.Versioning;

namespace DbDataKit.VmKeeper;

/// <summary>
/// The host side of the channel on Windows: a Hyper-V socket (<c>AF_HYPERV</c>) to the VM's id and the service id of the channel's port, which a Linux
/// guest receives as a vsock connection on that port. The VM's id is looked up at each connection, so a VM defined again is found by its name.
/// Design: docs/vm-keeper.md#the-channel
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class HyperVSocketConnector(Func<Guid> vmId, Guid serviceId, uint port) : IGuestConnector
{
    /// <summary>The address family of Hyper-V sockets.</summary>
    public const AddressFamily HyperV = (AddressFamily)34;

    private const ProtocolType Raw = (ProtocolType)1;

    public async Task<GuestConnection> ConnectAsync(CancellationToken ct)
    {
        var id = vmId();
        var socket = new Socket(HyperV, SocketType.Stream, Raw);
        try
        {
            // The blocking connect, on a pool thread: .NET's asynchronous connect binds the socket to an IP wildcard address first, which a Hyper-V
            // socket refuses with EINVAL. Closing the socket ends a connect that is cancelled.
            using (ct.Register(socket.Dispose)) await Task.Run(() => socket.Connect(new HyperVEndPoint(id, serviceId)), CancellationToken.None);
            ct.ThrowIfCancellationRequested();
        }
        catch (SocketException e)
        {
            socket.Dispose();
            ct.ThrowIfCancellationRequested();
            throw new VmKeeperException($"The VM's channel (Hyper-V VM {id}, vsock port {port}) does not answer ({e.SocketErrorCode}): the VM is not running, or its host service's channel is not up yet.", e);
        }
        catch (ObjectDisposedException e) when (ct.IsCancellationRequested)
        {
            throw new OperationCanceledException("The connection to the VM's channel was cancelled.", e, ct);
        }
        var stream = new NetworkStream(socket, ownsSocket: true);
        return new GuestConnection(stream, () => socket.Shutdown(SocketShutdown.Send));
    }
}

/// <summary>The address of a Hyper-V socket (<c>SOCKADDR_HV</c>): the family, a reserved word, the VM's id and the service's id.</summary>
[SupportedOSPlatform("windows")]
public sealed class HyperVEndPoint(Guid vmId, Guid serviceId) : EndPoint
{
    private const int Size = 36;

    public Guid VmId { get; } = vmId;

    public Guid ServiceId { get; } = serviceId;

    public override AddressFamily AddressFamily => HyperVSocketConnector.HyperV;

    public override SocketAddress Serialize()
    {
        var address = new SocketAddress(AddressFamily, Size);
        var bytes = new byte[32];
        VmId.TryWriteBytes(bytes.AsSpan(0, 16));
        ServiceId.TryWriteBytes(bytes.AsSpan(16, 16));
        for (var i = 0; i < bytes.Length; i++) address[4 + i] = bytes[i];
        return address;
    }

    public override EndPoint Create(SocketAddress address)
    {
        var bytes = new byte[32];
        for (var i = 0; i < bytes.Length; i++) bytes[i] = address[4 + i];
        return new HyperVEndPoint(new Guid(bytes.AsSpan(0, 16)), new Guid(bytes.AsSpan(16, 16)));
    }
}
