using System.Data.Common;
using System.Globalization;
using System.Runtime.CompilerServices;
using Apache.Arrow;
using DbDataKit.Connections.Api;
using DbDataKit.Connections.Api.Database;
using DbDataKit.Dialect;
using DbDataKit.Metadata;
using DbDataKit.Transfer;
using DbDataKit.Transfer.SqlServer;
using Microsoft.Data.SqlClient;
using Npgsql;
using TransferPostgresWriter = DbDataKit.Transfer.Postgres.PostgresBulkWriter;

namespace DbDataKit.Connectors;

/// <summary>What a caller can give a database connection: the log every statement and write goes to before it runs, and the name the log files them under.</summary>
public sealed record DatabaseConnectorOptions
{
    /// <summary>The statement log of the writes (statement hashes and parameter types, no values); null keeps no log.</summary>
    public IStatementLog? Log { get; init; }

    public string Command { get; init; } = "connection";
}

/// <summary>
/// The database connection API over the suite's providers (<see cref="IDbProvider"/>): the provider opens the connection with its login and read-only recipe, a query's rows are converted to Arrow record batches with the canonical type table, a write goes
/// through the write gate to the engine's bulk route (SQL Server's bulk copy, PostgreSQL's binary <c>COPY</c>, batched inserts elsewhere), and the catalog is read with the engine's catalog reader.
/// </summary>
public static class DatabaseConnector
{
    /// <summary>Opens the connection the context describes. With no <paramref name="provider"/>, the shipped provider of the definition's engine (<see cref="ShippedConnectors.Databases"/>).</summary>
    public static async Task<IDatabaseConnection> OpenAsync(ConnectionContext context, IDbProvider? provider = null, DatabaseConnectorOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (provider is null && !ShippedConnectors.Databases.TryGet(context.Definition.Engine, out provider))
            throw ApiFailures.Refused(ConnectionApiFailureKind.Unsupported, "engine-not-shipped", $"The connection `{context.Definition.Name}` is a `{context.Definition.Engine}` connection, which no shipped connector opens (they open {string.Join(", ", ShippedConnectors.Databases.Engines)}).");
        DbConnection connection;
        try { connection = await provider.OpenAsync(context, cancellationToken).ConfigureAwait(false); }
        catch (ConnectionFailureException e) { throw ApiFailures.Exception(e.Failure, e); }
        catch (ConnectionPolicyException e) { throw new ConnectionApiException(new ConnectionApiFailure(ConnectionApiFailureKind.Permission, "connection-policy"), e.Message, e); }
        return new DatabaseConnection(connection, provider, context, options ?? new DatabaseConnectorOptions());
    }

    /// <summary>The catalog reader of an engine over an open connection; an engine with no reader of its own is read through <c>INFORMATION_SCHEMA</c>.</summary>
    internal static ICatalogReader CatalogReaderOf(string engine, DbConnection connection, ISqlDialect dialect) => engine switch
    {
        "sqlserver" => new SqlServerCatalogReader(connection, dialect),
        "postgres" => new PostgresCatalogReader(connection, dialect),
        "mysql" or "mariadb" => new MySqlCatalogReader(connection, dialect),
        "oracle" => new OracleCatalogReader(connection, dialect),
        "duckdb" => new DuckDbCatalogReader(connection, dialect),
        _ => new InformationSchemaCatalogReader(connection, dialect),
    };
}

internal sealed class DatabaseConnection : IDatabaseConnection
{
    private readonly DbConnection _connection;
    private readonly IDbProvider _provider;
    private readonly ISqlDialect _dialect;
    private readonly FailureClassifier _failures;
    private readonly WriteGate _gate;
    private readonly int _commandSeconds;
    private QueryResult? _open;

    public DatabaseConnection(DbConnection connection, IDbProvider provider, ConnectionContext context, DatabaseConnectorOptions options)
    {
        _connection = connection;
        _provider = provider;
        _dialect = provider.Dialect(context.Definition);
        _failures = new FailureClassifier([provider.FailureMapper]);
        _commandSeconds = context.Definition.Timeouts.CommandS;
        Engine = provider.Engine.Value;
        // the gate owns the connection: disposing it closes the connection
        _gate = new WriteGate(new AdoWriteExecutor(connection, _dialect, TimeSpan.FromSeconds(_commandSeconds)), new WriteGateOptions(options.Command, options.Log ?? new DiscardLog())
        {
            Access = context.ReadOnly ? Transfer.AccessMode.ReadOnly : Transfer.AccessMode.ReadWrite,
        });
    }

    public string Engine { get; }

    public async Task<IDatabaseResult> QueryAsync(DatabaseCommand command, int batchRows = 8192, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentOutOfRangeException.ThrowIfLessThan(batchRows, 1);
        if (_open is { Closed: false })
            throw ApiFailures.Refused(ConnectionApiFailureKind.Unsupported, "result-open", "A result of this connection is still open: read it to the end or dispose it before the next query.");
        DbCommand? cmd = null;
        try
        {
            cmd = _connection.CreateCommand();
            cmd.CommandText = command.Text;
            cmd.CommandTimeout = Seconds(command.Timeout);
            Bind(cmd, command.Parameters);
            var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            _open = new QueryResult(cmd, reader, ArrowRowReader.Plan(reader), batchRows, this);
            return _open;
        }
        catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            if (cmd is not null) await cmd.DisposeAsync().ConfigureAwait(false);
            throw Classified(e);
        }
    }

    public async Task<long> ExecuteAsync(DatabaseCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var parameters = (command.Parameters ?? new Dictionary<string, object?>()).Select(p =>
        {
            var name = ParameterStyleAdapter.StripSigil(p.Key);
            var type = p.Value is null ? CanonicalType.String() : DbDataKit.Dialect.Arrow.ClrCanonicalMap.FromClr(p.Value.GetType()).Result!;
            return new Transfer.SqlParameter("@" + name, name, type, p.Value);
        }).ToList();
        var statement = new SqlStatement("statement", command.Text, parameters, new WriteIntent("statement", WriteKind.Any, "statement"));
        // a timeout of its own runs the statement on an executor with that timeout, over the same connection and the same log; that executor is not disposed, as it would close the connection
        var gate = command.Timeout is null ? _gate : _gate.Sibling(new AdoWriteExecutor(_connection, _dialect, TimeSpan.FromSeconds(Seconds(command.Timeout))));
        try { return await gate.ExecuteAsync(statement, cancellationToken).ConfigureAwait(false); }
        catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested) { throw Classified(e); }
    }

    public async Task<long> WriteAsync(DatabaseTable table, IAsyncEnumerable<RecordBatch> batches, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(batches);
        await using var rows = batches.GetAsyncEnumerator(cancellationToken);
        try
        {
            if (!await rows.MoveNextAsync().ConfigureAwait(false)) return 0;
            var first = new ArrowDataBatch(rows.Current);
            var target = new WriteTarget(new TableName(table.Schema, table.Name), first.Schema);
            IBulkWriter writer = _connection switch
            {
                SqlConnection sql => new SqlServerBulkWriter(sql),
                NpgsqlConnection npgsql => new TransferPostgresWriter(npgsql),
                _ => new BatchInsertBulkWriter(_dialect, new AdoWriteExecutor(_connection, _dialect, TimeSpan.FromSeconds(_commandSeconds))),
            };
            return await _gate.BulkWriteAsync(new WriteIntent("write", WriteKind.Insert, table.ToString()), writer, target, Rest(first, rows), new BulkOptions(), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested) { throw Classified(e); }

        static async IAsyncEnumerable<DataBatch> Rest(DataBatch first, IAsyncEnumerator<RecordBatch> rest)
        {
            yield return first;
            while (await rest.MoveNextAsync().ConfigureAwait(false)) yield return new ArrowDataBatch(rest.Current);
        }
    }

    public async IAsyncEnumerable<DatabaseCatalogEntry> ReadCatalogAsync(DatabaseCatalogRequest? request = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        request ??= new DatabaseCatalogRequest();
        var reader = DatabaseConnector.CatalogReaderOf(Engine, _connection, _dialect);
        var filter = new TableFilter(null, request.Schema is null ? null : LikePattern.Escape(request.Schema), request.Table is null ? null : LikePattern.Escape(request.Table), new HashSet<TableKind> { TableKind.Table, TableKind.View });
        var shapes = reader.CrawlAsync(filter, cancellationToken).GetAsyncEnumerator(cancellationToken);
        await using (shapes.ConfigureAwait(false))
        {
            while (true)
            {
                TableShape shape;
                try
                {
                    if (!await shapes.MoveNextAsync().ConfigureAwait(false)) yield break;
                    shape = shapes.Current;
                }
                catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested) { throw Classified(e); }

                // a name pattern matches without regard to case on some engines; the request names exact names
                if (request.Schema is not null && shape.Table.Schema != request.Schema) continue;
                if (request.Table is not null && shape.Table.Name != request.Table) continue;
                yield return ArrowRowReader.Entry(shape);
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_open is { Closed: false } open) await open.DisposeAsync().ConfigureAwait(false);
        await _gate.DisposeAsync().ConfigureAwait(false);
    }

    internal ConnectionApiException Classified(Exception e) => e switch
    {
        ConnectionApiException known => known,
        ConnectionFailureException failure => ApiFailures.Exception(failure.Failure, e),
        GateRefusedException refused => new ConnectionApiException(new ConnectionApiFailure(ConnectionApiFailureKind.Permission, "gate-" + refused.Reason.ToString().ToLowerInvariant()), refused.Message, e),
        _ => ApiFailures.Exception(_failures.Classify(e, _provider.Engine), e),
    };

    private int Seconds(TimeSpan? timeout) => timeout is { } t ? Math.Max(1, (int)Math.Ceiling(t.TotalSeconds)) : _commandSeconds;

    private void Bind(DbCommand cmd, IReadOnlyDictionary<string, object?>? parameters)
    {
        // Oracle's provider binds by position unless told otherwise; the names are what this API binds by
        cmd.GetType().GetProperty("BindByName")?.SetValue(cmd, true);
        foreach (var (key, value) in parameters ?? new Dictionary<string, object?>())
        {
            var p = cmd.CreateParameter();
            p.ParameterName = ParameterStyleAdapter.StripSigil(key);
            p.Value = ParameterValues.Adapt(_dialect.Id, value) ?? DBNull.Value;
            cmd.Parameters.Add(p);
        }
    }

    internal void Closed(QueryResult result)
    {
        if (ReferenceEquals(_open, result)) _open = null;
    }

    private sealed class DiscardLog : IStatementLog
    {
        public void Append(StatementLogEntry entry) { }
    }
}

internal sealed class QueryResult(DbCommand command, DbDataReader reader, ArrowRowReader plan, int batchRows, DatabaseConnection owner) : IDatabaseResult
{
    private bool _read;

    public bool Closed { get; private set; }

    public Schema Schema => plan.Schema;

    public async IAsyncEnumerable<RecordBatch> ReadBatchesAsync([EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        if (_read) throw ApiFailures.Refused(ConnectionApiFailureKind.Unsupported, "result-read", "The result was read already: run the query again to read its rows again.");
        _read = true;
        while (true)
        {
            RecordBatch? batch;
            try { batch = await plan.ReadAsync(reader, batchRows, cancellationToken).ConfigureAwait(false); }
            catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested) { throw owner.Classified(e); }
            if (batch is null) yield break;
            yield return batch;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Closed) return;
        Closed = true;
        owner.Closed(this);
        await reader.DisposeAsync().ConfigureAwait(false);
        await command.DisposeAsync().ConfigureAwait(false);
    }
}
