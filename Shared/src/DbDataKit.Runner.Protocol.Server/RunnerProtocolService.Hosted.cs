using System.Text.Json;
using DbDataKit.Connections.Api;
using DbDataKit.Connections.Api.Database;
using DbDataKit.Connections.Api.Files;
using DbDataKit.Connections.Api.Http;
using DbDataKit.Jobs.Hosted;
using DbDataKit.Runner.Protocol.V1;
using Google.Protobuf;
using Grpc.Core;

namespace DbDataKit.Runner.Protocol.Server;

/// <summary>
/// The hosted connection calls: a slot of the run opens as a connection handle served by the connector runtime (<see cref="IConnectorRuntime"/>), and each call names a handle of this run. The runtime's connection checks, traces and
/// audits every call; this side only carries the call and its answer, and keeps the run's handles (<see cref="HostedHandles"/>).
/// </summary>
internal sealed partial class RunnerProtocolService
{
    private static HostedHandles Hosted(RunSession session) =>
        session.Hosted ?? throw Refuse(StatusCode.FailedPrecondition, "This runner hosts no connections: a slot is opened with ResolveConnection.");

    /// <summary>
    /// <see cref="Guard{T}(Func{Task{T}})"/> for a hosted call: a failure the connection met (a driver's exception inside the classified one) is kept with the run as its detail, for an administrator of
    /// the runner, and the task gets the classified failure with the detail's id in its message. A refusal of the runtime's own (no inner exception) carries nothing more.
    /// Design: docs/error-handling.md#who-reads-a-failures-detail
    /// </summary>
    [DbDataKit.Failures.FailureEdge("a call of the runner protocol")]
    private static Task<T> Guard<T>(ServerCallContext context, Func<Task<T>> body) => Guard(async () =>
    {
        try
        {
            return await body().ConfigureAwait(false);
        }
        catch (ConnectionApiException ex) when (ex.InnerException is not null && RunTokenInterceptor.TrySessionOf(context) is { Started: true } session)
        {
            var detail = DbDataKit.Failures.FailureLog.Detail(ex, "a hosted connection's call");
            var kept = await session.Backend.KeepFailureAsync(detail, CancellationToken.None).ConfigureAwait(false);
            if (!kept) throw;
            throw new ConnectionApiException(ex.Failure, $"{ex.Message} (failure {detail.Id})", ex);
        }
    });

    private static ConnectionApiException Invalid(string code, string message) => new(new ConnectionApiFailure(ConnectionApiFailureKind.Syntax, code), message);

    public override Task<OpenConnectionReply> OpenConnection(OpenConnectionRequest request, ServerCallContext context) => Guard(context, async () =>
    {
        var session = Started(context);
        var handles = Hosted(session);
        if (string.IsNullOrWhiteSpace(request.Slot)) throw Refuse(StatusCode.InvalidArgument, "The slot has no name.");
        var role = string.IsNullOrEmpty(request.Role) ? "default" : request.Role;
        if (role is not ("default" or "read" or "write")) throw Refuse(StatusCode.InvalidArgument, $"The login role '{role}' is not one of default, read or write.");
        var api = request.Api switch
        {
            "files/1" => FilesApi.Id,
            "database/1" => DatabaseApi.Id,
            "http/1" => HttpApi.Id,
            DbDataKit.Jobs.ModelApi.Id => HostedModels.Id,
            _ => throw new ConnectionApiException(new ConnectionApiFailure(ConnectionApiFailureKind.Unsupported, "unknown-api"), $"'{request.Api}' is not a connection API this runner serves (files/1, database/1, http/1, {DbDataKit.Jobs.ModelApi.Id})."),
        };
        if (api == HostedModels.Id) return await OpenModelAsync(session, handles, request.Slot, context.CancellationToken).ConfigureAwait(false);
        // only a slot the run was started with: the handles are the channel's bindings as they were when the run began
        if (!session.Grant.Start.ConnectionHandles.TryGetValue(request.Slot, out var connection))
            throw new ConnectionApiException(new ConnectionApiFailure(ConnectionApiFailureKind.Permission, "slot-not-bound"),
                $"The slot '{request.Slot}' is not one this run was given: it is not declared by the task, or it has no binding in channel '{session.Grant.Start.Task.Channel}'.");
        role = ReadLoginRole(session.Grant.Start, request.Slot, role, message => new ConnectionApiException(new ConnectionApiFailure(ConnectionApiFailureKind.Permission, "read-login-only"), message));
        var dryRun = RunnerProtocol.IsSet(session.Grant.Start.Inputs, RunnerProtocol.DryRunInput);
        var record = RunnerProtocol.IsSet(session.Grant.Start.Inputs, RunnerProtocol.RecordHttpInput);
        var hosted = await handles.Runtime.OpenAsync(new HostedOpenRequest(session.Grant.Start.RunId, session.Grant.Start.Task, request.Slot, connection, api, role, dryRun, record), context.CancellationToken).ConfigureAwait(false);
        string handle;
        try { handle = handles.Add(hosted); }
        catch
        {
            await hosted.Connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        return new OpenConnectionReply { Handle = handle, Api = hosted.Api.ToString(), Connection = hosted.Name, Engine = hosted.Engine, ReadOnly = hosted.ReadOnly };
    });

    public override Task<CloseHandleReply> CloseHandle(HandleRef request, ServerCallContext context) => Guard(context, async () =>
    {
        await Hosted(Started(context)).CloseAsync(request.Handle).ConfigureAwait(false);
        return new CloseHandleReply();
    });

    public override async Task ReadData(HandleRef request, IServerStreamWriter<DataChunk> responseStream, ServerCallContext context)
    {
        await Guard(context, async () =>
        {
            var session = Started(context);
            var handles = Hosted(session);
            var ct = context.CancellationToken;
            if (handles.Data<HostedData>(request.Handle) is HostedFile file)
            {
                var buffer = new byte[RunnerProtocolNames.MaxChunkBytes];
                int read;
                while ((read = await file.Content.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    session.NoteChunk(upload: false, read);
                    await responseStream.WriteAsync(new DataChunk { Data = ByteString.CopyFrom(buffer, 0, read) }).ConfigureAwait(false);
                }
            }
            else
            {
                var rows = handles.Data<HostedRows>(request.Handle);
                await HostedWire.WriteBatchesAsync(rows.Result.Schema, rows.Result.ReadBatchesAsync(ct), async chunk =>
                {
                    session.NoteChunk(upload: false, chunk.Length);
                    await responseStream.WriteAsync(new DataChunk { Data = ByteString.CopyFrom(chunk.Span) }).ConfigureAwait(false);
                }, disposeBatches: true, ct).ConfigureAwait(false);
            }

            // a file and a result are read once: the handle is done with
            await handles.CloseAsync(request.Handle).ConfigureAwait(false);
            return Empty.Instance;
        }).ConfigureAwait(false);
    }

    // ---- files

    public override Task<FilesListReply> FilesList(FilesListRequest request, ServerCallContext context) => Guard(context, async () =>
    {
        var files = Hosted(Started(context)).Connection<IFilesConnection>(request.Handle, FilesApi.Id);
        var items = await files.ListAsync(request.Folder.Length == 0 ? "/" : request.Folder, request.IncludeTemporary, context.CancellationToken).ConfigureAwait(false);
        var reply = new FilesListReply();
        reply.Items.AddRange(items.Select(i => new FileItemMessage { Path = i.Path, Name = i.Name, Size = i.Size, ModifiedUnixMs = i.Modified.ToUnixTimeMilliseconds(), IsFolder = i.IsFolder }));
        return reply;
    });

    public override Task<DataHandleReply> FilesOpen(FilesPathRequest request, ServerCallContext context) => Guard(context, async () =>
    {
        var handles = Hosted(Started(context));
        var files = handles.Connection<IFilesConnection>(request.Handle, FilesApi.Id);
        var content = await files.OpenReadAsync(request.Path, context.CancellationToken).ConfigureAwait(false);
        long size;
        try { size = content.CanSeek ? content.Length : -1; }
        catch (NotSupportedException) { size = -1; }

        string handle;
        try { handle = handles.Add(new HostedFile(request.Handle, content, size)); }
        catch
        {
            await content.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        return new DataHandleReply { Handle = handle, Size = size };
    });

    public override async Task<FilesWriteReply> FilesWrite(IAsyncStreamReader<FilesWriteRequest> requestStream, ServerCallContext context) => await Guard(context, async () =>
    {
        var session = Started(context);
        var handles = Hosted(session);
        var ct = context.CancellationToken;
        if (!await requestStream.MoveNext(ct).ConfigureAwait(false) || requestStream.Current.PartCase != FilesWriteRequest.PartOneofCase.Header)
            throw Invalid("write-header", "A file write starts with its header (the connection and the path).");
        var header = requestStream.Current.Header;
        var files = handles.Connection<IFilesConnection>(header.Handle, FilesApi.Id);
        var completed = false;
        Stream content;
        if (header.Source.Length > 0)
        {
            // a file of this run copied by the runner: its bytes never pass through the task
            content = handles.Data<HostedFile>(header.Source).Content;
            if (!await requestStream.MoveNext(ct).ConfigureAwait(false) || requestStream.Current.PartCase != FilesWriteRequest.PartOneofCase.Complete || !requestStream.Current.Complete)
                throw Invalid("write-source", "A file write from a data handle has its header, then complete, and no data of its own.");
            completed = true;
        }
        else
        {
            content = new ChunkReadStream(async token =>
            {
                if (!await requestStream.MoveNext(token).ConfigureAwait(false))
                {
                    if (!completed) throw Invalid("write-incomplete", "The file write ended without its complete message; nothing was written.");
                    return null;
                }

                var part = requestStream.Current;
                if (completed) throw Invalid("write-after-complete", "The file write sent more after its complete message.");
                switch (part.PartCase)
                {
                    case FilesWriteRequest.PartOneofCase.Data:
                        if (part.Data.Length > RunnerProtocolNames.MaxChunkBytes)
                            throw Invalid("chunk-too-large", $"A chunk of {part.Data.Length} bytes is over the limit of {RunnerProtocolNames.MaxChunkBytes} (1 MiB).");
                        session.NoteChunk(upload: true, part.Data.Length);
                        return part.Data.Memory;
                    case FilesWriteRequest.PartOneofCase.Complete:
                        completed = part.Complete;
                        if (!completed) throw Invalid("write-incomplete", "The file write's complete message said false; nothing was written.");
                        return ReadOnlyMemory<byte>.Empty;
                    default:
                        throw Invalid("write-order", "A file write has its header first, then data, then complete.");
                }
            });
        }

        var counted = new CountingStream(content);
        await files.WriteAsync(header.Path, counted, ct).ConfigureAwait(false);
        if (header.Source.Length > 0) await handles.CloseAsync(header.Source).ConfigureAwait(false);
        return new FilesWriteReply { Size = counted.Count };
    }).ConfigureAwait(false);

    public override Task<FilesMoveReply> FilesMove(FilesMoveRequest request, ServerCallContext context) => Guard(context, async () =>
    {
        var files = Hosted(Started(context)).Connection<IFilesConnection>(request.Handle, FilesApi.Id);
        var method = request.Method switch
        {
            FileMoveMethodMessage.RenameOnly => FileMoveMethod.RenameOnly,
            FileMoveMethodMessage.CopyThenDelete => FileMoveMethod.CopyThenDelete,
            _ => FileMoveMethod.RenameOrCopy,
        };
        var moved = await files.MoveAsync(request.From, request.To, new FileMoveOptions { Method = method, LogCopy = request.LogCopy }, context.CancellationToken).ConfigureAwait(false);
        return new FilesMoveReply { Copied = moved == FileMoved.Copied };
    });

    public override Task<FilesDeleteReply> FilesDelete(FilesPathRequest request, ServerCallContext context) => Guard(context, async () =>
    {
        var files = Hosted(Started(context)).Connection<IFilesConnection>(request.Handle, FilesApi.Id);
        await files.DeleteAsync(request.Path, context.CancellationToken).ConfigureAwait(false);
        return new FilesDeleteReply();
    });

    // ---- databases

    private static DatabaseCommand Command(DatabaseCommandMessage message) => new(
        message.Text,
        message.Parameters.ToDictionary(p => p.Key, p => HostedWire.FromValue(p.Value), StringComparer.Ordinal),
        message.TimeoutMs > 0 ? TimeSpan.FromMilliseconds(message.TimeoutMs) : null);

    public override Task<DataHandleReply> DatabaseQuery(DatabaseCommandMessage request, ServerCallContext context) => Guard(context, async () =>
    {
        var handles = Hosted(Started(context));
        var database = handles.Connection<IDatabaseConnection>(request.Handle, DatabaseApi.Id);
        var result = await database.QueryAsync(Command(request), request.BatchRows > 0 ? request.BatchRows : 8192, context.CancellationToken).ConfigureAwait(false);
        string handle;
        try { handle = handles.Add(new HostedRows(request.Handle, result)); }
        catch
        {
            await result.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        return new DataHandleReply { Handle = handle, Size = -1, ArrowSchema = HostedWire.SchemaBytes(result.Schema) };
    });

    public override Task<DatabaseExecuteReply> DatabaseExecute(DatabaseCommandMessage request, ServerCallContext context) => Guard(context, async () =>
    {
        var database = Hosted(Started(context)).Connection<IDatabaseConnection>(request.Handle, DatabaseApi.Id);
        return new DatabaseExecuteReply { Rows = await database.ExecuteAsync(Command(request), context.CancellationToken).ConfigureAwait(false) };
    });

    public override async Task<DatabaseWriteReply> DatabaseWrite(IAsyncStreamReader<DatabaseWriteRequest> requestStream, ServerCallContext context) => await Guard(context, async () =>
    {
        var session = Started(context);
        var handles = Hosted(session);
        var ct = context.CancellationToken;
        if (!await requestStream.MoveNext(ct).ConfigureAwait(false) || requestStream.Current.PartCase != DatabaseWriteRequest.PartOneofCase.Header)
            throw Invalid("write-header", "A database write starts with its header (the connection and the table).");
        var header = requestStream.Current.Header;
        var database = handles.Connection<IDatabaseConnection>(header.Handle, DatabaseApi.Id);
        if (header.Table.Length == 0) throw Invalid("write-table", "A database write names its table.");
        var completed = false;
        await using var bytes = new ChunkReadStream(async token =>
        {
            if (!await requestStream.MoveNext(token).ConfigureAwait(false))
            {
                if (!completed) throw Invalid("write-incomplete", "The database write ended without its complete message.");
                return null;
            }

            var part = requestStream.Current;
            if (completed) throw Invalid("write-after-complete", "The database write sent more after its complete message.");
            switch (part.PartCase)
            {
                case DatabaseWriteRequest.PartOneofCase.Data:
                    if (part.Data.Length > RunnerProtocolNames.MaxChunkBytes)
                        throw Invalid("chunk-too-large", $"A chunk of {part.Data.Length} bytes is over the limit of {RunnerProtocolNames.MaxChunkBytes} (1 MiB).");
                    session.NoteChunk(upload: true, part.Data.Length);
                    return part.Data.Memory;
                case DatabaseWriteRequest.PartOneofCase.Complete:
                    completed = part.Complete;
                    if (!completed) throw Invalid("write-incomplete", "The database write's complete message said false.");
                    return ReadOnlyMemory<byte>.Empty;
                default:
                    throw Invalid("write-order", "A database write has its header first, then data, then complete.");
            }
        });
        var rows = await database.WriteAsync(new DatabaseTable(header.Schema.Length == 0 ? null : header.Schema, header.Table), HostedWire.ReadBatchesAsync(bytes, ct), ct).ConfigureAwait(false);
        // the Arrow stream's end marker can come before the complete message: read on to it, so a write the task did not finish is refused
        while (!completed && await bytes.ReadAsync(new byte[1], ct).ConfigureAwait(false) > 0) { }
        if (!completed) throw Invalid("write-incomplete", "The database write ended without its complete message.");
        return new DatabaseWriteReply { Rows = rows };
    }).ConfigureAwait(false);

    public override async Task DatabaseCatalog(DatabaseCatalogQuery request, IServerStreamWriter<DatabaseCatalogItem> responseStream, ServerCallContext context)
    {
        await Guard(context, async () =>
        {
            var database = Hosted(Started(context)).Connection<IDatabaseConnection>(request.Handle, DatabaseApi.Id);
            var filter = new DatabaseCatalogRequest(request.HasSchema ? request.Schema : null, request.HasTable ? request.Table : null);
            await foreach (var entry in database.ReadCatalogAsync(filter, context.CancellationToken).ConfigureAwait(false))
            {
                var item = new DatabaseCatalogItem { Name = entry.Name, IsView = entry.Kind == DatabaseObjectKind.View, ArrowSchema = HostedWire.SchemaBytes(entry.Columns) };
                if (entry.Catalog is not null) item.Catalog = entry.Catalog;
                if (entry.Schema is not null) item.Schema = entry.Schema;
                item.PrimaryKey.AddRange(entry.PrimaryKey);
                await responseStream.WriteAsync(item).ConfigureAwait(false);
            }

            return Empty.Instance;
        }).ConfigureAwait(false);
    }

    // ---- HTTP

    public override Task<HttpSendReply> HttpSend(HttpSendRequest request, ServerCallContext context) => Guard(context, async () =>
    {
        var http = Hosted(Started(context)).Connection<IHttpConnection>(request.Handle, HttpApi.Id);
        var call = new HttpApiRequest(request.Method, request.Path)
        {
            Query = [.. request.Query.Select(q => new KeyValuePair<string, string?>(q.Name, q.HasValue ? q.Value : null))],
            Headers = request.Headers.ToDictionary(h => h.Key, h => h.Value, StringComparer.OrdinalIgnoreCase),
            Body = request.HasBody ? request.Body.ToByteArray() : null,
            ContentType = request.HasContentType ? request.ContentType : null,
            IdempotencyKey = request.HasIdempotencyKey ? request.IdempotencyKey : null,
        };
        var response = await http.SendAsync(call, context.CancellationToken).ConfigureAwait(false);
        var reply = new HttpSendReply { Status = response.Status, Body = ByteString.CopyFrom(response.Body) };
        foreach (var (name, values) in response.Headers)
        {
            var list = new HttpHeaderValues();
            list.Values.AddRange(values);
            reply.Headers[name] = list;
        }

        return reply;
    });

    public override Task<HttpPageReply> HttpPage(HttpPageRequest request, ServerCallContext context) => Guard(context, async () =>
    {
        var http = Hosted(Started(context)).Connection<IHttpConnection>(request.Handle, HttpApi.Id);
        if (request.Paging is null) throw Invalid("paging", "A page request says how the API pages.");
        var query = request.Query.Select(q => new KeyValuePair<string, string?>(q.Name, q.HasValue ? q.Value : null)).ToList();
        // one page per call: the task asks for the next with the resume of this one, so a task that stops early has sent no more requests
        await using var pages = http.PagesAsync(request.Path, RemoteHttpConnection.FromMessage(request.Paging), query, request.HasResume ? request.Resume : null, context.CancellationToken).GetAsyncEnumerator(context.CancellationToken);
        if (!await pages.MoveNextAsync().ConfigureAwait(false)) return new HttpPageReply { HasPage = false };
        var page = pages.Current;
        var reply = new HttpPageReply { HasPage = true };
        reply.ItemsJson.AddRange(page.Items.Select(i => JsonSerializer.Serialize(i)));
        if (page.Resume is not null) reply.Resume = page.Resume;
        return reply;
    });

    /// <summary>Counts the bytes read through it, for the size a write reports.</summary>
    private sealed class CountingStream(Stream inner) : Stream
    {
        public long Count { get; private set; }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => Count;
            set => throw new NotSupportedException();
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var n = await inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            Count += n;
            return n;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override int Read(byte[] buffer, int offset, int count)
        {
            var n = inner.Read(buffer, offset, count);
            Count += n;
            return n;
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
