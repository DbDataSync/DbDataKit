using System.Collections.Concurrent;
using System.Data.Common;
using DbDataKit.Sync.Core.Config;
using DbDataKit.Sync.Core.Sql;
using DbDataKit.Sync.Drivers.Abstractions;
using DbDataKit.Sync.Drivers.Generic;

namespace DbDataKit.Sync.Drivers.DuckDb;

/// <summary>
/// The generic staging table (<see cref="BatchInsertStagingProvider"/>) in a DuckDB file. DuckDB has no identity columns, so each staging table's
/// ordinal takes its numbers from a sequence of its own (<see cref="DuckDbDialect.StagingOrdinalSequence"/> and a unique suffix, in the file's
/// <c>main</c> schema), which this provider makes before the table and drops after it. A writer's chunks range over ordinals from 1 to the staged
/// row count, so the numbering starts at 1 for every staging table, and passes that stage into one file at once do not share one.
/// </summary>
internal sealed class DuckDbStagingProvider : IStagingProvider, IStatementPreview
{
    private readonly BatchInsertStagingProvider _preview = new(DuckDbDialect.Instance, DuckDbCatalog.Instance);
    private readonly ConcurrentDictionary<string, string> _sequences = new(StringComparer.Ordinal);

    public string Kind => _preview.Kind;

    public IReadOnlyList<ParameterDescriptor> Parameters => ((IStagingProvider)_preview).Parameters;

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
        var sequence = $"{DuckDbDialect.StagingOrdinalSequence}_{Guid.NewGuid():N}";
        await ExecuteAsync(targetConnection, $"CREATE SEQUENCE {sequence};", cancellationToken);
        try
        {
            var staged = await new BatchInsertStagingProvider(DuckDbDialect.NumberingFrom(sequence), DuckDbCatalog.Instance)
                .StageAsync(targetConnection, target, rows, columnMappings, mappingName, targetColumns, options, cancellationToken);
            _sequences[staged.StagingLocation] = sequence;
            return staged;
        }
        catch
        {
            try
            {
                await ExecuteAsync(targetConnection, $"DROP SEQUENCE IF EXISTS {sequence};", CancellationToken.None);
            }
            catch (DbException)
            {
                // recovery: the error that stopped the staging goes on to the caller; an unused sequence left in the file does no harm
            }
            throw;
        }
    }

    public async Task CleanupAsync(DbConnection targetConnection, StagedChangeSet staged, CancellationToken cancellationToken)
    {
        await _preview.CleanupAsync(targetConnection, staged, cancellationToken);
        if (_sequences.TryRemove(staged.StagingLocation, out var sequence))
            await ExecuteAsync(targetConnection, $"DROP SEQUENCE IF EXISTS {sequence};", cancellationToken);
    }

    public Task<IReadOnlyList<PreviewStatement>> DescribeAsync(PreviewRequest request, CancellationToken cancellationToken) =>
        _preview.DescribeAsync(request, cancellationToken);

    private static async Task ExecuteAsync(DbConnection connection, string statement, CancellationToken cancellationToken)
    {
        using var command = connection.CreateTimedCommand();
        command.CommandText = statement;
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}
