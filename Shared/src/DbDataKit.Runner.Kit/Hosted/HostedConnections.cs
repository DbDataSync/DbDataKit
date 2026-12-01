using System.Runtime.CompilerServices;
using System.Text.Json;
using Apache.Arrow;
using DbDataKit.Connections.Api;
using DbDataKit.Connections.Api.Database;
using DbDataKit.Connections.Api.Files;
using DbDataKit.Connections.Api.Http;
using DbDataKit.Runner.Protocol.V1;
using Google.Protobuf;
using Grpc.Core;

namespace DbDataKit.Runner.Kit.Hosted;

/// <summary>
/// The task's side of hosted connections: a slot typed as a connection API (<see cref="IFilesConnection"/>, <see cref="IDatabaseConnection"/>, <see cref="IHttpConnection"/>) opens as a connection handle the runner holds, and every call on it is a
/// message to the runner. The task never receives the connection's address or login. A file and a query's result are data handles: their bytes and rows cross into the task only when its code reads them, and a file read from one
/// connection and written to another is copied by the runner without passing through the task.
/// </summary>
internal static class HostedConnections
{
    /// <summary>The connection API a slot's type asks for, or null when the type is not one (the slot then opens as before).</summary>
    public static ConnectionApiId? ApiOf(Type type) =>
        type == typeof(IFilesConnection) ? FilesApi.Id
        : type == typeof(IDatabaseConnection) ? DatabaseApi.Id
        : type == typeof(IHttpConnection) ? HttpApi.Id
        : null;

    public static async Task<object> OpenAsync(RunnerApi.RunnerApiClient client, Metadata headers, string slot, string role, ConnectionApiId api, CancellationToken ct)
    {
        var channel = new HostedChannel(client, headers);
        var reply = await channel.Unary(() => client.OpenConnectionAsync(new OpenConnectionRequest { Slot = slot, Api = api.ToString(), Role = role }, headers, cancellationToken: ct)).ConfigureAwait(false);
        return api.Name switch
        {
            "files" => new RemoteFilesConnection(channel, reply.Handle),
            "database" => new RemoteDatabaseConnection(channel, reply.Handle, reply.Engine),
            _ => new RemoteHttpConnection(channel, reply.Handle),
        };
    }
}

/// <summary>The client and the run's headers, and the translation of a refused or failed call into the connection API's exception.</summary>
internal sealed class HostedChannel(RunnerApi.RunnerApiClient client, Metadata headers)
{
    public RunnerApi.RunnerApiClient Client { get; } = client;

    public Metadata Headers { get; } = headers;

    public async Task<T> Unary<T>(Func<AsyncUnaryCall<T>> call)
    {
        try
        {
            using var c = call();
            return await c.ResponseAsync.ConfigureAwait(false);
        }
        catch (RpcException e) { throw Translate(e); }
    }

    public static Exception Translate(RpcException e) => HostedWire.FromRpc(e) ?? (Exception)new RunnerProtocolException(e.StatusCode, e.Status.Detail, e);

    public Task CloseAsync(string handle) => Unary(() => Client.CloseHandleAsync(new HandleRef { Handle = handle }, Headers));

    /// <summary>The bytes of a data handle, chunk by chunk as the reader asks for them.</summary>
    public Stream Read(string handle, CancellationToken ct)
    {
        AsyncServerStreamingCall<DataChunk>? call = null;
        return new ChunkReadStream(async token =>
        {
            try
            {
                call ??= Client.ReadData(new HandleRef { Handle = handle }, Headers, cancellationToken: ct);
                if (!await call.ResponseStream.MoveNext(token).ConfigureAwait(false))
                {
                    call.Dispose();
                    return null;
                }

                return call.ResponseStream.Current.Data.Memory;
            }
            catch (RpcException e) { throw Translate(e); }
        });
    }
}

/// <summary>A file of a hosted connection: a data handle read through only when the task's code reads it. Passed to <see cref="IFilesConnection.WriteAsync"/> unread, the runner copies it itself.</summary>
internal sealed class HostedDataStream(HostedChannel channel, string handle, long size) : Stream
{
    private Stream? _content;
    private bool _closed;

    public HostedChannel Channel { get; } = channel;

    public string Handle { get; } = handle;

    /// <summary>Whether no byte of the handle has been asked for yet, so it can still be passed on whole.</summary>
    public bool Unread => _content is null && !_closed;

    /// <summary>The handle is passed on: the runner reads it, and this stream no longer closes it.</summary>
    public void PassedOn() => _closed = true;

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => size >= 0 ? size : throw new NotSupportedException("The store did not say the file's size.");

    public override long Position
    {
        get => _content?.Position ?? 0;
        set => throw new NotSupportedException();
    }

    private Stream Content => _closed ? throw new ObjectDisposedException(nameof(HostedDataStream)) : _content ??= Channel.Read(Handle, CancellationToken.None);

    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => Content.ReadAsync(buffer, cancellationToken);

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => Content.ReadAsync(buffer, offset, count, cancellationToken);

    public override int Read(byte[] buffer, int offset, int count) => Content.Read(buffer, offset, count);

    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override async ValueTask DisposeAsync()
    {
        if (!_closed)
        {
            _closed = true;
            await Channel.CloseAsync(Handle).ConfigureAwait(false);
        }

        await base.DisposeAsync().ConfigureAwait(false);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_closed)
        {
            _closed = true;
            Channel.CloseAsync(Handle).GetAwaiter().GetResult();
        }

        base.Dispose(disposing);
    }
}

internal sealed class RemoteFilesConnection(HostedChannel channel, string handle) : IFilesConnection
{
    public async Task<IReadOnlyList<FileItem>> ListAsync(string folder = "/", bool includeTemporary = false, CancellationToken cancellationToken = default)
    {
        var reply = await channel.Unary(() => channel.Client.FilesListAsync(new FilesListRequest { Handle = handle, Folder = folder, IncludeTemporary = includeTemporary }, channel.Headers, cancellationToken: cancellationToken)).ConfigureAwait(false);
        return [.. reply.Items.Select(i => new FileItem(i.Path, i.Name, i.Size, DateTimeOffset.FromUnixTimeMilliseconds(i.ModifiedUnixMs), i.IsFolder))];
    }

    public async Task<Stream> OpenReadAsync(string path, CancellationToken cancellationToken = default)
    {
        var reply = await channel.Unary(() => channel.Client.FilesOpenAsync(new FilesPathRequest { Handle = handle, Path = path }, channel.Headers, cancellationToken: cancellationToken)).ConfigureAwait(false);
        return new HostedDataStream(channel, reply.Handle, reply.Size);
    }

    public async Task WriteAsync(string path, Stream content, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        try
        {
            using var call = channel.Client.FilesWrite(channel.Headers, cancellationToken: cancellationToken);
            // a file of this run that the task has not read is copied by the runner: its bytes never enter the task
            if (content is HostedDataStream { Unread: true } data && ReferenceEquals(data.Channel, channel))
            {
                await call.RequestStream.WriteAsync(new FilesWriteRequest { Header = new FilesWriteHeader { Handle = handle, Path = path, Source = data.Handle } }, cancellationToken).ConfigureAwait(false);
                data.PassedOn();
            }
            else
            {
                await call.RequestStream.WriteAsync(new FilesWriteRequest { Header = new FilesWriteHeader { Handle = handle, Path = path } }, cancellationToken).ConfigureAwait(false);
                var buffer = new byte[HostedWire.MaxChunkBytes];
                int n;
                while ((n = await content.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                    await call.RequestStream.WriteAsync(new FilesWriteRequest { Data = ByteString.CopyFrom(buffer, 0, n) }, cancellationToken).ConfigureAwait(false);
            }

            await call.RequestStream.WriteAsync(new FilesWriteRequest { Complete = true }, cancellationToken).ConfigureAwait(false);
            await call.RequestStream.CompleteAsync().ConfigureAwait(false);
            await call.ResponseAsync.ConfigureAwait(false);
        }
        catch (RpcException e) { throw HostedChannel.Translate(e); }
    }

    public async Task<FileMoved> MoveAsync(string from, string to, FileMoveOptions? options = null, CancellationToken cancellationToken = default)
    {
        options ??= new FileMoveOptions();
        var method = options.Method switch
        {
            FileMoveMethod.RenameOnly => FileMoveMethodMessage.RenameOnly,
            FileMoveMethod.CopyThenDelete => FileMoveMethodMessage.CopyThenDelete,
            _ => FileMoveMethodMessage.RenameOrCopy,
        };
        var reply = await channel.Unary(() => channel.Client.FilesMoveAsync(new FilesMoveRequest { Handle = handle, From = from, To = to, Method = method, LogCopy = options.LogCopy }, channel.Headers, cancellationToken: cancellationToken)).ConfigureAwait(false);
        return reply.Copied ? FileMoved.Copied : FileMoved.Renamed;
    }

    public async Task DeleteAsync(string path, CancellationToken cancellationToken = default) =>
        await channel.Unary(() => channel.Client.FilesDeleteAsync(new FilesPathRequest { Handle = handle, Path = path }, channel.Headers, cancellationToken: cancellationToken)).ConfigureAwait(false);

    public async ValueTask DisposeAsync() => await channel.CloseAsync(handle).ConfigureAwait(false);
}

internal sealed class RemoteDatabaseConnection(HostedChannel channel, string handle, string engine) : IDatabaseConnection
{
    public string Engine { get; } = engine;

    private DatabaseCommandMessage Message(DatabaseCommand command, int batchRows)
    {
        ArgumentNullException.ThrowIfNull(command);
        var message = new DatabaseCommandMessage { Handle = handle, Text = command.Text, BatchRows = batchRows, TimeoutMs = command.Timeout is { } t ? (long)Math.Ceiling(t.TotalMilliseconds) : 0 };
        foreach (var (name, value) in command.Parameters ?? new Dictionary<string, object?>()) message.Parameters[name] = HostedWire.ToValue(value);
        return message;
    }

    public async Task<IDatabaseResult> QueryAsync(DatabaseCommand command, int batchRows = 8192, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(batchRows, 1);
        var message = Message(command, batchRows);
        var reply = await channel.Unary(() => channel.Client.DatabaseQueryAsync(message, channel.Headers, cancellationToken: cancellationToken)).ConfigureAwait(false);
        return new RemoteResult(channel, reply.Handle, HostedWire.ReadSchema(reply.ArrowSchema));
    }

    public async Task<long> ExecuteAsync(DatabaseCommand command, CancellationToken cancellationToken = default)
    {
        var message = Message(command, 0);
        return (await channel.Unary(() => channel.Client.DatabaseExecuteAsync(message, channel.Headers, cancellationToken: cancellationToken)).ConfigureAwait(false)).Rows;
    }

    public async Task<long> WriteAsync(DatabaseTable table, IAsyncEnumerable<RecordBatch> batches, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(batches);
        await using var rows = batches.GetAsyncEnumerator(cancellationToken);
        if (!await rows.MoveNextAsync().ConfigureAwait(false)) return 0;
        var first = rows.Current;
        try
        {
            using var call = channel.Client.DatabaseWrite(channel.Headers, cancellationToken: cancellationToken);
            await call.RequestStream.WriteAsync(new DatabaseWriteRequest { Header = new DatabaseWriteHeader { Handle = handle, Schema = table.Schema ?? "", Table = table.Name } }, cancellationToken).ConfigureAwait(false);
            await HostedWire.WriteBatchesAsync(first.Schema, Rest(first, rows), chunk => call.RequestStream.WriteAsync(new DatabaseWriteRequest { Data = ByteString.CopyFrom(chunk.Span) }, cancellationToken), disposeBatches: false, cancellationToken).ConfigureAwait(false);
            await call.RequestStream.WriteAsync(new DatabaseWriteRequest { Complete = true }, cancellationToken).ConfigureAwait(false);
            await call.RequestStream.CompleteAsync().ConfigureAwait(false);
            return (await call.ResponseAsync.ConfigureAwait(false)).Rows;
        }
        catch (RpcException e) { throw HostedChannel.Translate(e); }

        static async IAsyncEnumerable<RecordBatch> Rest(RecordBatch first, IAsyncEnumerator<RecordBatch> rest)
        {
            yield return first;
            while (await rest.MoveNextAsync().ConfigureAwait(false)) yield return rest.Current;
        }
    }

    public async IAsyncEnumerable<DatabaseCatalogEntry> ReadCatalogAsync(DatabaseCatalogRequest? request = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var query = new DatabaseCatalogQuery { Handle = handle };
        if (request?.Schema is { } schema) query.Schema = schema;
        if (request?.Table is { } table) query.Table = table;
        using var call = channel.Client.DatabaseCatalog(query, channel.Headers, cancellationToken: cancellationToken);
        while (true)
        {
            DatabaseCatalogItem item;
            try
            {
                if (!await call.ResponseStream.MoveNext(cancellationToken).ConfigureAwait(false)) yield break;
                item = call.ResponseStream.Current;
            }
            catch (RpcException e) { throw HostedChannel.Translate(e); }

            yield return new DatabaseCatalogEntry(item.HasCatalog ? item.Catalog : null, item.HasSchema ? item.Schema : null, item.Name, item.IsView ? DatabaseObjectKind.View : DatabaseObjectKind.Table,
                HostedWire.ReadSchema(item.ArrowSchema), [.. item.PrimaryKey]);
        }
    }

    public async ValueTask DisposeAsync() => await channel.CloseAsync(handle).ConfigureAwait(false);

    private sealed class RemoteResult(HostedChannel channel, string handle, Schema schema) : IDatabaseResult
    {
        private bool _read;
        private bool _closed;

        public Schema Schema { get; } = schema;

        public async IAsyncEnumerable<RecordBatch> ReadBatchesAsync([EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            if (_read) throw new ConnectionApiException(new ConnectionApiFailure(ConnectionApiFailureKind.Unsupported, "result-read"), "The result was read already: run the query again to read its rows again.");
            _read = true;
            await using var bytes = channel.Read(handle, cancellationToken);
            await foreach (var batch in HostedWire.ReadBatchesAsync(bytes, cancellationToken).ConfigureAwait(false)) yield return batch;
        }

        public async ValueTask DisposeAsync()
        {
            if (_closed) return;
            _closed = true;
            await channel.CloseAsync(handle).ConfigureAwait(false);
        }
    }
}

internal sealed class RemoteHttpConnection(HostedChannel channel, string handle) : IHttpConnection
{
    public async Task<HttpApiResponse> SendAsync(HttpApiRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var message = new HttpSendRequest { Handle = handle, Method = request.Method, Path = request.Path };
        message.Query.AddRange(Query(request.Query));
        foreach (var (name, value) in request.Headers) message.Headers[name] = value;
        if (request.Body is { } body) message.Body = ByteString.CopyFrom(body);
        if (request.ContentType is { } type) message.ContentType = type;
        if (request.IdempotencyKey is { } key) message.IdempotencyKey = key;
        var reply = await channel.Unary(() => channel.Client.HttpSendAsync(message, channel.Headers, cancellationToken: cancellationToken)).ConfigureAwait(false);
        return new HttpApiResponse(reply.Status, reply.Headers.ToDictionary(h => h.Key, h => (IReadOnlyList<string>)[.. h.Value.Values], StringComparer.OrdinalIgnoreCase), reply.Body.ToByteArray());
    }

    public async IAsyncEnumerable<HttpApiPage> PagesAsync(string path, HttpPaging paging, IReadOnlyList<KeyValuePair<string, string?>>? query = null, string? resumeFrom = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paging);
        var style = Paging(paging);
        var resume = resumeFrom;
        for (var number = 1; ; number++)
        {
            var request = new HttpPageRequest { Handle = handle, Path = path, Paging = style };
            request.Query.AddRange(Query(query ?? []));
            if (resume is not null) request.Resume = resume;
            var reply = await channel.Unary(() => channel.Client.HttpPageAsync(request, channel.Headers, cancellationToken: cancellationToken)).ConfigureAwait(false);
            if (!reply.HasPage) yield break;
            var items = reply.ItemsJson.Select(j =>
            {
                using var document = JsonDocument.Parse(j);
                return document.RootElement.Clone();
            }).ToList();
            resume = reply.HasResume ? reply.Resume : null;
            yield return new HttpApiPage(number, items, resume);
            if (resume is null) yield break;
        }
    }

    public async ValueTask DisposeAsync() => await channel.CloseAsync(handle).ConfigureAwait(false);

    private static IEnumerable<HttpQueryParameter> Query(IReadOnlyList<KeyValuePair<string, string?>> query) =>
        query.Select(q => q.Value is null ? new HttpQueryParameter { Name = q.Key } : new HttpQueryParameter { Name = q.Key, Value = q.Value });

    private static HttpPagingMessage Paging(HttpPaging paging)
    {
        var message = paging switch
        {
            HttpOffsetPaging o => new HttpPagingMessage { Style = "offset", PageSize = o.PageSize, OffsetParameter = o.OffsetParameter, LimitParameter = o.LimitParameter },
            HttpCursorPaging c => new HttpPagingMessage { Style = "cursor", PageSize = c.PageSize ?? 0, CursorParameter = c.CursorParameter, NextCursorPath = c.NextCursorPath, LimitParameter = c.LimitParameter ?? "" },
            HttpLinkHeaderPaging => new HttpPagingMessage { Style = "link" },
            _ => throw new ConnectionApiException(new ConnectionApiFailure(ConnectionApiFailureKind.Unsupported, "paging-style"), $"The paging style {paging.GetType().Name} is not one the HTTP connection API version 1 has."),
        };
        if (paging.ItemsPath is { } items) message.ItemsPath = items;
        return message;
    }

    /// <summary>The paging a message describes, as the HTTP connection API takes it (the runner's side).</summary>
    public static HttpPaging FromMessage(HttpPagingMessage message) => message.Style switch
    {
        "offset" => new HttpOffsetPaging { ItemsPath = message.HasItemsPath ? message.ItemsPath : null, PageSize = message.PageSize, OffsetParameter = message.OffsetParameter, LimitParameter = message.LimitParameter },
        "cursor" => new HttpCursorPaging
        {
            ItemsPath = message.HasItemsPath ? message.ItemsPath : null, CursorParameter = message.CursorParameter, NextCursorPath = message.NextCursorPath,
            LimitParameter = message.LimitParameter.Length == 0 ? null : message.LimitParameter, PageSize = message.PageSize == 0 ? null : message.PageSize,
        },
        "link" => new HttpLinkHeaderPaging { ItemsPath = message.HasItemsPath ? message.ItemsPath : null },
        _ => throw new ConnectionApiException(new ConnectionApiFailure(ConnectionApiFailureKind.Unsupported, "paging-style"), $"The paging style '{message.Style}' is not one the HTTP connection API version 1 has (offset, cursor, link)."),
    };
}
