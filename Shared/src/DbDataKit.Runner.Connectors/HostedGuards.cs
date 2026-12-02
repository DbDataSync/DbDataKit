using System.Runtime.CompilerServices;
using Apache.Arrow;
using DbDataKit.Connections.Api;
using DbDataKit.Connections.Api.Database;
using DbDataKit.Connections.Api.Files;
using DbDataKit.Connections.Api.Http;
using DbDataKit.Dialect;

namespace DbDataKit.Runner.Connectors;

/// <summary>The refusals the connector runtime makes itself, each a <see cref="ConnectionApiFailureKind.Permission"/> failure with a code and a sentence that names the binding, never a value.</summary>
internal static class Refusals
{
    public static ConnectionApiException ReadOnly(HostedBinding binding, string what) => binding.ReadOnly
        ? new(new ConnectionApiFailure(ConnectionApiFailureKind.Permission, "binding-read-only"),
            $"The slot '{binding.Slot}' is bound to the connection '{binding.Connection}' for reading only, so {what} is refused before it reaches the system.")
        : new(new ConnectionApiFailure(ConnectionApiFailureKind.Permission, "dry-run"),
            $"The run is a dry run, so {what} on the slot '{binding.Slot}' is refused before it reaches the system.");
}

/// <summary>
/// A files connection of a slot as the task reaches it: on a read-only binding a write, a move and a delete are refused, and every call is traced and audited. A file opened for reading is counted as it is read, and its bytes
/// are recorded when it is closed.
/// </summary>
internal sealed class HostedFilesConnection(IFilesConnection inner, HostedCalls calls) : IFilesConnection
{
    private HostedBinding Binding => calls.Binding;

    public Task<IReadOnlyList<FileItem>> ListAsync(string folder = "/", bool includeTemporary = false, CancellationToken cancellationToken = default) =>
        calls.Run("files.list", folder, () => inner.ListAsync(folder, includeTemporary, cancellationToken), items => new CallMeasure(Rows: items.Count));

    public Task<Stream> OpenReadAsync(string path, CancellationToken cancellationToken = default) =>
        calls.Run("files.open", path, async () => (Stream)new CountedRead(await inner.OpenReadAsync(path, cancellationToken).ConfigureAwait(false), calls, path));

    public Task WriteAsync(string path, Stream content, CancellationToken cancellationToken = default)
    {
        var counted = new CountedRead(content, null, path);
        return calls.Run("files.write", path, async () =>
        {
            if (Binding.WritesRefused) throw Refusals.ReadOnly(Binding, $"writing '{path}'");
            await inner.WriteAsync(path, counted, cancellationToken).ConfigureAwait(false);
            return counted.Bytes;
        }, bytes => new CallMeasure(Bytes: bytes));
    }

    public Task<FileMoved> MoveAsync(string from, string to, FileMoveOptions? options = null, CancellationToken cancellationToken = default) =>
        calls.Run("files.move", $"{from} -> {to}", () =>
        {
            if (Binding.WritesRefused) throw Refusals.ReadOnly(Binding, $"moving '{from}'");
            return inner.MoveAsync(from, to, options, cancellationToken);
        });

    public Task DeleteAsync(string path, CancellationToken cancellationToken = default) =>
        calls.Run("files.delete", path, () =>
        {
            if (Binding.WritesRefused) throw Refusals.ReadOnly(Binding, $"deleting '{path}'");
            return inner.DeleteAsync(path, cancellationToken);
        });

    public ValueTask DisposeAsync() => inner.DisposeAsync();

    /// <summary>A stream read through, counting its bytes; with <c>calls</c>, the read is recorded when the stream is closed.</summary>
    internal sealed class CountedRead(Stream inner, HostedCalls? calls, string path) : Stream
    {
        private readonly long _opened = TimeProvider.System.GetTimestamp();
        private bool _recorded;

        public long Bytes { get; private set; }

        public override bool CanRead => true;
        public override bool CanSeek => inner.CanSeek;
        public override bool CanWrite => false;
        public override long Length => inner.Length;

        public override long Position
        {
            get => inner.Position;
            set => throw new NotSupportedException();
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var n = await inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            Bytes += n;
            return n;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override int Read(byte[] buffer, int offset, int count)
        {
            var n = inner.Read(buffer, offset, count);
            Bytes += n;
            return n;
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        private void RecordRead()
        {
            if (_recorded || calls is null) return;
            _recorded = true;
            calls.Record("files.read", path, HostedCallOutcome.Succeeded, null, new CallMeasure(Bytes: Bytes), TimeProvider.System.GetElapsedTime(_opened), null);
        }

        public override async ValueTask DisposeAsync()
        {
            RecordRead();
            await inner.DisposeAsync().ConfigureAwait(false);
            await base.DisposeAsync().ConfigureAwait(false);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                RecordRead();
                inner.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}

/// <summary>
/// A database connection of a slot as the task reaches it. On a read-only binding a query must be one <c>SELECT</c> (or <c>WITH ... SELECT</c>) with no word that writes, checked by statement kind before the statement reaches the
/// server (<see cref="ReadOnlyPolicy"/>, with the parser the runtime was given as a second opinion), and a statement or a write is refused. The connection's own read-only recipe and the write gate stay behind it. Every call is
/// traced and audited; a statement's text is never recorded.
/// </summary>
internal sealed class HostedDatabaseConnection(IDatabaseConnection inner, HostedCalls calls, ISqlDialect dialect, ISqlParser? parser) : IDatabaseConnection
{
    private HostedBinding Binding => calls.Binding;

    public string Engine => inner.Engine;

    public Task<IDatabaseResult> QueryAsync(DatabaseCommand command, int batchRows = 8192, CancellationToken cancellationToken = default) =>
        calls.Run("database.query", null, async () =>
        {
            ArgumentNullException.ThrowIfNull(command);
            if (Binding.WritesRefused)
            {
                var decision = ReadOnlyPolicy.Check(command.Text, dialect, parser);
                if (!decision.Allowed) throw Refusals.ReadOnly(Binding, $"a statement that is not a single SELECT ({decision.Reason})");
            }

            return (IDatabaseResult)new CountedResult(await inner.QueryAsync(command, batchRows, cancellationToken).ConfigureAwait(false), calls);
        });

    public Task<long> ExecuteAsync(DatabaseCommand command, CancellationToken cancellationToken = default) =>
        calls.Run("database.execute", null, () =>
        {
            if (Binding.WritesRefused) throw Refusals.ReadOnly(Binding, "a statement that changes the database");
            return inner.ExecuteAsync(command, cancellationToken);
        }, rows => new CallMeasure(Rows: rows));

    public Task<long> WriteAsync(DatabaseTable table, IAsyncEnumerable<RecordBatch> batches, CancellationToken cancellationToken = default) =>
        calls.Run("database.write", table?.ToString(), () =>
        {
            if (Binding.WritesRefused) throw Refusals.ReadOnly(Binding, $"writing to {table}");
            return inner.WriteAsync(table!, batches, cancellationToken);
        }, rows => new CallMeasure(Rows: rows));

    public async IAsyncEnumerable<DatabaseCatalogEntry> ReadCatalogAsync(DatabaseCatalogRequest? request = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var entries = await calls.Run("database.catalog", request is null ? null : $"{request.Schema}.{request.Table}", async () =>
        {
            var list = new List<DatabaseCatalogEntry>();
            await foreach (var entry in inner.ReadCatalogAsync(request, cancellationToken).ConfigureAwait(false)) list.Add(entry);
            return list;
        }, list => new CallMeasure(Rows: list.Count)).ConfigureAwait(false);
        foreach (var entry in entries) yield return entry;
    }

    public ValueTask DisposeAsync() => inner.DisposeAsync();

    /// <summary>A result whose rows are counted as they are read, and recorded when it is closed.</summary>
    private sealed class CountedResult(IDatabaseResult inner, HostedCalls calls) : IDatabaseResult
    {
        private readonly long _opened = TimeProvider.System.GetTimestamp();
        private long _rows;
        private bool _recorded;

        public Schema Schema => inner.Schema;

        public async IAsyncEnumerable<RecordBatch> ReadBatchesAsync([EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await foreach (var batch in inner.ReadBatchesAsync(cancellationToken).ConfigureAwait(false))
            {
                _rows += batch.Length;
                yield return batch;
            }
        }

        public async ValueTask DisposeAsync()
        {
            if (!_recorded)
            {
                _recorded = true;
                calls.Record("database.read", null, HostedCallOutcome.Succeeded, null, new CallMeasure(Rows: _rows), TimeProvider.System.GetElapsedTime(_opened), null);
            }

            await inner.DisposeAsync().ConfigureAwait(false);
        }
    }
}

/// <summary>
/// An HTTP connection of a slot as the task reaches it: on a read-only binding only <c>GET</c>, <c>HEAD</c> and <c>OPTIONS</c> are sent, and every request is traced and audited with its method, its path without the query, its
/// status and its size. The connector refuses a full address or a path that leaves the connection's address, and the outbound gate refuses every connection to a host that is not on the list, redirects and paging links included.
/// </summary>
internal sealed class HostedHttpConnection(IHttpConnection inner, HostedCalls calls) : IHttpConnection
{
    private HostedBinding Binding => calls.Binding;

    private static string Target(string method, string path) => $"{method} {path.Split('?', '#')[0]}";

    public Task<HttpApiResponse> SendAsync(HttpApiRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return calls.Run("http.send", Target(request.Method, request.Path), () =>
        {
            if (Binding.WritesRefused && request.Method.ToUpperInvariant() is not ("GET" or "HEAD" or "OPTIONS"))
                throw Refusals.ReadOnly(Binding, $"a {request.Method} request");
            return inner.SendAsync(request, cancellationToken);
        }, response => new CallMeasure(Bytes: response.Body.Length, Status: response.Status));
    }

    public async IAsyncEnumerable<HttpApiPage> PagesAsync(string path, HttpPaging paging, IReadOnlyList<KeyValuePair<string, string?>>? query = null, string? resumeFrom = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var pages = inner.PagesAsync(path, paging, query, resumeFrom, cancellationToken).GetAsyncEnumerator(cancellationToken);
        await using (pages.ConfigureAwait(false))
        {
            while (true)
            {
                var page = await calls.Run("http.page", Target("GET", path), async () => await pages.MoveNextAsync().ConfigureAwait(false) ? pages.Current : null,
                    p => new CallMeasure(Rows: p?.Items.Count, Status: p is null ? null : 200)).ConfigureAwait(false);
                if (page is null) yield break;
                yield return page;
            }
        }
    }

    public ValueTask DisposeAsync() => inner.DisposeAsync();
}
