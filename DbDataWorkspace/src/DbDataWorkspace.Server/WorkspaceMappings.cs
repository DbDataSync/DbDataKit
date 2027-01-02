using DbDataKit.Authoring.Server;
using DbDataKit.Build.Commands;
using DbDataKit.Build.Models;

namespace DbDataWorkspace.Server;

/// <summary>
/// The replication mappings a Build project's models refer to, resolved in the Sync projects of the workspace at <paramref name="workspaceRoot"/> (<see cref="WorkspaceReplications"/>), with each column of the table the
/// mapping writes given the logical type a model declares (<see cref="ProjectCommands.LogicalTypes"/>). A column whose type has no logical type makes the reference an error that names the column and the reason.
/// Design: DbDataBuild/docs/models.md#reading-the-table-a-replication-mapping-writes
/// </summary>
internal sealed class WorkspaceMappings(string workspaceRoot) : IReplicationMappings
{
    public ReplicationLookup Find(string project, string replication, string mapping)
    {
        var (target, problem) = WorkspaceReplications.Find(workspaceRoot, project, replication, mapping);
        if (target is null) return ReplicationLookup.Missing(problem ?? $"`{project}/{replication}/{mapping}` is not a replication mapping of the workspace.");
        var typed = ProjectCommands.LogicalTypes(target.Engine, [.. target.Columns.Select(c => (c.Name, c.Type, c.Nullable))]);
        if (typed.FirstOrDefault(c => c.Type.LogicalType is null) is { Name: not null } untyped)
            return ReplicationLookup.Missing($"The column `{untyped.Name}` of the table the mapping `{project}/{replication}/{mapping}` writes has no type a model can declare: {untyped.Type.Reason}.");
        var columns = typed.Select(c => new ColumnDefinition(c.Name, c.Type.LogicalType!, c.Nullable)).ToList();
        return ReplicationLookup.Found(new ReplicationMapping($"{project}/{replication}/{mapping}", target.Project, target.Package, target.Replication, target.Mapping, target.Slots,
            target.Schema, target.Table, columns, target.Key, target.Continuous));
    }
}
