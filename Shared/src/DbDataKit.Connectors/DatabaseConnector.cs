using System.Data.Common;
using System.Globalization;
using System.Runtime.CompilerServices;
using Apache.Arrow;
using DbDataKit.Connections.Api;
using DbDataKit.Connections.Api.Database;
using DbDataKit.Connections.FlightSql;
using DbDataKit.Dialect;
using DbDataKit.Metadata;
using DbDataKit.Odbc.Metadata;
using DbDataKit.Secrets;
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
/// through the write gate to the engine's bulk route (SQL Server's bulk copy, PostgreSQL's binary <c>COPY</c>, batched inserts elsewhere), and the catalog is read with the engine's catalog reader: an ODBC data source's with the driver's
/// catalog functions on a connection of its own, a Flight SQL server's with the protocol's metadata calls.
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
        SecretValue? catalogLogin = null;
        try
        {
            try
            {
                // the driver's catalog functions run on a connection of their own, opened when the catalog is read; the login may be gone by then, so the string is kept with the connection
                if (provider.Engine.Value == OdbcEngine) catalogLogin = SecretValue.From(provider.Composer.Compose(context));
                connection = await provider.OpenAsync(context, cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                catalogLogin?.Dispose();
                throw;
            }
        }
        catch (ConnectionFailureException e) { throw ApiFailures.Exception(e.Failure, e); }
        catch (ConnectionPolicyException e) { throw new ConnectionApiException(new ConnectionApiFailure(ConnectionApiFailureKind.Permission, "connection-policy"), e.Message, e); }
        return new DatabaseConnection(connection, provider, context, options ?? new DatabaseConnectorOptions(), catalogLogin);
    }

    internal const string OdbcEngine = EngineNames.Odbc;

    /// <summary>
    /// What the database of a connection this connector opened says about itself (<see cref="ServerFacts"/>): product, version and, for an ODBC data source, how the driver quotes identifiers and cases names.
    /// It is read with the engine's catalog reader, as the catalog is. A connection of another kind is refused with <see cref="ArgumentException"/>.
    /// </summary>
    public static Task<ServerFacts> ReadServerFactsAsync(IDatabaseConnection connection, CancellationToken cancellationToken = default) =>
        connection is DatabaseConnection opened
            ? opened.ReadServerFactsAsync(cancellationToken)
            : throw new ArgumentException("Only a connection DatabaseConnector opened can be asked for its server's facts.", nameof(connection));

    /// <summary>
    /// The catalog reader of an engine over an open connection; an engine with no reader of its own is read through <c>INFORMATION_SCHEMA</c>. An ODBC data source is read with the driver's catalog functions (<see cref="OdbcCatalogReader"/>)
    /// on a connection of its own, opened here with <paramref name="odbcLogin"/> and closed when the reader is disposed. A Flight SQL server has no reader here: its catalog is read with the protocol's metadata calls (<see cref="FlightSqlCatalog"/>).
    /// </summary>
    internal static async Task<ICatalogReader> CatalogReaderOfAsync(string engine, DbConnection connection, ISqlDialect dialect, SecretValue? odbcLogin, TimeSpan statementTimeout, CancellationToken cancellationToken)
    {
        if (engine != OdbcEngine) return CatalogReaderOf(engine, connection, dialect);
        if (odbcLogin is null) throw new InvalidOperationException("An ODBC connection's catalog needs the connection string it was opened with.");
        return await OdbcCatalogReader.OpenAsync(odbcLogin.RevealString(), OdbcCatalogOptions.Default with { StatementTimeout = statementTimeout }, cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The catalog reader of an engine read over the connection itself; an engine with no reader of its own is read through <c>INFORMATION_SCHEMA</c>.</summary>
    internal static ICatalogReader CatalogReaderOf(string engine, DbConnection connection, ISqlDialect dialect) => engine switch
    {
        EngineNames.SqlServer => new SqlServerCatalogReader(connection, dialect),
        EngineNames.Postgres => new PostgresCatalogReader(connection, dialect),
        EngineNames.MySql or EngineNames.MariaDb => new MySqlCatalogReader(connection, dialect),
        EngineNames.Oracle => new OracleCatalogReader(connection, dialect),
        EngineNames.DuckDb => new DuckDbCatalogReader(connection, dialect),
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
    private readonly SecretValue? _catalogLogin;
    private readonly bool _positional;
    private QueryResult? _open;

    public DatabaseConnection(DbConnection connection, IDbProvider provider, ConnectionContext context, DatabaseConnectorOptions options, SecretValue? catalogLogin = null)
    {
        _connection = connection;
        _provider = provider;
        _dialect = provider.Dialect(context.Definition);
        _failures = new FailureClassifier([provider.FailureMapper]);
        _commandSeconds = context.Definition.Timeouts.CommandS;
        _catalogLogin = catalogLogin;
        Engine = provider.Engine.Value;
        // an ODBC driver takes positional markers only, so the API's @name markers are rewritten to ? and bound in order
        _positional = Engine == DatabaseConnector.OdbcEngine;
        // the gate owns the connection: disposing it closes the connection
        _gate = new WriteGate(Executor(TimeSpan.FromSeconds(_commandSeconds)), new WriteGateOptions(options.Command, options.Log ?? new DiscardLog())
        {
            Access = context.ReadOnly ? Transfer.AccessMode.ReadOnly : Transfer.AccessMode.ReadWrite,
        });
    }

    public string Engine { get; }

    /// <summary>The statement executor over the connection, with the positional rewrite on an ODBC connection.</summary>
    private IWriteExecutor Executor(TimeSpan timeout)
    {
        var ado = new AdoWriteExecutor(_connection, _dialect, timeout);
        return _positional ? new PositionalWriteExecutor(ado, _dialect) : ado;
    }

    /// <summary>A Flight SQL server is reached read-only: its client sends queries and no statement that changes data.</summary>
    private void RefuseWritesOnFlightSql(string what)
    {
        if (_connection is FlightSqlConnection)
            throw ApiFailures.Refused(ConnectionApiFailureKind.Unsupported, "engine-read-only", $"A Flight SQL connection only reads: {what} is not sent to the server. Run it on a connection to the database behind the server.");
    }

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
            cmd.CommandTimeout = Seconds(command.Timeout);
            if (_positional) BindPositional(cmd, command.Text, command.Parameters);
            else
            {
                cmd.CommandText = command.Text;
                Bind(cmd, command.Parameters);
            }
            var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            _open = reader is FlightSqlDataReader flight
                // a Flight SQL server sends Arrow already: its batches are handed over as they came, cut to the size asked for
                ? new QueryResult(cmd, reader, flight.ArrowSchema, token => QueryResult.Cut(flight.ReadBatchesAsync(token), batchRows, token), this)
                : Rows(cmd, reader, ArrowRowReader.Plan(reader), batchRows);
            return _open;
        }
        catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            if (cmd is not null) await cmd.DisposeAsync().ConfigureAwait(false);
            throw Classified(e);
        }
    }

    /// <summary>A result read row by row from the driver and converted to Arrow with the canonical type table.</summary>
    private QueryResult Rows(DbCommand cmd, DbDataReader reader, ArrowRowReader plan, int batchRows)
    {
        return new QueryResult(cmd, reader, plan.Schema, Batches, this);

        async IAsyncEnumerable<RecordBatch> Batches([EnumeratorCancellation] CancellationToken token)
        {
            while (await plan.ReadAsync(reader, batchRows, token).ConfigureAwait(false) is { } batch) yield return batch;
        }
    }

    public async Task<long> ExecuteAsync(DatabaseCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        RefuseWritesOnFlightSql("a statement");
        var parameters = (command.Parameters ?? new Dictionary<string, object?>()).Select(p =>
        {
            var name = ParameterStyleAdapter.StripSigil(p.Key);
            var type = p.Value is null ? CanonicalType.String() : DbDataKit.Dialect.Arrow.ClrCanonicalMap.FromClr(p.Value.GetType()).Result!;
            return new Transfer.SqlParameter("@" + name, name, type, p.Value);
        }).ToList();
        var statement = new SqlStatement("statement", command.Text, parameters, new WriteIntent("statement", WriteKind.Any, "statement"));
        // a timeout of its own runs the statement on an executor with that timeout, over the same connection and the same log; that executor is not disposed, as it would close the connection
        var gate = command.Timeout is null ? _gate : _gate.Sibling(Executor(TimeSpan.FromSeconds(Seconds(command.Timeout))));
        try { return await gate.ExecuteAsync(statement, cancellationToken).ConfigureAwait(false); }
        catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested) { throw Classified(e); }
    }

    public async Task<long> WriteAsync(DatabaseTable table, IAsyncEnumerable<RecordBatch> batches, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(batches);
        RefuseWritesOnFlightSql($"a write to {table}");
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
                _ => new BatchInsertBulkWriter(_dialect, Executor(TimeSpan.FromSeconds(_commandSeconds))),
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
        var source = _connection is FlightSqlConnection flight
            ? FlightSqlCatalog.ReadAsync(flight, request, TimeSpan.FromSeconds(_commandSeconds), cancellationToken)
            : CrawlAsync(request, cancellationToken);
        var entries = source.GetAsyncEnumerator(cancellationToken);
        await using (entries.ConfigureAwait(false))
        {
            while (true)
            {
                try
                {
                    if (!await entries.MoveNextAsync().ConfigureAwait(false)) yield break;
                }
                catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested) { throw Classified(e); }

                yield return entries.Current;
            }
        }
    }

    /// <summary>The catalog through the engine's catalog reader: the tables and views the request names, each with its columns and primary key.</summary>
    private async IAsyncEnumerable<DatabaseCatalogEntry> CrawlAsync(DatabaseCatalogRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var reader = await DatabaseConnector.CatalogReaderOfAsync(Engine, _connection, _dialect, _catalogLogin, TimeSpan.FromSeconds(_commandSeconds), cancellationToken).ConfigureAwait(false);
        try
        {
            var filter = new TableFilter(null, request.Schema is null ? null : LikePattern.Escape(request.Schema), request.Table is null ? null : LikePattern.Escape(request.Table), new HashSet<TableKind> { TableKind.Table, TableKind.View });
            await foreach (var shape in reader.CrawlAsync(filter, cancellationToken).ConfigureAwait(false))
            {
                // a name pattern matches without regard to case on some engines; the request names exact names
                if (request.Schema is not null && shape.Table.Schema != request.Schema) continue;
                if (request.Table is not null && shape.Table.Name != request.Table) continue;
                yield return ArrowRowReader.Entry(shape);
            }
        }
        finally
        {
            if (reader is IAsyncDisposable owned) await owned.DisposeAsync().ConfigureAwait(false);
        }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (_open is { Closed: false } open) await open.DisposeAsync().ConfigureAwait(false);
            await _gate.DisposeAsync().ConfigureAwait(false);
        }
        finally { _catalogLogin?.Dispose(); }
    }

    internal async Task<ServerFacts> ReadServerFactsAsync(CancellationToken cancellationToken)
    {
        if (_connection is FlightSqlConnection)
            throw ApiFailures.Refused(ConnectionApiFailureKind.Unsupported, "engine-facts", "A Flight SQL connection reports its server's facts through the protocol's own metadata calls.");
        try
        {
            var reader = await DatabaseConnector.CatalogReaderOfAsync(Engine, _connection, _dialect, _catalogLogin, TimeSpan.FromSeconds(_commandSeconds), cancellationToken).ConfigureAwait(false);
            try
            {
                return await reader.GetServerFactsAsync(cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                if (reader is IAsyncDisposable owned) await owned.DisposeAsync().ConfigureAwait(false);
            }
        }
        catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested) { throw Classified(e); }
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

    /// <summary>The API's <c>@name</c> markers rewritten to <c>?</c> (skipping strings, comments and quoted names), with one parameter per marker in order; a name used twice is bound twice.</summary>
    private void BindPositional(DbCommand cmd, string text, IReadOnlyDictionary<string, object?>? parameters)
    {
        if (parameters is not { Count: > 0 })
        {
            cmd.CommandText = text;
            return;
        }

        var values = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in parameters) values[ParameterStyleAdapter.StripSigil(key)] = value;
        var positional = ParameterStyleAdapter.ToPositional(text, PositionalWriteExecutor.NamedSource(_dialect));
        cmd.CommandText = positional.Sql;
        foreach (var name in positional.ParameterOrder)
        {
            if (!values.TryGetValue(name, out var value))
                throw ApiFailures.Refused(ConnectionApiFailureKind.Syntax, "parameter-missing", $"The statement names the parameter '{name}', which the command gives no value for.");
            var p = cmd.CreateParameter();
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

/// <summary>An open result: its columns, and its record batches, read once as the caller asks for each.</summary>
internal sealed class QueryResult(DbCommand command, DbDataReader reader, Schema schema, Func<CancellationToken, IAsyncEnumerable<RecordBatch>> batches, DatabaseConnection owner) : IDatabaseResult
{
    private bool _read;

    public bool Closed { get; private set; }

    public Schema Schema => schema;

    public async IAsyncEnumerable<RecordBatch> ReadBatchesAsync([EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        if (_read) throw ApiFailures.Refused(ConnectionApiFailureKind.Unsupported, "result-read", "The result was read already: run the query again to read its rows again.");
        _read = true;
        var rows = batches(cancellationToken).GetAsyncEnumerator(cancellationToken);
        await using (rows.ConfigureAwait(false))
        {
            while (true)
            {
                try
                {
                    if (!await rows.MoveNextAsync().ConfigureAwait(false)) yield break;
                }
                catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested) { throw owner.Classified(e); }

                yield return rows.Current;
            }
        }
    }

    /// <summary>The batches as they come, each one longer than <paramref name="rows"/> cut into slices of at most that many rows.</summary>
    public static async IAsyncEnumerable<RecordBatch> Cut(IAsyncEnumerable<RecordBatch> batches, int rows, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await foreach (var batch in batches.WithCancellation(cancellationToken).ConfigureAwait(false))
        {
            if (batch.Length <= rows)
            {
                yield return batch;
                continue;
            }

            for (var offset = 0; offset < batch.Length; offset += rows) yield return batch.Slice(offset, Math.Min(rows, batch.Length - offset));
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
