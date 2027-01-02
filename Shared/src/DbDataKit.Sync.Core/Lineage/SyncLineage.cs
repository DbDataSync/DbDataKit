using DbDataKit.Connections;
using DbDataKit.Lineage;
using DbDataKit.Sync.Core.Config;

namespace DbDataKit.Sync.Core.Lineage;

/// <summary>One replication with its table mappings, as the configuration holds them.</summary>
public sealed record SyncReplication(ReplicationTaskConfig Task, IReadOnlyList<TableMappingConfig> Mappings);

/// <summary>How a package names what its mappings touch: its project, and the slot each connection becomes (the name the package's manifest declares).</summary>
public sealed record SyncPackageNaming(string Project, Func<string, string> SlotName)
{
    /// <summary>The slot the connection becomes (<see cref="PackageLineage.SlotConnection"/>), with its engine.</summary>
    public ConnectionDefinition SlotOf(ConnectionConfig c) => PackageLineage.SlotConnection(SlotName(c.Name), SyncConnectionFile.EngineFor(c.DriverType).Engine);

    /// <summary>
    /// A table of the slot the connection becomes. An endpoint that names another database of the server than the connection's own keeps that database whatever the channel binds
    /// (<see cref="ConfigRepository.FollowsBinding"/>), so it is part of the id; one that names the connection's own follows the binding and is not.
    /// </summary>
    public DatasetIdentity Dataset(ConnectionConfig c, string? database, string? schema, string table)
    {
        var other = string.IsNullOrWhiteSpace(database) || string.Equals(database, c.Database, StringComparison.OrdinalIgnoreCase) ? null : database;
        return PackageLineage.SlotDataset(SlotOf(c), other, schema, table);
    }
}

/// <summary>
/// Sync's part of the suite's lineage graph (plan 18, G07), in the shared <c>DbDataKit.Lineage</c> types and the identity <see cref="LineageIdentity"/> gives a table, so a table Sync writes and the same table a Build model
/// reads are one node. Design lineage is what the configuration says can flow: for every table mapping, a <c>replicates</c> edge from each source table to each target table (declared), and for every column mapping a column edge
/// from the source column to the target column, with its transform as the detail. A source that is a hand-written query has no table: it is a node of its own whose upstream is unknown. Without column mappings the mapping
/// is table-level only (the columns are the source's, and the config does not list them).
/// </summary>
public static class SyncLineage
{
    /// <summary>The kind of a replication mapping's node in a package's dependency graph; its name is <c>&lt;replication&gt;/&lt;mapping&gt;</c>.</summary>
    public const string MappingNodeKind = "sync-mapping";

    /// <summary>The connection as lineage identifies it (its engine and address, with <paramref name="database"/> when an endpoint names another one than the connection's own): what a table of it is a node of, for the graph and for the checks that are stored under the same identity (plan 23a FQ10).</summary>
    public static ConnectionDefinition DefinitionOf(ConnectionConfig c, string? database)
    {
        var (engine, dialect) = SyncConnectionFile.EngineFor(c.DriverType);
        return new ConnectionDefinition
        {
            Name = c.Name, Engine = engine, Dialect = dialect, ConnectionString = c.ConnectionString,
            // an endpoint with no database of its own ("" says so on purpose) stays in the connection's
            Address = string.IsNullOrWhiteSpace(c.Host) ? null : new AddressSpec { Host = c.Host, Port = c.Port, Database = string.IsNullOrEmpty(database) ? c.Database : database },
        };
    }

    /// <summary>
    /// The replications and connections of a configuration repository, as the graph is built from them: one that cannot be read is left out and named in <paramref name="problems"/> (by the kind of failure, never its message, which can quote a value), and takes none
    /// of the others with it. Shared by the endpoint and the command line, so both say the same.
    /// </summary>
    public static (IReadOnlyList<SyncReplication> Replications, IReadOnlyDictionary<string, ConnectionConfig> Connections) Load(ConfigRepository configRepository, List<string> problems)
    {
        var connections = new Dictionary<string, ConnectionConfig>(StringComparer.Ordinal);
        try { foreach (var connection in configRepository.LoadAllConnections()) connections[connection.Name] = connection; }
        catch (Exception ex) when (ex is ConfigFileException or ConfigValidationException) { problems.Add($"The connections cannot be read ({ex.GetType().Name}), so no replication has a source or a target in the graph."); }

        var replications = new List<SyncReplication>();
        foreach (var name in configRepository.ListReplications())
        {
            try
            {
                var task = configRepository.LoadReplicationTask(name);
                var mappings = configRepository.ListTableMappings(name).Select(m => configRepository.LoadTableMapping(name, m)).ToList();
                replications.Add(new SyncReplication(task, mappings));
            }
            catch (Exception ex) when (ex is ConfigFileException or ConfigValidationException or MappingLoadingException)
            {
                problems.Add($"Replication '{name}' is left out: its configuration could not be read ({ex.GetType().Name}).");
            }
        }
        return (replications, connections);
    }

    /// <summary>
    /// The design lineage of the replications. <paramref name="connections"/> are the configured connections by name; a mapping that names none, or one that is not configured, is left out and said in <paramref name="notes"/>.
    /// With <paramref name="package"/> the graph is a package's: each table is named by the slot its connection becomes (<see cref="SyncPackageNaming.Dataset"/>), so the Runner names it with the connection the channel binds, and each edge names
    /// its mapping's node. Without it the tables are named by the connections' own addresses, as the command line and the Workspace's tools show them.
    /// </summary>
    public static LineageGraph Design(IReadOnlyList<SyncReplication> replications, IReadOnlyDictionary<string, ConnectionConfig> connections, List<string>? notes = null, SyncPackageNaming? package = null)
    {
        var nodes = new Dictionary<string, LineageNode>(StringComparer.Ordinal);
        var edges = new List<LineageEdge>();
        // the definition a column id folds its name by, and the dataset a table of the connection is
        (ConnectionDefinition Definition, DatasetIdentity Identity)? Table(string? connection, string? database, string? schema, string table)
        {
            if (connection is null || !connections.TryGetValue(connection, out var c)) return null;
            if (package is not null) return (package.SlotOf(c), package.Dataset(c, database, schema, table));
            var definition = DefinitionOf(c, database);
            return (definition, LineageIdentity.Dataset(definition, schema, table));
        }

        foreach (var replication in replications.OrderBy(r => r.Task.Name, StringComparer.Ordinal))
            foreach (var mapping in replication.Mappings.OrderBy(m => m.Name, StringComparer.Ordinal))
            {
                var where = $"{replication.Task.Name}/{mapping.Name}";
                var node = package is null ? null : LineageIdentity.PackageReference(package.Project, MappingNodeKind, where);
                var related = new Dictionary<string, (string Id, DatasetIdentity Identity, ConnectionDefinition Definition)>(StringComparer.Ordinal);
                var sources = new List<(string Id, DatasetIdentity? Identity, ConnectionDefinition? Definition)>();
                foreach (var source in mapping.Sources)
                {
                    var connection = source.ConnectionName ?? replication.Task.Endpoints.Source?.ConnectionName;
                    var database = source.Database ?? replication.Task.Endpoints.Source?.Database;
                    if (!string.IsNullOrWhiteSpace(source.Query))
                    {
                        // a hand-written query reads tables the configuration does not list: a node of its own, whose upstream is unknown
                        var id = $"sync-query://{where}";
                        nodes[id] = new LineageNode(id, NodeKind.Dataset, $"query of {where}", UnknownUpstream: true, new Dictionary<string, string> { ["replication"] = replication.Task.Name, ["mapping"] = mapping.Name });
                        sources.Add((id, null, null));
                    }
                    else if (Table(connection, database, source.Schema, source.Table) is not { } table) notes?.Add($"{where}: the source connection `{connection}` is not configured, so the mapping has no source in the graph.");
                    else
                    {
                        var (definition, identity) = table;
                        nodes.TryAdd(identity.ToString(), new LineageNode(identity.ToString(), NodeKind.Dataset, $"{source.Schema}.{source.Table}", UnknownUpstream: true, new Dictionary<string, string> { ["connection"] = connection! }));
                        sources.Add((identity.ToString(), identity, definition));
                    }

                    // the tables a column is joined from (the mapping's relationships) are on the primary source's connection and database, and feed the target too
                    if (source == mapping.Sources[0])
                        foreach (var relationship in mapping.Relationships.Where(r => mapping.ColumnMappings.Any(c => c.Relationship == r.Name)))
                            if (Table(connection, database, relationship.Schema, relationship.Table) is { } joined)
                            {
                                var (definition, identity) = joined;
                                nodes.TryAdd(identity.ToString(), new LineageNode(identity.ToString(), NodeKind.Dataset, $"{relationship.Schema}.{relationship.Table}", UnknownUpstream: true, new Dictionary<string, string> { ["connection"] = connection! }));
                                related[relationship.Name] = (identity.ToString(), identity, definition);
                            }
                }
                var targets = new List<(string Id, DatasetIdentity Identity, ConnectionDefinition Definition)>();
                foreach (var target in mapping.Targets)
                {
                    var connection = target.ConnectionName ?? replication.Task.Endpoints.Target?.ConnectionName;
                    if (Table(connection, target.Database ?? replication.Task.Endpoints.Target?.Database, target.Schema, target.Table) is not { } table) { notes?.Add($"{where}: the target connection `{connection}` is not configured, so the mapping has no target in the graph."); continue; }
                    var (definition, identity) = table;
                    // what Sync writes is fed by the source: the upstream of the target is known
                    nodes[identity.ToString()] = new LineageNode(identity.ToString(), NodeKind.Dataset, $"{target.Schema}.{target.Table}", UnknownUpstream: false, new Dictionary<string, string> { ["connection"] = connection! });
                    targets.Add((identity.ToString(), identity, definition));
                }

                foreach (var from in sources.Select(s => s.Id).Concat(related.Values.Select(r => r.Id)).Distinct(StringComparer.Ordinal))
                    foreach (var (to, _, _) in targets)
                        if (from != to) edges.Add(new LineageEdge(from, to, EdgeKind.Replicates, Granularity.Table, Confidence.Declared, where, node));

                // column mappings relate each source's columns to the one target's (several targets name columns of the one they belong to); a joined column comes from the first source's join
                if (targets.Count == 1)
                    foreach (var (sourceId, identityOf, definitionOf) in sources)
                    foreach (var column in mapping.ColumnMappings)
                    {
                        if (identityOf is not { } sourceIdentity) break;
                        if (column.Relationship is not null && sourceId != sources[0].Id) continue;
                        var (_, fromIdentity, fromDefinition) = column.Relationship is { } name && related.TryGetValue(name, out var join) ? join : (sourceId, sourceIdentity, definitionOf!);
                        var fromId = LineageIdentity.Column(fromDefinition, fromIdentity, column.SourceColumn);
                        var toId = LineageIdentity.Column(targets[0].Definition, targets[0].Identity, column.TargetColumn);
                        nodes.TryAdd(fromId, new LineageNode(fromId, NodeKind.Column, column.SourceColumn, UnknownUpstream: true));
                        nodes[toId] = new LineageNode(toId, NodeKind.Column, column.TargetColumn, UnknownUpstream: false);
                        edges.Add(new LineageEdge(fromId, toId, EdgeKind.Replicates, Granularity.Column, Confidence.Declared, column.Transform, node));
                    }
            }
        return new LineageGraph(nodes.Values, edges.Distinct());
    }
    /// <summary>
    /// The tables a pass of <paramref name="mapping"/> reads and writes, as the dataset lines of the DbDataKit.Jobs library's <c>run.Lineage</c> (<see cref="RunTables"/>; plan 24a UC13): a drain reports them after a pass that wrote rows, so the
    /// Runner tells its paired serving groups the targets changed, and the API's <c>data.changed</c> names the same tables. A source that is a hand-written query and an endpoint whose connection is not configured are left out.
    /// </summary>
    public static (IReadOnlyList<string> Reads, IReadOnlyList<string> Writes) TablesOf(ReplicationTaskConfig task, TableMappingConfig mapping, IReadOnlyDictionary<string, ConnectionConfig> connections)
    {
        ConnectionDefinition? Definition(string? name, string? database) => name is not null && connections.TryGetValue(name, out var c) ? DefinitionOf(c, database) : null;
        var reads = new List<RunTable>();
        foreach (var source in mapping.Sources)
        {
            if (!string.IsNullOrWhiteSpace(source.Query) || string.IsNullOrWhiteSpace(source.Table)) continue;
            if (Definition(source.ConnectionName ?? task.Endpoints.Source?.ConnectionName, source.Database ?? task.Endpoints.Source?.Database) is { } definition) reads.Add(new RunTable(definition, source.Schema, source.Table));
        }

        var writes = new List<RunTable>();
        foreach (var target in mapping.Targets)
            if (Definition(target.ConnectionName ?? task.Endpoints.Target?.ConnectionName, target.Database ?? task.Endpoints.Target?.Database) is { } definition) writes.Add(new RunTable(definition, target.Schema, target.Table));

        return (RunTables.Datasets(reads), RunTables.Datasets(writes));
    }
}
