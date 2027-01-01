namespace DbDataKit.Sync.Core.Config;

/// <summary>
/// The sources of a table mapping, each under its name. A mapping may read several sources, such as one database per shop, into one target table. Each source keeps its own
/// connection and its own table name, since each source database may name its table differently; each row the source writes carries the source's name in the mapping's
/// <see cref="TableMappingConfig.SourceColumn"/>, which joins the target's key, and a pass of one source writes, and replaces, only the rows with its name. A mapping of one source
/// with no source column is what it always was.
/// Design: DbDataSync/docs/replication-concepts.md#many-sources-into-one-table
/// </summary>
public static class MappingSources
{
    /// <summary>One source of a mapping: its configured side, where it resolves, and its name.</summary>
    public sealed record Source(SourceTableSpec Spec, SourceTableRef At, string Name);

    /// <summary>The name <paramref name="spec"/> writes into the source column: its own <see cref="SourceTableSpec.Name"/>, else the connection it resolves to.</summary>
    public static string NameOf(ReplicationTaskConfig task, SourceTableSpec spec) =>
        string.IsNullOrWhiteSpace(spec.Name) ? EndpointResolution.ResolveSource(task, spec).ConnectionName : spec.Name;

    /// <summary>Every source of <paramref name="mapping"/>, in the file's order, resolved against the replication's endpoints.</summary>
    public static IReadOnlyList<Source> Of(ReplicationTaskConfig task, TableMappingConfig mapping) =>
        [.. mapping.Sources.Select(s => new Source(s, EndpointResolution.ResolveSource(task, s), NameOf(task, s)))];

    /// <summary>
    /// The source named <paramref name="name"/>, or the first when <paramref name="name"/> is null or empty: what a preview, a trial or a column inference reads when it is
    /// asked about one source of a mapping. An unknown name throws naming the mapping and its sources.
    /// </summary>
    public static Source Pick(ReplicationTaskConfig task, TableMappingConfig mapping, string? name)
    {
        var sources = Of(task, mapping);
        if (sources.Count == 0)
            throw new ConfigValidationException($"Table mapping '{mapping.Name}' has no source.");
        if (string.IsNullOrWhiteSpace(name))
            return sources[0];
        return sources.FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.Ordinal))
            ?? throw new ConfigValidationException($"Table mapping '{mapping.Name}' has no source named '{name}'; its sources are {string.Join(", ", sources.Select(s => $"'{s.Name}'"))}.");
    }

    /// <summary>
    /// The column mappings a pass stages and writes: the mapping's own and, when it declares a source column, that column under its own name (its value is added to every row
    /// read, never read from the source). A mapping with no source column returns its own list.
    /// </summary>
    public static IReadOnlyList<ColumnMapping> Written(TableMappingConfig mapping) =>
        mapping.SourceColumn is { } column
            ? [.. mapping.ColumnMappings, new ColumnMapping { SourceColumn = column.Name, TargetColumn = column.Name, TargetType = column.Type }]
            : mapping.ColumnMappings;

    /// <summary>The target's key as a stated key names it: the source column first, then the mapping's own <see cref="TableMappingConfig.PrimaryKey"/>; empty when neither is stated.</summary>
    public static IReadOnlyList<string> Key(TableMappingConfig mapping) =>
        mapping.SourceColumn is { } column && mapping.PrimaryKey.Count > 0 ? [column.Name, .. mapping.PrimaryKey] : mapping.PrimaryKey;
}
