using DbDataKit.Connections.Api;
using DbDataKit.Dialect;
using DbDataKit.Transfer;

namespace DbDataKit.Connectors;

/// <summary>
/// The statement executor of a connection whose driver takes positional <c>?</c> markers only (ODBC): a statement written with named markers (the API's <c>@name</c>, a bulk insert's <c>@p0</c>) is rewritten to <c>?</c> with one
/// parameter per marker in order, skipping strings, comments and quoted names. A statement with no named marker goes through as it is.
/// </summary>
internal sealed class PositionalWriteExecutor(IWriteExecutor inner, ISqlDialect dialect) : IWriteExecutor
{
    private static readonly Lazy<ISqlDialect> SqlServer = new(() => DialectCatalog.Builtin.Get(EngineId.SqlServer));

    /// <summary>The dialect named markers are read in: the connection's own when it writes named markers, otherwise SQL Server's <c>@name</c>, which is how the API writes them.</summary>
    public static ISqlDialect NamedSource(ISqlDialect dialect) => dialect.ParameterStyle is ParameterStyle.NamedAt or ParameterStyle.NamedColon ? dialect : SqlServer.Value;

    public Task<long> ExecuteAsync(SqlStatement statement, CancellationToken ct) => inner.ExecuteAsync(Positional(statement), ct);

    public Task<object?> ScalarAsync(SqlStatement statement, CancellationToken ct) => inner.ScalarAsync(Positional(statement), ct);

    public Task BeginAsync(CancellationToken ct) => inner.BeginAsync(ct);

    public Task CommitAsync(CancellationToken ct) => inner.CommitAsync(ct);

    public Task RollbackAsync(CancellationToken ct) => inner.RollbackAsync(ct);

    public Task<bool> TryLockAsync(string resource, bool shared, CancellationToken ct) => inner.TryLockAsync(resource, shared, ct);

    public Task UnlockAsync(string resource, bool shared, CancellationToken ct) => inner.UnlockAsync(resource, shared, ct);

    public ValueTask DisposeAsync() => inner.DisposeAsync();

    private SqlStatement Positional(SqlStatement statement)
    {
        if (statement.Parameters.Count == 0 || statement.Parameters.All(p => p.Marker == "?")) return statement;
        var rewrite = ParameterStyleAdapter.ToPositional(statement.Text, NamedSource(dialect));
        if (rewrite.ParameterOrder.Count == 0) return statement;
        var byName = new Dictionary<string, SqlParameter>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in statement.Parameters) byName[ParameterStyleAdapter.StripSigil(p.Marker)] = p;
        var ordered = rewrite.ParameterOrder.Select(name => byName.TryGetValue(name, out var p)
            ? p with { Marker = "?" }
            : throw ApiFailures.Refused(ConnectionApiFailureKind.Syntax, "parameter-missing", $"The statement names the parameter '{name}', which the command gives no value for.")).ToList();
        return statement with { Text = rewrite.Sql, Parameters = ordered };
    }
}
