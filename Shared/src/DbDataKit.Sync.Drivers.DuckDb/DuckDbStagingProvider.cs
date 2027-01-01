using System.Data.Common;
using DbDataKit.Sync.Core.Config;
using DbDataKit.Sync.Core.Sql;
using DbDataKit.Sync.Drivers.Abstractions;
using DbDataKit.Sync.Drivers.Generic;

namespace DbDataKit.Sync.Drivers.DuckDb;

/// <summary>
/// The generic staging table (<see cref="BatchInsertStagingProvider"/>) in a DuckDB file. DuckDB has no identity columns, so the staging table's
/// ordinal takes its numbers from a sequence (<see cref="DuckDbDialect.StagingOrdinalSequence"/>, in the file's <c>main</c> schema), which this
/// provider creates if it is not there before the first staging table is made. The sequence stays in the file: later runs number their rows from it.
/// </summary>
internal sealed class DuckDbStagingProvider : IStagingProvider, IStatementPreview
{
    private readonly BatchInsertStagingProvider _inner = new(DuckDbDialect.Instance, DuckDbCatalog.Instance);

    public string Kind => _inner.Kind;

    public IReadOnlyList<ParameterDescriptor> Parameters => ((IStagingProvider)_inner).Parameters;

    public async Task<StagedChangeSet> StageAsync(
        DbConnection targetConnection,
        TableRef target,
        IAsyncEnumerable<ChangeRow> rows,
        IReadOnlyList<ColumnMapping> columnMappings,
        string mappingName,
        IReadOnlyList<CachedColumn> targetColumns,
        IReadOnlyDictionary<string, string> options,
        CancellationToken cancellationToken)
    {
        using (var create = targetConnection.CreateTimedCommand())
        {
            create.CommandText = $"CREATE SEQUENCE IF NOT EXISTS {DuckDbDialect.StagingOrdinalSequence};";
            await create.ExecuteNonQueryAsync(cancellationToken);
        }

        return await _inner.StageAsync(targetConnection, target, rows, columnMappings, mappingName, targetColumns, options, cancellationToken);
    }

    public Task CleanupAsync(DbConnection targetConnection, StagedChangeSet staged, CancellationToken cancellationToken) =>
        _inner.CleanupAsync(targetConnection, staged, cancellationToken);

    public Task<IReadOnlyList<PreviewStatement>> DescribeAsync(PreviewRequest request, CancellationToken cancellationToken) =>
        _inner.DescribeAsync(request, cancellationToken);
}
