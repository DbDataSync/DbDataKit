using System.Globalization;
using System.Runtime.CompilerServices;
using Apache.Arrow;
using Apache.Arrow.Ipc;
using DbDataKit.Connections.Api;
using DbDataKit.Runner.Protocol;
using DbDataKit.Runner.Protocol.V1;
using Google.Protobuf;
using Grpc.Core;

namespace DbDataKit.Runner.Kit.Hosted;

/// <summary>
/// How the hosted connection calls of the runner protocol carry what the connection APIs pass: a classified failure in a trailer, a parameter's value, rows as an Arrow IPC stream in chunks of at most 1 MiB, and a schema on its own.
/// The task's side and the runner's side both use it, so the two read each other's messages the same way.
/// </summary>
internal static class HostedWire
{
    /// <summary>The trailer of a refused or failed call that holds its classified failure as <c>&lt;kind&gt;:&lt;code&gt;</c>.</summary>
    public const string FailureTrailer = "x-dbdatakit-connection-failure";

    public const int MaxChunkBytes = RunnerProtocolNames.MaxChunkBytes;

    /// <summary>The call's failure as a gRPC status: the kind decides the status code, the trailer carries the kind and the code, and the detail is the exception's message, which a connector writes without a login or a value.</summary>
    public static RpcException ToRpc(ConnectionApiException e)
    {
        var code = e.Failure.Kind switch
        {
            ConnectionApiFailureKind.Permission or ConnectionApiFailureKind.Login => StatusCode.PermissionDenied,
            ConnectionApiFailureKind.NotFound => StatusCode.NotFound,
            ConnectionApiFailureKind.Timeout => StatusCode.DeadlineExceeded,
            ConnectionApiFailureKind.RateLimited => StatusCode.ResourceExhausted,
            ConnectionApiFailureKind.Network or ConnectionApiFailureKind.Unavailable => StatusCode.Unavailable,
            ConnectionApiFailureKind.Syntax => StatusCode.InvalidArgument,
            _ => StatusCode.FailedPrecondition,
        };
        var trailers = new Metadata { { FailureTrailer, $"{e.Failure.Kind}:{e.Failure.Code}" } };
        return new RpcException(new Status(code, e.Message), trailers);
    }

    /// <summary>The connection API's exception a refused or failed call stands for, or null when the status carries no classified failure (a protocol error).</summary>
    public static ConnectionApiException? FromRpc(RpcException e)
    {
        var value = e.Trailers.GetValue(FailureTrailer);
        if (value is null) return null;
        var colon = value.IndexOf(':', StringComparison.Ordinal);
        var kindText = colon < 0 ? value : value[..colon];
        var code = colon < 0 ? "" : value[(colon + 1)..];
        var kind = Enum.TryParse<ConnectionApiFailureKind>(kindText, ignoreCase: false, out var parsed) ? parsed : ConnectionApiFailureKind.Other;
        return new ConnectionApiException(new ConnectionApiFailure(kind, code), e.Status.Detail, e);
    }

    // ---- parameter values

    public static DatabaseValue ToValue(object? value) => value switch
    {
        null or DBNull => new DatabaseValue { IsNull = true },
        int i => new DatabaseValue { Int32Value = i },
        long l => new DatabaseValue { Int64Value = l },
        short s => new DatabaseValue { Int32Value = s },
        byte b => new DatabaseValue { Int32Value = b },
        decimal d => new DatabaseValue { DecimalValue = d.ToString(CultureInfo.InvariantCulture) },
        string t => new DatabaseValue { TextValue = t },
        DateTime dt => new DatabaseValue { DateTimeValue = dt.ToString("o", CultureInfo.InvariantCulture) },
        DateTimeOffset dto => new DatabaseValue { DateTimeOffsetValue = dto.ToString("o", CultureInfo.InvariantCulture) },
        DateOnly date => new DatabaseValue { DateValue = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) },
        byte[] bytes => new DatabaseValue { BytesValue = ByteString.CopyFrom(bytes) },
        bool flag => new DatabaseValue { BoolValue = flag },
        double f => new DatabaseValue { DoubleValue = f },
        float f => new DatabaseValue { DoubleValue = f },
        Guid g => new DatabaseValue { GuidValue = g.ToString("D") },
        _ => throw new ConnectionApiException(new ConnectionApiFailure(ConnectionApiFailureKind.Unsupported, "parameter-type"),
            $"A parameter of type {value.GetType().Name} cannot be sent to a hosted database connection; give it as int, long, decimal, double, bool, string, DateTime, DateTimeOffset, DateOnly, Guid or byte[]."),
    };

    public static object? FromValue(DatabaseValue value) => value.ValueCase switch
    {
        DatabaseValue.ValueOneofCase.None or DatabaseValue.ValueOneofCase.IsNull => null,
        DatabaseValue.ValueOneofCase.Int32Value => value.Int32Value,
        DatabaseValue.ValueOneofCase.Int64Value => value.Int64Value,
        DatabaseValue.ValueOneofCase.DecimalValue => decimal.Parse(value.DecimalValue, NumberStyles.Number, CultureInfo.InvariantCulture),
        DatabaseValue.ValueOneofCase.TextValue => value.TextValue,
        DatabaseValue.ValueOneofCase.DateTimeValue => DateTime.Parse(value.DateTimeValue, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
        DatabaseValue.ValueOneofCase.DateTimeOffsetValue => DateTimeOffset.Parse(value.DateTimeOffsetValue, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
        DatabaseValue.ValueOneofCase.DateValue => DateOnly.ParseExact(value.DateValue, "yyyy-MM-dd", CultureInfo.InvariantCulture),
        DatabaseValue.ValueOneofCase.BytesValue => value.BytesValue.ToByteArray(),
        DatabaseValue.ValueOneofCase.BoolValue => value.BoolValue,
        DatabaseValue.ValueOneofCase.DoubleValue => value.DoubleValue,
        DatabaseValue.ValueOneofCase.GuidValue => Guid.Parse(value.GuidValue),
        _ => throw new FormatException($"The parameter value {value.ValueCase} is not one this runner reads."),
    };

    // ---- Arrow

    /// <summary>A schema on its own, as an Arrow IPC stream with no record batch.</summary>
    public static ByteString SchemaBytes(Schema schema)
    {
        using var buffer = new MemoryStream();
        using (var writer = new ArrowStreamWriter(buffer, schema, leaveOpen: true))
        {
            writer.WriteStart();
            writer.WriteEnd();
        }

        return ByteString.CopyFrom(buffer.GetBuffer(), 0, (int)buffer.Length);
    }

    public static Schema ReadSchema(ByteString bytes)
    {
        using var reader = new ArrowStreamReader(new MemoryStream(bytes.ToByteArray()));
        return reader.Schema;
    }

    /// <summary>
    /// Writes the batches as one Arrow IPC stream and hands it on in chunks of at most 1 MiB, each as soon as it is full or a batch ends. <paramref name="disposeBatches"/> disposes each batch once written: for batches this code
    /// read itself, never for a caller's own.
    /// </summary>
    public static async Task WriteBatchesAsync(Schema schema, IAsyncEnumerable<RecordBatch> batches, Func<ReadOnlyMemory<byte>, Task> send, bool disposeBatches, CancellationToken ct)
    {
        await using var chunks = new ChunkWriteStream(send);
        using (var writer = new ArrowStreamWriter(chunks, schema, leaveOpen: true))
        {
            await writer.WriteStartAsync(ct).ConfigureAwait(false);
            await foreach (var batch in batches.WithCancellation(ct).ConfigureAwait(false))
            {
                try { await writer.WriteRecordBatchAsync(batch, ct).ConfigureAwait(false); }
                finally
                {
                    if (disposeBatches) batch.Dispose();
                }

                await chunks.FlushAsync(ct).ConfigureAwait(false);
            }

            await writer.WriteEndAsync(ct).ConfigureAwait(false);
        }

        await chunks.FlushAsync(ct).ConfigureAwait(false);
    }

    /// <summary>The record batches of an Arrow IPC stream, read as the caller asks for each.</summary>
    public static async IAsyncEnumerable<RecordBatch> ReadBatchesAsync(Stream stream, [EnumeratorCancellation] CancellationToken ct)
    {
        using var reader = new ArrowStreamReader(stream, leaveOpen: true);
        while (await reader.ReadNextRecordBatchAsync(ct).ConfigureAwait(false) is { } batch) yield return batch;
    }
}

/// <summary>A stream to read that takes its bytes from a sequence of chunks, asking for the next one only when the last is used up; a null chunk ends it.</summary>
internal sealed class ChunkReadStream(Func<CancellationToken, ValueTask<ReadOnlyMemory<byte>?>> next) : Stream
{
    private ReadOnlyMemory<byte> _current;
    private bool _ended;
    private long _position;

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => _position;
        set => throw new NotSupportedException();
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        while (_current.IsEmpty)
        {
            if (_ended) return 0;
            var chunk = await next(cancellationToken).ConfigureAwait(false);
            if (chunk is null)
            {
                _ended = true;
                return 0;
            }

            _current = chunk.Value;
        }

        var n = Math.Min(buffer.Length, _current.Length);
        _current[..n].CopyTo(buffer);
        _current = _current[n..];
        _position += n;
        return n;
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}

/// <summary>A stream to write that gathers bytes and hands them on in chunks of at most 1 MiB: when a chunk is full, and on a flush.</summary>
internal sealed class ChunkWriteStream(Func<ReadOnlyMemory<byte>, Task> send) : Stream
{
    private readonly byte[] _buffer = new byte[HostedWire.MaxChunkBytes];
    private int _used;
    private long _position;

    public override bool CanRead => false;
    public override bool CanSeek => false;
    public override bool CanWrite => true;
    public override long Length => _position;

    public override long Position
    {
        get => _position;
        set => throw new NotSupportedException();
    }

    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        while (!buffer.IsEmpty)
        {
            var n = Math.Min(buffer.Length, _buffer.Length - _used);
            buffer[..n].CopyTo(_buffer.AsMemory(_used));
            _used += n;
            _position += n;
            buffer = buffer[n..];
            if (_used == _buffer.Length) await FlushAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override void Write(byte[] buffer, int offset, int count) => WriteAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

    public override async Task FlushAsync(CancellationToken cancellationToken)
    {
        if (_used == 0) return;
        // the receiver may keep the chunk: it gets a copy, and the buffer is reused
        var chunk = _buffer.AsSpan(0, _used).ToArray();
        _used = 0;
        await send(chunk).ConfigureAwait(false);
    }

    public override void Flush() => FlushAsync(CancellationToken.None).GetAwaiter().GetResult();

    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
}
