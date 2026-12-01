using DbDataKit.Connections.Api;
using DbDataKit.Connections.Api.Database;

namespace DbDataKit.Runner.Protocol.Server;

/// <summary>A data handle of a run: a file's content, or a query's result, and the connection handle it came from.</summary>
internal abstract record HostedData(string Owner) : IAsyncDisposable
{
    public abstract ValueTask DisposeAsync();
}

internal sealed record HostedFile(string Owner, Stream Content, long Size) : HostedData(Owner)
{
    public override ValueTask DisposeAsync() => Content.DisposeAsync();
}

internal sealed record HostedRows(string Owner, IDatabaseResult Result) : HostedData(Owner)
{
    public override ValueTask DisposeAsync() => Result.DisposeAsync();
}

/// <summary>
/// The handles one run holds: the connections the connector runtime opened for its slots, and the files and query results it opened on them. A handle is a name that means something in this run only; a call that names one this run
/// was not given, or one of another kind, is refused. Each run may hold at most the runtime's limits open at once. Closing a connection closes the data handles it gave, and the run's end closes everything.
/// </summary>
internal sealed class HostedHandles(Guid runId, IConnectorRuntime runtime)
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, HostedConnection> _connections = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HostedData> _data = new(StringComparer.Ordinal);
    private long _next;
    private bool _closed;

    public IConnectorRuntime Runtime { get; } = runtime;

    public Guid RunId { get; } = runId;

    private static ConnectionApiException Refused(string code, string message) => new(new ConnectionApiFailure(ConnectionApiFailureKind.Permission, code), message);

    public string Add(HostedConnection connection)
    {
        lock (_gate)
        {
            if (_closed) throw Refused("run-ended", "The run has ended: it opens no more connections.");
            if (_connections.Count >= Runtime.Limits.Connections)
                throw Refused("handle-limit", $"The run holds {_connections.Count} connections open, the most a run may hold at once; close one before opening another.");
            var handle = "c" + ++_next;
            _connections[handle] = connection;
            return handle;
        }
    }

    public string Add(HostedData data)
    {
        lock (_gate)
        {
            if (_closed) throw Refused("run-ended", "The run has ended: it opens nothing more.");
            if (_data.Count >= Runtime.Limits.Data)
                throw Refused("handle-limit", $"The run holds {_data.Count} files and results open, the most a run may hold at once; read or close one before opening another.");
            var handle = "d" + ++_next;
            _data[handle] = data;
            return handle;
        }
    }

    /// <summary>The connection a handle names, as the connection API the call is for.</summary>
    public T Connection<T>(string handle, ConnectionApiId api) where T : class
    {
        lock (_gate)
        {
            if (!_connections.TryGetValue(handle ?? "", out var connection))
                throw Refused("unknown-handle", $"'{handle}' is not a connection this run opened, or it was closed.");
            return connection.Connection as T ?? throw Refused("wrong-api", $"The connection '{handle}' was opened as {connection.Api}, not as {api}.");
        }
    }

    public T Data<T>(string handle) where T : HostedData
    {
        lock (_gate)
        {
            if (!_data.TryGetValue(handle ?? "", out var data)) throw Refused("unknown-handle", $"'{handle}' is not a file or a result this run opened, or it was closed.");
            return data as T ?? throw Refused("wrong-handle", $"'{handle}' is not a {(typeof(T) == typeof(HostedFile) ? "file" : "query result")}.");
        }
    }

    /// <summary>Closes the handle a task names: a data handle, or a connection with the data handles it gave. A handle that is not open is ignored, so a second close changes nothing.</summary>
    public async Task CloseAsync(string handle)
    {
        var closing = new List<(string, IAsyncDisposable)>();
        lock (_gate)
        {
            if (_data.Remove(handle, out var data)) closing.Add((handle, data));
            else if (_connections.Remove(handle, out var connection))
            {
                foreach (var (key, owned) in _data.Where(d => d.Value.Owner == handle).ToList())
                {
                    _data.Remove(key);
                    closing.Add((key, owned));
                }

                closing.Add((handle, connection.Connection));
            }
        }

        await DisposeAsync(closing).ConfigureAwait(false);
    }

    /// <summary>Closes every handle of the run, data handles first. Called once when the run ends.</summary>
    public async Task CloseAllAsync()
    {
        List<(string, IAsyncDisposable)> closing;
        lock (_gate)
        {
            _closed = true;
            closing = [.. _data.Select(d => (d.Key, (IAsyncDisposable)d.Value)), .. _connections.Select(c => (c.Key, c.Value.Connection))];
            _data.Clear();
            _connections.Clear();
        }

        await DisposeAsync(closing).ConfigureAwait(false);
    }

    private async Task DisposeAsync(List<(string Handle, IAsyncDisposable Item)> closing)
    {
        foreach (var (handle, item) in closing)
        {
            try { await item.DisposeAsync().ConfigureAwait(false); }
            catch (Exception e)
            {
                // one handle that does not close cleanly does not keep the others open
                Runtime.CloseFailed(RunId, handle, e);
            }
        }
    }
}
