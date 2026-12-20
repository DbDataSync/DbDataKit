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

/// <summary>A connection of the channel that can end its sending side and wait for the other end to close before it closes itself.</summary>
internal interface IOrderlyClose
{
    /// <summary>Ends the sending side and waits up to <paramref name="limit"/> for the other end to close; true when it did.</summary>
    Task<bool> EndAndWaitForCloseAsync(TimeSpan limit);
}

/// <summary>
/// The host side of the channel on Linux: an <c>AF_VSOCK</c> stream to the guest's context id and the channel's port. .NET's sockets do not take
/// that address family, so the socket is opened and connected with the C library and read and written through its descriptor.
/// Design: docs/vm-keeper.md#the-channel
/// </summary>
[SupportedOSPlatform("linux")]
public sealed class VsockConnector(uint contextId, uint port) : IGuestConnector
{
    public Task<GuestConnection> ConnectAsync(CancellationToken ct) => Task.Run(() =>
    {
        var fd = VsockNative.Socket(VsockNative.AfVsock, VsockNative.SockStream | VsockNative.SockCloexec, 0);
        if (fd < 0) throw new VmKeeperException($"No vsock socket could be opened (error {Marshal.GetLastPInvokeError()}): load the module vhost_vsock, which the keeper's VMs need.");
        var address = new VsockNative.SockaddrVm { Family = VsockNative.AfVsock, Port = port, ContextId = contextId };
        if (VsockNative.Connect(fd, ref address, Marshal.SizeOf<VsockNative.SockaddrVm>()) != 0)
        {
            var error = Marshal.GetLastPInvokeError();
            VsockNative.Close(fd);
            throw new VmKeeperException($"The VM's channel (vsock context {contextId}, port {port}) does not answer (error {error}): the VM is not running, or its host service's channel is not up yet.");
        }
        var stream = new VsockStream(fd);
        return new GuestConnection(stream, () => stream.EndWriting());
    }, ct);
}

/// <summary>
/// The guest side of the channel on Linux: listens on <c>AF_VSOCK</c> at the channel's port for connections from the machine that runs the VM. It is
/// the host program's own listener, since a system that enforces SELinux, such as Fedora CoreOS, does not let systemd listen on a vsock socket.
/// Design: docs/vm-keeper.md#the-channel
/// </summary>
[SupportedOSPlatform("linux")]
public sealed class VsockListener : IDisposable
{
    private const uint AnyContext = 0xFFFFFFFF;
    private const int Interrupted = 4;
    private const int ConnectionAborted = 103;
    private const int PollMilliseconds = 250;
    private int descriptor;

    /// <summary>Listens on <paramref name="port"/> for any context id; a port in use, or a system without vsock, is refused with the error number.</summary>
    public VsockListener(uint port)
    {
        var fd = VsockNative.Socket(VsockNative.AfVsock, VsockNative.SockStream | VsockNative.SockCloexec, 0);
        if (fd < 0) throw new VmKeeperException($"No vsock socket could be opened (error {Marshal.GetLastPInvokeError()}): this system has no vsock, which the keeper's channel needs.");
        var address = new VsockNative.SockaddrVm { Family = VsockNative.AfVsock, Port = port, ContextId = AnyContext };
        if (VsockNative.Bind(fd, ref address, Marshal.SizeOf<VsockNative.SockaddrVm>()) != 0 || VsockNative.Listen(fd, 16) != 0)
        {
            var error = Marshal.GetLastPInvokeError();
            VsockNative.Close(fd);
            throw new VmKeeperException($"The channel cannot listen on vsock port {port} (error {error}).");
        }
        descriptor = fd;
    }

    /// <summary>
    /// The next connection, as a stream over both directions; <see cref="Dispose"/> ends a wait with an <see cref="ObjectDisposedException"/>.
    /// The wait polls the socket a few times a second: Linux's vsock ends a blocked accept neither at a shutdown nor at a close of the listening
    /// socket, so a listener that only blocked in accept never stopped, and held the guest's shutdown until systemd killed it.
    /// </summary>
    public Task<Stream> AcceptAsync(CancellationToken ct) => Task.Run<Stream>(() =>
    {
        while (true)
        {
            var listening = descriptor;
            if (listening < 0) throw new ObjectDisposedException(nameof(VsockListener));
            ct.ThrowIfCancellationRequested();
            var poll = new VsockNative.PollDescriptor { Descriptor = listening, Events = VsockNative.PollIn };
            var ready = VsockNative.Poll(ref poll, 1, PollMilliseconds);
            if (ready == 0) continue;
            if (ready < 0)
            {
                var pollError = Marshal.GetLastPInvokeError();
                if (pollError == Interrupted) continue;
                if (descriptor < 0) throw new ObjectDisposedException(nameof(VsockListener));
                throw new IOException($"Waiting for a connection of the channel failed (error {pollError}).");
            }
            // a descriptor closed by Dispose while the poll ran
            if ((poll.ReturnedEvents & VsockNative.PollInvalid) != 0 || descriptor < 0) throw new ObjectDisposedException(nameof(VsockListener));
            // a blocking accept: its flags are the new connection's, and the stream reads and writes blocking; after a poll that saw a
            // connection waiting it returns at once
            var fd = VsockNative.Accept(listening, 0, 0, VsockNative.SockCloexec);
            if (fd >= 0) return new VsockStream(fd);
            var error = Marshal.GetLastPInvokeError();
            // interrupted, or a connection that went away before it was taken: wait for the next
            if (error is Interrupted or ConnectionAborted) continue;
            if (descriptor < 0) throw new ObjectDisposedException(nameof(VsockListener));
            throw new IOException($"Accepting a connection of the channel failed (error {error}).");
        }
    }, ct);

    public void Dispose()
    {
        var fd = Interlocked.Exchange(ref descriptor, -1);
        if (fd < 0) return;
        // the wait in AcceptAsync sees the descriptor gone at its next poll
        VsockNative.Close(fd);
    }
}

/// <summary>The C library's calls and the address of the <c>AF_VSOCK</c> family, which .NET's sockets do not take.</summary>
[SupportedOSPlatform("linux")]
internal static partial class VsockNative
{
    public const int AfVsock = 40;
    public const int SockStream = 1;
    public const int SockCloexec = 0x80000;
    public const short PollIn = 0x1;
    public const short PollInvalid = 0x20;
    public const int ShutWrite = 1;
    public const int ShutBoth = 2;

    [StructLayout(LayoutKind.Sequential)]
    public struct SockaddrVm
    {
        public ushort Family;
        public ushort Reserved;
        public uint Port;
        public uint ContextId;
        public uint Flags;
    }

    [LibraryImport("libc", EntryPoint = "socket", SetLastError = true)]
    public static partial int Socket(int domain, int type, int protocol);

    [LibraryImport("libc", EntryPoint = "connect", SetLastError = true)]
    public static partial int Connect(int fd, ref SockaddrVm address, int length);

    [LibraryImport("libc", EntryPoint = "bind", SetLastError = true)]
    public static partial int Bind(int fd, ref SockaddrVm address, int length);

    [LibraryImport("libc", EntryPoint = "listen", SetLastError = true)]
    public static partial int Listen(int fd, int backlog);

    [StructLayout(LayoutKind.Sequential)]
    public struct PollDescriptor
    {
        public int Descriptor;
        public short Events;
        public short ReturnedEvents;
    }

    [LibraryImport("libc", EntryPoint = "poll", SetLastError = true)]
    public static partial int Poll(ref PollDescriptor descriptor, nuint count, int timeoutMilliseconds);

    [LibraryImport("libc", EntryPoint = "accept4", SetLastError = true)]
    public static partial int Accept(int fd, nint address, nint length, int flags);

    [LibraryImport("libc", EntryPoint = "read", SetLastError = true)]
    public static unsafe partial nint Read(int fd, byte* buffer, nint count);

    [LibraryImport("libc", EntryPoint = "write", SetLastError = true)]
    public static unsafe partial nint Write(int fd, byte* buffer, nint count);

    [LibraryImport("libc", EntryPoint = "shutdown", SetLastError = true)]
    public static partial int Shutdown(int fd, int how);

    [LibraryImport("libc", EntryPoint = "close", SetLastError = true)]
    public static partial int Close(int fd);
}

/// <summary>
/// A blocking stream over a socket's descriptor, both directions; the channel carries one command per connection, so blocking calls on pool threads
/// are enough.
/// </summary>
[SupportedOSPlatform("linux")]
internal sealed class VsockStream(int fd) : Stream, IOrderlyClose
{
    private const int Interrupted = 4;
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
            fixed (byte* p = &buffer[offset]) n = VsockNative.Read(Fd, p, count);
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
            fixed (byte* p = &buffer[offset]) n = VsockNative.Write(Fd, p, count);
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

    /// <summary>Closes the sending side, so the other end reads the end of the input, and keeps the receiving side open.</summary>
    public void EndWriting() => VsockNative.Shutdown(Fd, VsockNative.ShutWrite);

    /// <summary>
    /// Ends the sending side and waits up to <paramref name="limit"/> for the other end to close, reading and dropping what it still sends.
    /// True when it closed in time. A socket the guest closes first stays in the guest's table until the host's side is torn down; closing
    /// after the host keeps each connection's teardown with the host.
    /// Design: docs/vm-keeper.md#the-channel
    /// </summary>
    public Task<bool> EndAndWaitForCloseAsync(TimeSpan limit) => Task.Run(() =>
    {
        var fd = Fd;
        VsockNative.Shutdown(fd, VsockNative.ShutWrite);
        var deadline = Environment.TickCount64 + (long)limit.TotalMilliseconds;
        var scratch = new byte[4096];
        while (true)
        {
            var left = deadline - Environment.TickCount64;
            if (left <= 0) return false;
            var poll = new VsockNative.PollDescriptor { Descriptor = fd, Events = VsockNative.PollIn };
            var ready = VsockNative.Poll(ref poll, 1, (int)Math.Min(left, int.MaxValue));
            if (ready < 0)
            {
                if (Marshal.GetLastPInvokeError() == Interrupted) continue;
                return false;
            }
            if (ready == 0) return false;
            // readable or hung up: a read of none is the other end's close, and a failed read is a connection already gone
            unsafe
            {
                nint n;
                fixed (byte* p = scratch) n = VsockNative.Read(fd, p, scratch.Length);
                if (n == 0) return true;
                if (n < 0 && Marshal.GetLastPInvokeError() != Interrupted) return true;
            }
        }
    });

    private int Fd => descriptor >= 0 ? descriptor : throw new ObjectDisposedException(nameof(VsockStream));

    protected override void Dispose(bool disposing)
    {
        var fd = Interlocked.Exchange(ref descriptor, -1);
        if (fd >= 0) VsockNative.Close(fd);
        base.Dispose(disposing);
    }
}
