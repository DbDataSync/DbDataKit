using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace DbDataKit.VmKeeper;

/// <summary>Opens a connection to the channel of a running VM: the one part of the channel that differs between the platforms.</summary>
public interface IGuestConnector
{
    /// <summary>
    /// A connection to the guest's channel. <see cref="GuestConnection.EndSending"/> closes the sending side, which ends the command's standard input.
    /// </summary>
    Task<GuestConnection> ConnectAsync(CancellationToken ct);
}

/// <summary>A connection to a guest's channel, with its sending side closed on its own.</summary>
public sealed class GuestConnection(Stream stream, Action endSending) : IAsyncDisposable
{
    /// <summary>Both directions of the connection.</summary>
    public Stream Stream { get; } = stream;

    /// <summary>Closes the sending side, so the guest reads the end of the input, and keeps the receiving side open for the answer.</summary>
    public void EndSending() => endSending();

    public ValueTask DisposeAsync() => Stream.DisposeAsync();
}

/// <summary>
/// The host side of the channel on Linux: an <c>AF_VSOCK</c> stream to the guest's context id and the channel's port. .NET's sockets do not take
/// that address family, so the socket is opened and connected with the C library and read and written through its descriptor.
/// Design: docs/vm-keeper.md#the-channel
/// </summary>
[SupportedOSPlatform("linux")]
public sealed partial class VsockConnector(uint contextId, uint port) : IGuestConnector
{
    private const int AfVsock = 40;
    private const int SockStream = 1;
    private const int SockCloexec = 0x80000;
    private const int ShutWrite = 1;

    public Task<GuestConnection> ConnectAsync(CancellationToken ct) => Task.Run(() =>
    {
        var fd = Socket(AfVsock, SockStream | SockCloexec, 0);
        if (fd < 0) throw new VmKeeperException($"No vsock socket could be opened (error {Marshal.GetLastPInvokeError()}): load the module vhost_vsock, which the keeper's VMs need.");
        var address = new SockaddrVm { Family = AfVsock, Port = port, ContextId = contextId };
        if (Connect(fd, ref address, Marshal.SizeOf<SockaddrVm>()) != 0)
        {
            var error = Marshal.GetLastPInvokeError();
            Close(fd);
            throw new VmKeeperException($"The VM's channel (vsock context {contextId}, port {port}) does not answer (error {error}): the VM is not running, or its host service's channel is not up yet.");
        }
        var stream = new DescriptorStream(fd);
        return new GuestConnection(stream, () => stream.EndWriting());
    }, ct);

    [StructLayout(LayoutKind.Sequential)]
    private struct SockaddrVm
    {
        public ushort Family;
        public ushort Reserved;
        public uint Port;
        public uint ContextId;
        public uint Flags;
    }

    [LibraryImport("libc", EntryPoint = "socket", SetLastError = true)]
    private static partial int Socket(int domain, int type, int protocol);

    [LibraryImport("libc", EntryPoint = "connect", SetLastError = true)]
    private static partial int Connect(int fd, ref SockaddrVm address, int length);

    [LibraryImport("libc", EntryPoint = "read", SetLastError = true)]
    private static unsafe partial nint Read(int fd, byte* buffer, nint count);

    [LibraryImport("libc", EntryPoint = "write", SetLastError = true)]
    private static unsafe partial nint Write(int fd, byte* buffer, nint count);

    [LibraryImport("libc", EntryPoint = "shutdown", SetLastError = true)]
    private static partial int Shutdown(int fd, int how);

    [LibraryImport("libc", EntryPoint = "close", SetLastError = true)]
    private static partial int Close(int fd);

    private const int Interrupted = 4;

    // a blocking stream over the socket's descriptor; the channel carries one command, so blocking calls on pool threads are enough
    private sealed class DescriptorStream(int fd) : Stream
    {
        private int descriptor = fd;

        public override bool CanRead => true;
        public override bool CanWrite => true;
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override unsafe int Read(byte[] buffer, int offset, int count)
        {
            ArgumentOutOfRangeException.ThrowIfGreaterThan(offset + count, buffer.Length);
            if (count == 0) return 0;
            while (true)
            {
                nint n;
                fixed (byte* p = &buffer[offset]) n = VsockConnector.Read(Fd, p, count);
                if (n >= 0) return (int)n;
                var error = Marshal.GetLastPInvokeError();
                if (error != Interrupted) throw new IOException($"Reading the VM's channel failed (error {error}).");
            }
        }

        public override unsafe void Write(byte[] buffer, int offset, int count)
        {
            ArgumentOutOfRangeException.ThrowIfGreaterThan(offset + count, buffer.Length);
            while (count > 0)
            {
                nint n;
                fixed (byte* p = &buffer[offset]) n = VsockConnector.Write(Fd, p, count);
                if (n < 0)
                {
                    var error = Marshal.GetLastPInvokeError();
                    if (error == Interrupted) continue;
                    throw new IOException($"Writing to the VM's channel failed (error {error}).");
                }
                offset += (int)n;
                count -= (int)n;
            }
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct) => Task.Run(() => Read(buffer, offset, count), ct);

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) =>
            new(Task.Run(() =>
            {
                var array = new byte[buffer.Length];
                var n = Read(array, 0, array.Length);
                array.AsSpan(0, n).CopyTo(buffer.Span);
                return n;
            }, ct));

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken ct) => Task.Run(() => Write(buffer, offset, count), ct);

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default)
        {
            var array = buffer.ToArray();
            return new(Task.Run(() => Write(array, 0, array.Length), ct));
        }

        public override void Flush() { }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public void EndWriting() => Shutdown(Fd, ShutWrite);

        private int Fd => descriptor >= 0 ? descriptor : throw new ObjectDisposedException(nameof(DescriptorStream));

        protected override void Dispose(bool disposing)
        {
            var fd = Interlocked.Exchange(ref descriptor, -1);
            if (fd >= 0) VsockConnector.Close(fd);
            base.Dispose(disposing);
        }
    }
}
