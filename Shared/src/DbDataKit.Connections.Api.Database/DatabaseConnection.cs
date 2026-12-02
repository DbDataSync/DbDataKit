using Apache.Arrow;
using DbDataKit.Connections.Api;

namespace DbDataKit.Connections.Api.Database;

/// <summary>The database connection API's name and version.</summary>
public static class DatabaseApi
{
    public static ConnectionApiId Id { get; } = new("database", 1);

    /// <summary>The key of an Arrow field's metadata that holds the column's type as the database names it (<c>nvarchar(40)</c>, <c>numeric(18,2)</c>), in a catalog entry's columns.</summary>
    public const string NativeTypeKey = "dbdatakit.native_type";
}

/// <summary>
/// A query or a statement in the database's own SQL, with its parameters by name. The text writes each parameter as the database's driver expects it: <c>@name</c> for SQL Server, PostgreSQL and MySQL, <c>:name</c> for Oracle,
/// <c>$name</c> for DuckDB, <c>@name</c> for a Flight SQL server and an ODBC data source (sent as positional <c>?</c> markers). A name is given here without its sign (<c>since</c>, not <c>@since</c>). Values are .NET values: <c>int</c>, <c>long</c>, <c>decimal</c>, <c>string</c>, <c>DateTime</c>, <c>DateOnly</c>, <c>byte[]</c>, <c>null</c>.
/// </summary>
/// <param name="Timeout">How long the database may take; null is the connection's own command timeout.</param>
public sealed record DatabaseCommand(string Text, IReadOnlyDictionary<string, object?>? Parameters = null, TimeSpan? Timeout = null);

/// <summary>A table by its schema and name, as the database spells them; a null schema is the connection's default one.</summary>
public sealed record DatabaseTable(string? Schema, string Name)
{
    public override string ToString() => Schema is null ? Name : $"{Schema}.{Name}";
}

/// <summary>The result of a query while it is open: its columns are known first, its rows arrive as Arrow record batches of at most the size asked for, and disposing it ends the query.</summary>
public interface IDatabaseResult : IAsyncDisposable
{
    Schema Schema { get; }

    /// <summary>The rows, read from the database as the caller asks for each batch. The result can be read once.</summary>
    IAsyncEnumerable<RecordBatch> ReadBatchesAsync(CancellationToken cancellationToken = default);
}

/// <summary>Which tables and views <see cref="IDatabaseConnection.ReadCatalogAsync"/> describes: every part is an exact name, and null matches every name.</summary>
public sealed record DatabaseCatalogRequest(string? Schema = null, string? Table = null);

public enum DatabaseObjectKind { Table, View }

/// <summary>A table or a view of the catalog: where it is, its columns as Arrow fields (each with the database's own type under <see cref="DatabaseApi.NativeTypeKey"/>), and its primary key's columns in order, empty when it has none or the database does not say.</summary>
public sealed record DatabaseCatalogEntry(string? Catalog, string? Schema, string Name, DatabaseObjectKind Kind, Schema Columns, IReadOnlyList<string> PrimaryKey);

/// <summary>
/// A connection to a database. The SQL is the database's own: a query written for SQL Server runs on a SQL Server connection. A failed call throws <see cref="ConnectionApiException"/>; a refused statement is
/// <see cref="ConnectionApiFailureKind.Syntax"/> or <see cref="ConnectionApiFailureKind.Permission"/>, a write on a read-only connection is <see cref="ConnectionApiFailureKind.Permission"/>.
/// </summary>
public interface IDatabaseConnection : IAsyncDisposable
{
    /// <summary>The database engine the connection reaches (<c>sqlserver</c>, <c>postgres</c>, <c>mysql</c>, <c>oracle</c>, <c>duckdb</c>, <c>flightsql</c>, <c>odbc</c>), so a caller writes its SQL for it.</summary>
    string Engine { get; }

    /// <summary>Runs a query and opens its result. One result is open at a time on a connection.</summary>
    /// <param name="batchRows">The most rows a record batch holds.</param>
    Task<IDatabaseResult> QueryAsync(DatabaseCommand command, int batchRows = 8192, CancellationToken cancellationToken = default);

    /// <summary>Adds the rows of the batches to a table that exists, matching the batches' columns to the table's by name. Returns the number of rows written.</summary>
    Task<long> WriteAsync(DatabaseTable table, IAsyncEnumerable<RecordBatch> batches, CancellationToken cancellationToken = default);

    /// <summary>Runs a statement that returns no rows (an <c>UPDATE</c>, a <c>DELETE</c>, a <c>CREATE TABLE</c>) and returns the number of rows it changed as the database reports it, or -1 when it does not say.</summary>
    Task<long> ExecuteAsync(DatabaseCommand command, CancellationToken cancellationToken = default);

    /// <summary>The tables and views the request names, by schema and name. System objects are left out.</summary>
    IAsyncEnumerable<DatabaseCatalogEntry> ReadCatalogAsync(DatabaseCatalogRequest? request = null, CancellationToken cancellationToken = default);
}
