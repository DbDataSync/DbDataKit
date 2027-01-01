using System.Data.Common;
using System.Diagnostics;
using DbDataKit.Connections.Api;
using DbDataKit.Connections.Api.Database;
using DbDataKit.Sync.Core.Config;
using DbDataKit.Sync.Core.Sql;
using DbDataKit.Sync.Drivers.Abstractions;
using EngineNames = DbDataKit.Dialect.EngineNames;

namespace DbDataKit.Sync.Drivers.Generic;

/// <summary>
/// An ODBC data source read through the ODBC proxy, as a source (<see cref="DriverIds.Odbc"/>, a connection file's <c>engine: odbc</c>).
/// <para>
/// The proxy runs the Windows-only or 32-bit ODBC driver on Windows and holds the source's login; a Runner reads it for a task with its own suite certificate. So this driver opens
/// nothing itself: the connection is the one the Runner opened for the task (<see cref="ConnectionConfig.Hosted"/>), as the database connection API, and the readers see it through
/// <see cref="DatabaseApiDbConnection"/>. A connection with no such opener (a Workspace's own run, a command line) is refused, naming the connection.
/// </para>
/// <para>
/// Like the Flight SQL drivers it only reads, a whole table at a time (<see cref="BatchReloadReader"/>), in ANSI SQL; the catalog is the proxy's (<see cref="IDatabaseConnection.ReadCatalogAsync"/>).
/// </para>
/// Design: DbDataRunner/README.md#how-a-sync-sets-tasks-open-their-connections
/// </summary>
public sealed class OdbcProxyDriver : IDriver, IConnectionTester, IDialectProvider
{
    public OdbcProxyDriver()
    {
        Readers = [new BatchReloadReader(Dialect, new GenericValueBinder(Dialect, DatabaseApiProviderFactory.Instance))];
    }

    public string DriverType => DriverIds.Odbc;

    public string DisplayName => "ODBC data source (through the ODBC proxy)";

    public SqlDialect Dialect => AnsiDialect.Instance;

    public IReadOnlyList<IChangeReader> Readers { get; }

    public IReadOnlyList<IStagingProvider> StagingProviders { get; } = [];

    public IReadOnlyList<IChangeWriter> Writers { get; } = [];

    /// <summary>The connection the Runner opened for the task; unopened until the caller opens it.</summary>
    public DbConnection CreateConnection(ConnectionConfig connection, string? credential)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var open = connection.Hosted
            ?? throw new NotSupportedException($"The connection '{connection.Name}' is an ODBC data source, which Sync reads only through the ODBC proxy, in a Runner task: bind its slot to an odbc connection with an odbc_proxy section.");
        var adapter = new DatabaseApiDbConnection(ct => open(ct), EngineNames.Odbc);
        if (!string.IsNullOrWhiteSpace(connection.Database)) adapter.ChangeDatabase(connection.Database);
        return adapter.WithCommandTimeout(connection);
    }

    /// <summary>The source's one database, when the connection names it; a source behind the proxy has no other.</summary>
    public Task<IReadOnlyList<string>> ListDatabasesAsync(DbConnection connection, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<string>>(string.IsNullOrEmpty(connection.Database) ? [] : [connection.Database]);

    public async Task<IReadOnlyList<TableMetadata>> ListTablesAsync(DbConnection connection, string database, CancellationToken cancellationToken)
    {
        var tables = new List<TableMetadata>();
        await foreach (var entry in Api(connection).ReadCatalogAsync(new DatabaseCatalogRequest(), cancellationToken).ConfigureAwait(false))
            tables.Add(new TableMetadata(entry.Schema ?? "", entry.Name));
        return tables;
    }

    public async Task<IReadOnlyList<ColumnMetadata>> ListColumnsAsync(DbConnection connection, string database, string schema, string table, CancellationToken cancellationToken)
    {
        var request = new DatabaseCatalogRequest(string.IsNullOrEmpty(schema) ? null : schema, table);
        await foreach (var entry in Api(connection).ReadCatalogAsync(request, cancellationToken).ConfigureAwait(false))
        {
            return [.. entry.Columns.FieldsList.Select(field =>
            {
                var key = entry.PrimaryKey.ToList().IndexOf(field.Name);
                var native = field.Metadata is { } metadata && metadata.TryGetValue(DatabaseApi.NativeTypeKey, out var type) ? type : field.DataType.Name;
                return new ColumnMetadata(field.Name, native, field.IsNullable, key >= 0, false, key + 1);
            })];
        }

        return [];
    }

    /// <summary>Reads the source's catalog through the proxy: that proves the proxy answers, lets the Runner read the source, and the source's driver answers, whatever SQL the source takes.</summary>
    public async Task<ConnectionTestResult> TestAsync(DbConnection connection, CancellationToken cancellationToken)
    {
        var started = Stopwatch.GetTimestamp();
        try
        {
            if (connection.State != System.Data.ConnectionState.Open) await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            await using var entries = Api(connection).ReadCatalogAsync(new DatabaseCatalogRequest(), cancellationToken).GetAsyncEnumerator(cancellationToken);
            await entries.MoveNextAsync().ConfigureAwait(false);
            return new ConnectionTestResult(true, Stopwatch.GetElapsedTime(started), null, null);
        }
        catch (ConnectionApiException ex)
        {
            // recovery: a failed test is the test's answer, with the proxy's words
            return new ConnectionTestResult(false, Stopwatch.GetElapsedTime(started), null, ex.Message);
        }
    }

    private static IDatabaseConnection Api(DbConnection connection) =>
        (connection as DatabaseApiDbConnection ?? throw new InvalidOperationException($"Expected a {nameof(DatabaseApiDbConnection)}, got {connection.GetType().Name}.")).Inner;
}
