using System.Data.Common;
using DbDataKit.Transfer;
using DbDataKit.Sync.Core.Config;
using DbDataKit.Sync.Drivers.Abstractions;
using DbDataKit.Sync.Drivers.Generic;
using DbDataKit.Sync.Core.Sql;

namespace DbDataKit.Sync.Drivers.MsSql;

/// <summary>
/// Makes the target *match* the change set within one segment's scope: rows are inserted, updated, and
/// — unlike <see cref="MsSqlMergeWriter"/> — deleted when they exist in the target's scope but not in
/// the change set. This is what lets a batch reload converge, since a full-scan reader can only report
/// rows that exist and never ones that were removed at the source.
/// <para>
/// The scope is applied by a CTE that pre-filters the target *before* MERGE evaluates matching, rather
/// than by a predicate inside a WHEN clause. The distinction matters: a WHEN-clause filter still makes
/// the engine compare the change set against the entire target table (and consider every row of it for
/// <c>NOT MATCHED BY SOURCE</c>), so the segment bounds the rows *affected* while doing nothing to
/// bound what is scanned and locked. Filtering in the CTE is what makes a segmented reload actually
/// cheap, and keeps the delete side from ranging over rows the segment was supposed to exclude.
/// </para>
/// </summary>
public sealed class MsSqlMergeReconcileWriter : IChangeWriter, IStatementPreview
{
    public string Kind => MsSqlDriverKinds.MergeReconcile;

    public bool SupportsReconciliation => true;

    /// <summary>A MERGE with an insert, an update and a delete branch, and SQL Server checks the privilege of every branch.</summary>
    public WritePrivileges NeedsPrivileges => WritePrivileges.All;

    /// <summary>MERGE matches on the target's primary key, every key column mapped (<see cref="MsSqlTargetShape.RequireMergeKey"/>).</summary>
    public KeyNeed NeedsKey => KeyNeed.TargetKey;

    public async Task<WriteResult> ApplyAsync(
        DbConnection targetConnection,
        TableRef target,
        StagedChangeSet staged,
        IReadOnlyList<ColumnMapping> columnMappings,
        string mappingName,
        IReadOnlyList<CachedColumn> targetColumns,
        IReadOnlyDictionary<string, string> options,
        CancellationToken cancellationToken)
    {
        targetConnection.ChangeDatabase(target.Database);

        var shape = MsSqlTargetShape.FromCachedColumns(mappingName, targetColumns, target, columnMappings);
        var scope = SegmentScope.Resolve(SegmentSerializer.ReadOptional(options), shape.Columns, columnMappings);
        var merge = BuildMerge(shape, scope.Filter, staged.StagingLocation);

        using var cmd = targetConnection.CreateTimedCommand();
        cmd.CommandText = merge.Text;
        SegmentScope.AddTo(cmd, MsSqlDialect.Instance, MsSqlValueBinding.Instance, merge.Slots, scope.Column);

        var rowsAffected = await MsSqlIdentityInsert.RunAsync(
            targetConnection, transaction: null, shape.QuotedTarget, shape.RequiresIdentityInsert,
            () => cmd.ExecuteNonQueryAsync(cancellationToken),
            cancellationToken);

        return new WriteResult(rowsAffected);
    }

    /// <summary>
    /// SELECT * rather than just the mapped columns: the CTE has to stay updatable for MERGE to use it
    /// as a target, and projecting a subset of columns is one of the things that stops it being.
    /// </summary>
    internal static BuiltStatement BuildMerge(MsSqlTargetShape shape, ScopeFilter scope, string stagingLocation) =>
        ScopedStatements.Merge(MsSqlTargetShape.Syntax, shape.ToSpec(stagingLocation) with
        {
            KeyColumns = shape.RequireMergeKey(),
            Scope = scope,
            DeleteUnmatchedInScope = true,
        });

    public async Task<IReadOnlyList<PreviewStatement>> DescribeAsync(
        PreviewRequest request, CancellationToken cancellationToken)
    {
        request.Connection.ChangeDatabase(request.Target.Database);

        var shape = await MsSqlTargetShape.LoadAsync(
            request.Connection, request.Target, request.ColumnMappings, cancellationToken);
        var segment = SegmentSerializer.ReadOptional(request.Options);
        var scope = SegmentScope.Resolve(segment, shape.Columns, request.ColumnMappings);

        return
        [
            new PreviewStatement(
                PreviewStages.Write, "Merge the staged rows and remove anything else in scope",
                BuildMerge(shape, scope.Filter, "#Staging_<per pass>").Text, PreviewOrigin.BuiltIn,
                segment is null
                    ? "WHEN NOT MATCHED BY SOURCE deletes within the scope this writer was given — " +
                      "unsegmented, that scope is the whole table."
                    : $"Scoped to {segment.Describe()}; rows outside it are untouched."),
        ];
    }
}
