using System.Buffers;
using System.IO.Pipelines;

namespace DbDataKit.Host;

/// <summary>
/// Two connected streams in memory: what one end writes, the other reads. Disposing one end ends the other's reads, and its writes fail with an
/// <see cref="IOException"/>; a read on an end that was disposed answers the end of the stream, as a closed socket does, never another error, since
/// a relay's channel ends every connection it carries when one of them fails with an error it does not expect.
/// </summary>
internal sealed class PipeEnd : Stream
{
    private readonly PipeReader reader;
    private readonly PipeWriter writer;
    private volatile bool disposed;

    private PipeEnd(PipeReader reader, PipeWriter writer)
    {
        this.reader = reader;
        this.writer = writer;
    }

    public static (Stream A, Stream B) Pair()
    {
        var one = new Pipe();
        var two = new Pipe();
        return (new PipeEnd(one.Reader, two.Writer), new PipeEnd(two.Reader, one.Writer));
    }

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => true;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (disposed || buffer.Length == 0) return 0;
        try
        {
            var result = await reader.ReadAsync(cancellationToken);
            var data = result.Buffer;
            if (data.IsEmpty)
            {
                reader.AdvanceTo(data.End);
                return 0;
            }
            var n = (int)Math.Min(buffer.Length, data.Length);
            data.Slice(0, n).CopyTo(buffer.Span);
            reader.AdvanceTo(data.GetPosition(n));
            return n;
        }
        catch (InvalidOperationException) when (disposed)
        {
            // this end was disposed while the read waited
            return 0;
        }
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer, offset, count).GetAwaiter().GetResult();

    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        var result = await writer.WriteAsync(buffer, cancellationToken);
        if (result.IsCompleted) throw new IOException("The other end of the connection was closed.");
    }

    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override void Write(byte[] buffer, int offset, int count) => WriteAsync(buffer, offset, count).GetAwaiter().GetResult();

    public override void Flush() { }

    public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing && !disposed)
        {
            disposed = true;
            writer.Complete();
            reader.CancelPendingRead();
            reader.Complete();
        }
        base.Dispose(disposing);
    }
}
