namespace DbDataKit.Sync.Core.Config;

/// <summary>
/// Merges a replication's endpoints with a table mapping's own settings into the fully-resolved
/// <see cref="TableRef"/> that drivers consume.
/// <para>
/// The whole point of doing this in one place is that no reader, writer or staging provider has to
/// know inheritance exists. They receive a reference with every field filled in, exactly as they did
/// before endpoints were a concept.
/// </para>
/// </summary>
public static class EndpointResolution
{
    /// <summary>The connection the source side reads: the mapping's own, or the replication's endpoint.</summary>
    public static string SourceConnectionName(ReplicationTaskConfig task, TableSpec spec) =>
        Resolve(spec.ConnectionName, task.Endpoints.Source?.ConnectionName, task.Name, "source");

    /// <summary>The connection the target side writes: the mapping's own, or the replication's endpoint.</summary>
    public static string TargetConnectionName(ReplicationTaskConfig task, TableSpec spec) =>
        Resolve(spec.ConnectionName, task.Endpoints.Target?.ConnectionName, task.Name, "target");

    /// <summary>
    /// The source side with its connection's database filled in. <paramref name="connection"/> gives a connection as the run opens it (<see cref="ConfigRepository.LoadConnection"/>, with a channel's binding applied),
    /// so the table is always in the database of the connection that is used.
    /// </summary>
    public static SourceTableRef ResolveSource(ReplicationTaskConfig task, SourceTableSpec spec, Func<string, ConnectionConfig> connection)
    {
        var name = SourceConnectionName(task, spec);
        return new()
        {
            ConnectionName = name,
            Database = DatabaseOf(connection(name)),
            Schema = spec.Schema,
            Table = spec.Table,
            Filter = spec.Filter,
            Query = spec.Query,
            AllowSubquery = spec.AllowSubquery,
        };
    }

    public static TableRef ResolveTarget(ReplicationTaskConfig task, TableSpec spec, Func<string, ConnectionConfig> connection)
    {
        var name = TargetConnectionName(task, spec);
        return new()
        {
            ConnectionName = name,
            Database = DatabaseOf(connection(name)),
            Schema = spec.Schema,
            Table = spec.Table,
        };
    }

    // a SQL Server connection is switched to the database of each table it reads or writes, so it must name one
    private static string DatabaseOf(ConnectionConfig connection)
    {
        var database = connection.TableDatabase();
        if (database.Length == 0 && connection.DriverType == DriverIds.MsSql)
            throw new ConfigValidationException(
                $"Connection '{connection.Name}' names no database, and a SQL Server connection a replication uses names one: add `database` to its address, or `Database=` to its connection string.");
        return database;
    }

    /// <summary>
    /// Validates that every side of a mapping names a connection, its own or the replication's endpoint, and throws naming the side that
    /// doesn't. Called at save time so a mapping that cannot run is rejected while the operator is still looking at it, rather than at the first run.
    /// </summary>
    public static void Validate(ReplicationTaskConfig task, TableMappingConfig mapping)
    {
        foreach (var source in mapping.Sources)
            SourceConnectionName(task, source);
        foreach (var target in mapping.Targets)
            TargetConnectionName(task, target);
    }

    private static string Resolve(string? own, string? inherited, string taskName, string side)
    {
        var value = string.IsNullOrWhiteSpace(own) ? inherited : own;
        if (string.IsNullOrWhiteSpace(value))
            throw new ConfigValidationException(
                $"No {side} connection for this table mapping: it doesn't set one, and replication " +
                $"'{taskName}' has no {side} endpoint connection for it to inherit.");
        return value;
    }
}
