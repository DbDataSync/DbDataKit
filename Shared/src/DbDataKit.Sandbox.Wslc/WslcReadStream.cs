using System.Runtime.InteropServices.WindowsRuntime;
using System.Runtime.Versioning;
using Windows.Storage.Streams;

namespace DbDataKit.Sandbox.Wslc;

/// <summary>
/// A process's output from wslc as a .NET stream. wslc's output streams take only <see cref="InputStreamOptions.None"/>, so a read waits for
/// all the bytes it asks for or the end of the stream; the adapter of the Windows SDK asks with <c>Partial</c>, which wslc refuses. Each read
/// here asks for at most <paramref name="chunk"/> bytes, so a caller that reads exactly what it expects (the relay's frames) or one byte at a
/// time (an error text) never waits for bytes that are not coming.
/// </summary>
[SupportedOSPlatform("windows10.0.19041.0")]
internal sealed class WslcReadStream(IInputStream input, int chunk) : Stream
{
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        var count = Math.Min(buffer.Length, chunk);
        if (count == 0) return 0;
        var read = await input.ReadAsync(WindowsRuntimeBuffer.Create(count), (uint)count, InputStreamOptions.None).AsTask(cancellationToken).ConfigureAwait(false);
        var n = (int)read.Length;
        if (n > 0) read.ToArray(0, n).CopyTo(buffer);
        return n;
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer, offset, count, CancellationToken.None).GetAwaiter().GetResult();

    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing) input.Dispose();
        base.Dispose(disposing);
    }
}
