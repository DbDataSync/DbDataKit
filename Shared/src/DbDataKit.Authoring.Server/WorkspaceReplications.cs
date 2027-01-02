using DbDataKit.Authoring;
using DbDataKit.Sync.Core.Secrets;
using DbDataKit.Sync.Core.Config;
using DbDataKit.Sync.Packaging;

namespace DbDataKit.Authoring.Server;

/// <summary>A replication mapping of a Sync project of the workspace, with the table it writes as the Sync project describes it (<see cref="ReplicationMappingTargets"/>).</summary>
/// <param name="Project">The Sync project, by its name in the workspace file.</param>
/// <param name="Replication">The replication of the project.</param>
/// <param name="Mapping">The mapping of the replication.</param>
/// <param name="Package">The package the Sync project is published as on a Runner (<see cref="PackageArtifacts.NameOf"/>), whose slots <see cref="Slots"/> are.</param>
/// <param name="Slots">The slot of each target connection, one per target of the mapping.</param>
/// <param name="Engine">The target's engine (<c>sqlserver</c>, <c>postgres</c>), which the columns' types are written in.</param>
/// <param name="Schema">The schema of the table the mapping writes.</param>
/// <param name="Table">The table the mapping writes.</param>
/// <param name="Columns">The table's columns, as a run of the mapping would create them.</param>
/// <param name="Key">The table's key, in order.</param>
/// <param name="Continuous">True when the replication is scheduled <c>Continuous</c> (its own run keeps the table current), false when it is <c>Periodic</c>.</param>
public sealed record WorkspaceMappingTarget(string Project, string Package, string Replication, string Mapping, IReadOnlyList<string> Slots, string Engine, string Schema, string Table,
    IReadOnlyList<MappingTargetColumn> Columns, IReadOnlyList<string> Key, bool Continuous = false);

/// <summary>
/// The replication mappings a Build model refers to (<c>replication: &lt;sync project&gt;/&lt;replication&gt;/&lt;mapping&gt;</c>), found in the same draft as the Build project: the workspace file at the root of the
/// draft (<see cref="WorkspaceLayout"/>) names the Sync project and its folder, and Sync's own reader and describer give the table the mapping writes, from the mapping's column cache. Nothing reads a database or a secret.
/// Design: DbDataBuild/docs/models.md#reading-the-table-a-replication-mapping-writes
/// </summary>
public static class WorkspaceReplications
{
    /// <summary>The root of the workspace that holds <paramref name="projectRoot"/>: the nearest folder at or above it with a <see cref="WorkspaceLayout.FileName"/>; null when there is none.</summary>
    public static string? WorkspaceRootOf(string projectRoot)
    {
        for (var folder = new DirectoryInfo(Path.GetFullPath(projectRoot)); folder is not null; folder = folder.Parent)
        {
            if (File.Exists(Path.Combine(folder.FullName, WorkspaceLayout.FileName))) return folder.FullName;
            // a workspace is one git repository: its file is at the repository's root, never above it
            if (Directory.Exists(Path.Combine(folder.FullName, ".git")) || File.Exists(Path.Combine(folder.FullName, ".git"))) return null;
        }
        return null;
    }

    /// <summary>
    /// The mapping <paramref name="replication"/>/<paramref name="mapping"/> of the Sync project <paramref name="project"/> in the workspace at <paramref name="workspaceRoot"/>, or the sentence that says why there is none:
    /// the project is not in the workspace file or is not a <c>sync</c> project, the replication or the mapping does not exist or does not read, the mapping writes tables of different names, or its column cache is empty.
    /// </summary>
    public static (WorkspaceMappingTarget? Target, string? Problem) Find(string workspaceRoot, string project, string replication, string mapping)
    {
        var reference = $"{project}/{replication}/{mapping}";
        WorkspaceLayout layout;
        try { layout = WorkspaceLayout.Read(workspaceRoot); }
        // recovery: each problem below is the answer, a sentence the check reports on the model that refers to the mapping, and carries the exception's message
        catch (WorkspaceLayoutException ex) { return (null, $"`{reference}` cannot be resolved: {ex.Message}"); }
        if (layout.Find(project) is not { } found)
            return (null, $"The workspace has no project `{project}` ({WorkspaceLayout.FileName} lists {(layout.Projects.Count == 0 ? "none" : string.Join(", ", layout.Projects.Select(p => $"`{p.Name}`")))}).");
        if (found.Kind != ProjectKindNames.Sync)
            return (null, $"`{project}` is a {found.Kind} project; a model refers to a mapping of a {ProjectKindNames.Sync} project.");

        var folder = found.AtRoot ? workspaceRoot : Path.Combine(workspaceRoot, found.Path);
        var config = ConfigRepository.ReadOnly(Path.Combine(folder, "config"), new SecretStore([], null));
        ReplicationTaskConfig task;
        TableMappingConfig table;
        IReadOnlyDictionary<string, ConnectionConfig> connections;
        try
        {
            if (!config.ListReplications().Contains(replication, StringComparer.Ordinal))
                return (null, $"The Sync project `{project}` has no replication `{replication}`.");
            if (!config.ListTableMappings(replication).Contains(mapping, StringComparer.Ordinal))
                return (null, $"The replication `{replication}` of the Sync project `{project}` has no mapping `{mapping}`.");
            task = config.LoadReplicationTask(replication);
            table = config.LoadTableMapping(replication, mapping);
            connections = config.LoadAllConnections().ToDictionary(c => c.Name, StringComparer.Ordinal);
        }
        catch (Exception ex) when (ex is ConfigFileException or ConfigValidationException or MappingLoadingException or IOException or InvalidOperationException or YamlDotNet.Core.YamlException)
        {
            // recovery: the answer says why the mapping does not read, with the reader's message
            return (null, $"The mapping `{reference}` does not read: {ex.Message}");
        }

        IReadOnlyList<MappingTarget> targets;
        try { targets = ReplicationMappingTargets.Describe(task, table, connections); }
        // recovery: the answer says why the mapping does not read, with the reader's message
        catch (ConfigValidationException ex) { return (null, $"The mapping `{reference}` does not read: {ex.Message}"); }
        if (targets.Count == 0)
            return (null, $"The mapping `{reference}` has no target whose connection the Sync project configures.");
        var first = targets[0];
        if (targets.Any(t => !string.Equals(t.Schema, first.Schema, StringComparison.OrdinalIgnoreCase) || !string.Equals(t.Table, first.Table, StringComparison.OrdinalIgnoreCase)))
            return (null, $"The mapping `{reference}` writes {string.Join(" and ", targets.Select(t => $"`{t.Schema}.{t.Table}`"))}: a model reads one table, so its targets must name the same one.");
        if (first.Columns.Count == 0)
            return (null, $"The mapping `{reference}` has no cached columns: run the Sync project's describe of its source and refresh the mapping's column cache, then check again.");
        return (new WorkspaceMappingTarget(project, PackageArtifacts.NameOf(project), replication, mapping, [.. targets.Select(t => t.Slot).Distinct(StringComparer.Ordinal)], first.Engine, first.Schema, first.Table,
            first.Columns, first.Key, task.Scheduling.Mode == ScheduleMode.Continuous), null);
    }
}
