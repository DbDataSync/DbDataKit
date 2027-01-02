using Apache.Arrow;
using DbDataKit.Connections.Api.Database;

namespace DbDataBuild.Tests.Unit;

/// <summary>
/// A connection as the ODBC proxy gives it, over a DuckDB file: the proxy takes parameters as <c>@name</c> (it rewrites them for the source's driver), and DuckDB takes <c>$name</c>, so the marker is rewritten here. The
/// statements it was given are kept.
/// </summary>
public sealed class FakeProxy(IDatabaseConnection source) : IDatabaseConnection
{
    public List<DatabaseCommand> Statements { get; } = [];

    public string Engine => "odbc";

    public Task<IDatabaseResult> QueryAsync(DatabaseCommand command, int batchRows = 8192, CancellationToken cancellationToken = default)
    {
        Statements.Add(command);
        var text = command.Text;
        foreach (var name in (command.Parameters ?? new Dictionary<string, object?>()).Keys) text = text.Replace("@" + name, "$" + name, StringComparison.Ordinal);
        return source.QueryAsync(command with { Text = text }, batchRows, cancellationToken);
    }

    public IAsyncEnumerable<DatabaseCatalogEntry> ReadCatalogAsync(DatabaseCatalogRequest? request = null, CancellationToken cancellationToken = default) => source.ReadCatalogAsync(request, cancellationToken);

    public Task<long> WriteAsync(DatabaseTable table, IAsyncEnumerable<RecordBatch> batches, CancellationToken cancellationToken = default) => throw new NotSupportedException("The ODBC proxy only reads.");

    public Task<long> ExecuteAsync(DatabaseCommand command, CancellationToken cancellationToken = default) => throw new NotSupportedException("The ODBC proxy only reads.");

    public ValueTask DisposeAsync() => source.DisposeAsync();
}
