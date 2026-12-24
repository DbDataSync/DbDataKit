using DbDataKit.Runner;
using DbDataKit.Connections;
using DbDataKit.Connections.Api;
using DbDataKit.Connections.Api.Database;
using DbDataKit.Connections.Api.Files;
using DbDataKit.Connections.Api.Http;
using DbDataKit.Connections.Files;
using DbDataKit.Connectors;
using DbDataKit.Dialect;
using DbDataKit.Jobs;
using DbDataKit.Jobs.Http;
using DbDataKit.Jobs.Testing;

namespace DbDataKit.Connectors.Hosted;

/// <summary>
/// The test connector runtime: the connections a job's test binds its slots to, each a connection fake behind the same connectors and the same checks the Runner's connector runtime uses. A slot typed
/// <see cref="IFilesConnection"/>, <see cref="IDatabaseConnection"/> or <see cref="IHttpConnection"/> opens as it does on a Runner, so the job's code is the same; only what answers differs: a folder or a
/// <see cref="FakeFileShare"/> for files, a DuckDB database the test fills for a database, recorded responses (<see cref="RecordedHttp"/>) for HTTP. Every call is recorded in <see cref="Calls"/>, as the Runner's audit records it,
/// so a test can check which files the job wrote or which requests it sent. Nothing here reaches the network or holds a secret.
/// <code>
/// await using var connections = new TestConnections()
///     .Files("share", share)                                     // a FakeFileShare the test filled
///     .Database("warehouse")                                     // a DuckDB database in a folder of its own
///     .Http("api", HttpRecording.Load(Path.Combine(Project, "tests", "recordings", "api.json")));
/// await connections.ExecuteAsync("warehouse", "create table staging (id integer, name varchar)");
/// var sim = new RunSimulator&lt;Pull&gt;(input: new PullInput(), slots: connections.Opener);
/// await sim.RunAsync();
/// True(connections.Calls.Any(c =&gt; c.Operation == "database.write"));
/// </code>
/// Design: docs/integrations.md#testing-with-connection-fakes
/// </summary>
public sealed class TestConnections : IAsyncDisposable
{
    /// <param name="TestOpen">How the test itself opens the fake to fill or read it; null: as the job does. A read-only database is opened writable for the test, and the guard keeps the job's writes out.</param>
    private sealed record Fake(ConnectionApiId Api, string Engine, bool ReadOnly, Func<CancellationToken, Task<IAsyncDisposable>> Open, Func<IAsyncDisposable, HostedCalls, IAsyncDisposable> Guard,
        Func<CancellationToken, Task<IAsyncDisposable>>? TestOpen = null);

    private sealed class Recorder : IHostedCallAudit
    {
        public readonly List<HostedCall> Calls = [];

        public void Record(HostedCall call)
        {
            lock (Calls) Calls.Add(call);
        }
    }

    private readonly Dictionary<string, Fake> _slots = new(StringComparer.Ordinal);
    private readonly Recorder _recorder = new();
    private readonly List<IAsyncDisposable> _opened = [];
    private readonly List<string> _folders = [];
    private readonly TaskRef _task;
    private readonly Guid _runId = Guid.NewGuid();

    /// <summary>A runtime for the test of one task; <paramref name="task"/> only names the calls (<see cref="HostedCall.Binding"/>).</summary>
    public TestConnections(string task = "test") => _task = new TaskRef("test", "test", task);

    /// <summary>Every call the job made on a slot, in order: the operation, what it named, how it ended, the bytes and rows it moved. Never a value.</summary>
    public IReadOnlyList<HostedCall> Calls
    {
        get { lock (_recorder.Calls) return [.. _recorder.Calls]; }
    }

    /// <summary>The calls on one slot.</summary>
    public IReadOnlyList<HostedCall> CallsOf(string slot) => [.. Calls.Where(c => c.Binding.Slot == slot)];

    /// <summary>What a job's slots are opened with: pass it to the simulator (<c>new RunSimulator&lt;TJob&gt;(slots: connections.Opener)</c>).</summary>
    public SlotOpener Opener => OpenAsync;

    /// <summary>Binds <paramref name="slot"/> to a folder of files: the folder is the root the job sees.</summary>
    public TestConnections Files(string slot, string folder, bool readOnly = false)
    {
        var root = Path.GetFullPath(folder);
        Directory.CreateDirectory(root);
        return Add(slot, new Fake(FilesApi.Id, "folder", readOnly,
            _ => Task.FromResult<IAsyncDisposable>(FileConnector.Over(new PathFileStore(root), slot)),
            (inner, calls) => new HostedFilesConnection((IFilesConnection)inner, calls)));
    }

    /// <summary>Binds <paramref name="slot"/> to a <see cref="FakeFileShare"/>: a file that arrives half written, a failure on demand and the share's own log work as in any test that uses it.</summary>
    public TestConnections Files(string slot, FakeFileShare share, bool readOnly = false)
    {
        ArgumentNullException.ThrowIfNull(share);
        return Add(slot, new Fake(FilesApi.Id, "fake", readOnly,
            _ => Task.FromResult<IAsyncDisposable>(new FakeShareConnection(share)),
            (inner, calls) => new HostedFilesConnection((IFilesConnection)inner, calls)));
    }

    /// <summary>
    /// Binds <paramref name="slot"/> to a DuckDB database: the file <paramref name="file"/>, or a new one in a folder of this runtime's (removed when it is disposed). The test fills it with
    /// <see cref="ExecuteAsync"/> or <see cref="DatabaseAsync"/>, and reads what the job wrote the same way.
    /// </summary>
    public TestConnections Database(string slot, string? file = null, bool readOnly = false)
    {
        if (file is null)
        {
            var folder = Directory.CreateTempSubdirectory("dbdatakit-test-db-").FullName;
            _folders.Add(folder);
            file = Path.Combine(folder, slot + ".duckdb");
        }

        var path = Path.GetFullPath(file);
        return Add(slot, new Fake(DatabaseApi.Id, EngineNames.DuckDb, readOnly,
            async ct => await DatabaseConnector.OpenAsync(DuckDb(slot, path, readOnly), cancellationToken: ct).ConfigureAwait(false),
            (inner, calls) => new HostedDatabaseConnection((IDatabaseConnection)inner, calls, DialectCatalog.Builtin.Get(EngineId.DuckDb), null),
            async ct => await DatabaseConnector.OpenAsync(DuckDb(slot, path, readOnly: false), cancellationToken: ct).ConfigureAwait(false)));
    }

    /// <summary>
    /// Binds <paramref name="slot"/> to recorded HTTP responses: each request the job sends is answered from <paramref name="recording"/>, and one it has no answer for fails the test. The job's relative paths go under
    /// <paramref name="baseAddress"/>, or else under the recording's <see cref="HttpRecording.Endpoint"/> (a recording a Runner made names its connection's address), or else under <c>https://api.test/</c>.
    /// </summary>
    public TestConnections Http(string slot, HttpRecording recording, string? baseAddress = null, OutsideHttpOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(recording);
        var address = baseAddress ?? recording.Endpoint ?? DefaultBaseAddress;
        return Http(slot, new RecordedHttp(recording), address.EndsWith('/') ? address : address + "/", options);
    }

    /// <summary>The address a slot bound to answers in memory sends relative paths under, when the test names none.</summary>
    public const string DefaultBaseAddress = "https://api.test/";

    /// <summary>Binds <paramref name="slot"/> to any handler that answers in memory (a <see cref="RecordedHttp"/>, or one the test writes): the job's requests go to it and never to the network.</summary>
    public TestConnections Http(string slot, HttpMessageHandler handler, string baseAddress = DefaultBaseAddress, OutsideHttpOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(handler);
        return Add(slot, new Fake(HttpApi.Id, "http", false,
            _ => Task.FromResult<IAsyncDisposable>(HttpConnector.Over(new OutsideHttp(new HttpClient(handler, disposeHandler: false) { BaseAddress = new Uri(baseAddress) }, options))),
            (inner, calls) => new HostedHttpConnection((IHttpConnection)inner, calls)));
    }

    /// <summary>The slot's database, opened by the test itself and not recorded: to fill it before the run and to read what the job wrote after it.</summary>
    public async Task<IDatabaseConnection> DatabaseAsync(string slot, CancellationToken ct = default)
    {
        var fake = Find(slot, DatabaseApi.Id);
        return (IDatabaseConnection)await (fake.TestOpen ?? fake.Open)(ct).ConfigureAwait(false);
    }

    /// <summary>Runs one statement on the slot's database, as the test (not recorded): a <c>create table</c> or an <c>insert</c> that fills it.</summary>
    public async Task ExecuteAsync(string slot, string sql, CancellationToken ct = default)
    {
        await using var db = await DatabaseAsync(slot, ct).ConfigureAwait(false);
        await db.ExecuteAsync(new DatabaseCommand(sql), ct).ConfigureAwait(false);
    }

    private TestConnections Add(string slot, Fake fake)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(slot);
        if (!_slots.TryAdd(slot, fake)) throw new ArgumentException($"The slot '{slot}' is bound already.", nameof(slot));
        return this;
    }

    private Fake Find(string slot, ConnectionApiId api)
    {
        if (!_slots.TryGetValue(slot, out var fake))
            throw new ConnectionApiException(new ConnectionApiFailure(ConnectionApiFailureKind.NotFound, "slot-unbound"),
                $"The test binds no connection to the slot '{slot}'; it binds {(_slots.Count == 0 ? "none" : string.Join(", ", _slots.Keys.Order(StringComparer.Ordinal)))}.");
        if (fake.Api != api)
            throw new ConnectionApiException(new ConnectionApiFailure(ConnectionApiFailureKind.Unsupported, "api-mismatch"),
                $"The test binds the slot '{slot}' to a {fake.Api} fake; the job asked for {api}.");
        return fake;
    }

    private async Task<object> OpenAsync(string slot, Type type, CancellationToken ct)
    {
        var api = type == typeof(IFilesConnection) ? FilesApi.Id : type == typeof(IDatabaseConnection) ? DatabaseApi.Id : type == typeof(IHttpConnection) ? HttpApi.Id
            : throw new ConnectionApiException(new ConnectionApiFailure(ConnectionApiFailureKind.Unsupported, "not-hosted"),
                $"The slot '{slot}' is typed {type.Name}; a test binds slots typed IFilesConnection, IDatabaseConnection or IHttpConnection.");
        var fake = Find(slot, api);
        var calls = new HostedCalls(new HostedBinding(_runId, _task, slot, slot, api, fake.Engine, fake.ReadOnly), _recorder, null, TimeProvider.System);
        var guarded = fake.Guard(await fake.Open(ct).ConfigureAwait(false), calls);
        calls.Record("open", null, HostedCallOutcome.Succeeded, null, default, TimeSpan.Zero, null);
        lock (_opened) _opened.Add(guarded);
        return guarded;
    }

    private static ConnectionContext DuckDb(string name, string file, bool readOnly) => new()
    {
        Definition = new ConnectionDefinition { Name = name, Engine = EngineNames.DuckDb, Access = readOnly ? AccessMode.Readonly : AccessMode.Readwrite, Address = new AddressSpec { Database = file } },
    };

    /// <summary>Closes every connection a job left open and removes the databases this runtime made.</summary>
    public async ValueTask DisposeAsync()
    {
        List<IAsyncDisposable> opened;
        lock (_opened)
        {
            opened = [.. _opened];
            _opened.Clear();
        }

        foreach (var connection in opened)
        {
            try { await connection.DisposeAsync().ConfigureAwait(false); }
            catch (ObjectDisposedException) { /* the job closed it already */ }
        }

        foreach (var folder in _folders)
        {
            try { Directory.Delete(folder, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* a database file still open on Windows: the temp folder's to clean */ }
        }
    }

    /// <summary>A <see cref="FakeFileShare"/> as a files connection: folders are implied, a listing is of the folder's own files.</summary>
    private sealed class FakeShareConnection(FakeFileShare share) : IFilesConnection
    {
        public async Task<IReadOnlyList<FileItem>> ListAsync(string folder = "/", bool includeTemporary = false, CancellationToken cancellationToken = default)
        {
            var files = await share.ListAsync(folder, recursive: false, cancellationToken).ConfigureAwait(false);
            return [.. files.Where(f => includeTemporary || f.Complete).Select(f => new FileItem(f.Path, f.Path[(f.Path.LastIndexOf('/') + 1)..], f.Size, f.Modified, false))];
        }

        public Task<Stream> OpenReadAsync(string path, CancellationToken cancellationToken = default) => share.OpenReadAsync(path, cancellationToken);

        public Task WriteAsync(string path, Stream content, CancellationToken cancellationToken = default) => share.WriteAsync(path, content, cancellationToken);

        public async Task<FileMoved> MoveAsync(string from, string to, FileMoveOptions? options = null, CancellationToken cancellationToken = default)
        {
            await share.MoveAsync(from, to, cancellationToken).ConfigureAwait(false);
            return FileMoved.Renamed;
        }

        public Task DeleteAsync(string path, CancellationToken cancellationToken = default) => share.DeleteAsync(path, cancellationToken);

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
