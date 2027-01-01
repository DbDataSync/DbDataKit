using System.Data.Common;
using System.Diagnostics;
using DbDataKit.Sync.Core.Config;
using DbDataKit.Sync.Core.Sql;
using DbDataKit.Sync.Drivers.Abstractions;
using DbDataKit.Sync.Drivers.Generic;
using DuckDB.NET.Data;
using EngineNames = DbDataKit.Dialect.EngineNames;

namespace DbDataKit.Sync.Drivers.DuckDb;

/// <summary>
/// DuckDB, embedded, as a source and as a target.
/// <para>
/// As a source, a query: the interesting reads of an embedded analytical database are Parquet, CSV, an S3 glob or an attached remote
/// database, all reachable from inside a query. As a target, a DuckDB file takes a replication's rows the way the other engines do: the generic
/// staging table (<see cref="DuckDbStagingProvider"/>) and the <c>ChangeApply</c> and <c>DeleteInsert</c> writers. A replication that runs on
/// sample data in the Workspace writes into a DuckDB file this way.
/// </para>
/// </summary>
public sealed class DuckDbDriver : IDriver, IConnectionTester, IDialectProvider
{
    public string DriverType => DriverIds.DuckDb;

    public SqlDialect Dialect => DuckDbDialect.Instance;

    /// <summary>Null, not a number DuckDB would ignore: it is embedded and listens on nothing.</summary>
    public int? DefaultPort => null;

    /// <summary>The <c>KnownLibraries</c> id this driver's own <c>DuckDBConnection</c>
    /// usage depends on.</summary>
    public string? RequiredLibraryId => EngineNames.DuckDb;

    /// <summary>
    /// The generic reload reader, not a DuckDB-specific one — <c>DuckDbQueryReader</c> is
    /// retired along with every other driver's own hand-rolled query-source reader now that a
    /// query-shaped source is a property of <c>SourceTableSpec</c> rather than a
    /// reader Kind of its own. DuckDB lists no tables to browse (see <see cref="ListTablesAsync"/>
    /// below), so every one of its mappings is query-shaped in practice — but the reader itself needs
    /// no special-casing for that, the same way no other driver's does.
    /// </summary>
    public IReadOnlyList<IChangeReader> Readers { get; } =
        [new BatchReloadReader(DuckDbDialect.Instance, DuckDbValueBinding.Instance)];

    public IReadOnlyList<IStagingProvider> StagingProviders { get; } = [new DuckDbStagingProvider()];

    public IReadOnlyList<IChangeWriter> Writers { get; } =
    [
        new ChangeApplyWriter(DuckDbDialect.Instance, DuckDbCatalog.Instance, DuckDbValueBinding.Instance),
        new DeleteInsertWriter(DuckDbDialect.Instance, DuckDbCatalog.Instance, DuckDbValueBinding.Instance),
    ];

    /// <summary>
    /// The default when a connection names no address. DuckDB's own spelling for "a fresh database
    /// that exists only for this connection" — the useful default for a query-first source, because
    /// the data such a query reads comes from the scanners in the query itself, not from anything
    /// stored here.
    /// </summary>
    public const string InMemory = "Data Source=:memory:";

    /// <summary>
    /// **No credential is ever applied**, whatever the connection says. DuckDB has no users and no
    /// authentication — it is a library reading a file this process can already open — so the
    /// credential a connection may carry for SqlAuth is silently irrelevant rather than quietly
    /// spliced in somewhere it would not be honoured.
    /// </summary>
    /// <summary>
    /// The connection the shared generic provider makes over DuckDB.NET's factory, from <see cref="BuildConnectionString"/> as the connection's whole string: a DuckDB file has no host, login or TLS,
    /// and its settings (<c>access_mode</c>, <c>threads</c>) are keys of that string. The factory is reached through the compile-only reference, so the library loads from where
    /// <c>DbDataKit.Sync.Libraries.DuckDbEngine</c> installed it.
    /// </summary>
    public DbConnection CreateConnection(ConnectionConfig connection, string? credential) =>
        Provider.Create(new DbDataKit.Connections.ConnectionContext
        {
            Definition = new DbDataKit.Connections.ConnectionDefinition { Name = connection.Name, Engine = EngineNames.DuckDb, ConnectionString = BuildConnectionString(connection) },
        }).WithCommandTimeout(connection);

    private static readonly DbDataKit.Connections.GenericAdoProvider Provider = new(
        DbDataKit.Dialect.EngineId.DuckDb, DuckDBClientFactory.Instance,
        new DbDataKit.Connections.GenericAdoComposer(DbDataKit.Dialect.EngineId.DuckDb, new DbDataKit.Connections.GenericComposerOptions { Keys = new DbDataKit.Connections.GenericKeys { ConnectTimeout = null } }));

    /// <summary>
    /// <c>DuckDBConnection</c> takes ADO.NET connection-string syntax and rejects a bare path — plain
    /// <c>:memory:</c> throws "Format of the initialization string does not conform to specification".
    /// But a bare path is exactly what an operator types, because it is what every DuckDB CLI example
    /// and every other client library takes, so a value with no <c>=</c> in it is read as the data
    /// source it plainly is rather than bounced back as a syntax error about a syntax nobody mentioned.
    /// </summary>
    public static string BuildConnectionString(ConnectionConfig connection)
    {
        var address = connection.ConnectionString?.Trim();
        var normalized = string.IsNullOrEmpty(address)
            ? InMemory
            : address.Contains('=') ? address : $"Data Source={address}";

        // Properties, the free-form bag every connection has, are appended here the way each
        // other driver appends its own: DuckDB settings like `access_mode=READ_ONLY` and
        // `threads` are connection-string keys.
        var builder = new DuckDBConnectionStringBuilder { ConnectionString = normalized };
        foreach (var (key, value) in connection.Properties)
            builder[key] = value;

        return builder.ConnectionString;
    }

    // ---- Introspection ----
    //
    // No databases or tables are listed. A DuckDB source is a *query*, and the tables of the database that query runs in are almost never what
    // it reads: the rows come from read_parquet, read_csv, an httpfs glob or an attached remote database, none of which are catalog entries to
    // browse. The mapping editor replaces the pickers with the query editor for this reader (MappingSide.tsx).
    //
    // A table's columns are answered, because a DuckDB file can be a target: the staging table and the writers take the target's columns from
    // the mapping's cache, which is filled from this answer. A table that is not in the file has no columns, the same answer as before it existed.

    public Task<IReadOnlyList<string>> ListDatabasesAsync(
        DbConnection connection, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<string>>([]);

    public Task<IReadOnlyList<TableMetadata>> ListTablesAsync(
        DbConnection connection, string database, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<TableMetadata>>([]);

    public async Task<IReadOnlyList<ColumnMetadata>> ListColumnsAsync(
        DbConnection connection, string database, string schema, string table, CancellationToken cancellationToken)
    {
        try
        {
            return await DuckDbCatalog.Instance.GetColumnsAsync(connection, schema, table, cancellationToken);
        }
        catch (InvalidOperationException)
        {
            // recovery: the table is not in the file (SharedCatalog.ColumnsAsync), so it has no columns to list
            return [];
        }
    }

    /// <summary>
    /// Round-trips <c>version()</c>. Worth having even for an embedded engine, where "can I reach it"
    /// is really "can this process open that file" — which is the failure an operator actually hits: a
    /// path that does not exist, a directory it cannot write a WAL into, or a database another process
    /// holds open.
    /// </summary>
    public async Task<ConnectionTestResult> TestAsync(DbConnection connection, CancellationToken cancellationToken)
    {
        var started = Stopwatch.GetTimestamp();
        try
        {
            using var cmd = connection.CreateTimedCommand();
            cmd.CommandText = "SELECT version();";
            var version = await cmd.ExecuteScalarAsync(cancellationToken) as string;

            return new ConnectionTestResult(true, Stopwatch.GetElapsedTime(started), $"DuckDB {version}", null);
        }
        catch (DbException ex)
        {
            return new ConnectionTestResult(false, Stopwatch.GetElapsedTime(started), null, DriverFailures.Describe(ex, DriverIds.DuckDb));
        }
    }

    public string? DefaultTestQuery => "SELECT version();";
}
