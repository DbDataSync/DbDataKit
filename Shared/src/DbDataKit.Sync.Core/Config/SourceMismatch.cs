namespace DbDataKit.Sync.Core.Config;

/// <summary>
/// The values of <see cref="TableMappingConfig.OnMismatch"/>, and what a source's table lacks of a mapping's columns. A run and the preflight decide the same way with it: a source does not
/// match when its table is not there or lacks a mapped column that has no default; a column with a default is filled for a source that lacks it. Columns that come through a relationship are on
/// another table and are not looked at.
/// Design: DbDataSync/docs/replication-concepts.md#a-source-that-does-not-match
/// </summary>
public static class SourceMismatch
{
    /// <summary>The run stops, naming the source and what it lacks. The default.</summary>
    public const string Fail = "fail";

    /// <summary>The source is left out with a warning; the other sources go on.</summary>
    public const string Skip = "skip";

    public static IReadOnlyList<string> All { get; } = [Fail, Skip];

    public static bool Skips(TableMappingConfig mapping) => string.Equals(mapping.OnMismatch, Skip, StringComparison.Ordinal);

    /// <summary>Refuses an <c>onMismatch</c> that is not one of <see cref="All"/>: a run or a preflight of a file written by hand must not read it as <see cref="Fail"/> in silence.</summary>
    public static void ValidateValue(TableMappingConfig mapping)
    {
        if (mapping.OnMismatch is { } value && !All.Contains(value, StringComparer.Ordinal))
            throw new ConfigValidationException($"Table mapping '{mapping.Name}' has onMismatch '{value}'; it is {string.Join(" or ", All)}.");
    }

    /// <summary>
    /// What a source's table lacks of <paramref name="mapping"/>'s columns. <paramref name="sourceColumns"/> are the table's column names as the catalog gives them: none means the table is not there
    /// (no engine has a table without columns), or that the login cannot see it.
    /// </summary>
    public static SourceShape Compare(TableMappingConfig mapping, IEnumerable<string> sourceColumns)
    {
        var present = new HashSet<string>(sourceColumns, StringComparer.OrdinalIgnoreCase);
        if (present.Count == 0)
            return new SourceShape(true, [], []);

        var lacking = new List<string>();
        var filled = new List<ColumnMapping>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var column in mapping.ColumnMappings.Where(c => string.IsNullOrEmpty(c.Relationship) && c.SourceColumn.Length > 0))
        {
            if (present.Contains(column.SourceColumn) || !seen.Add(column.SourceColumn))
                continue;
            if (column.HasDefault)
                filled.Add(column);
            else
                lacking.Add(column.SourceColumn);
        }

        return new SourceShape(false, lacking, filled);
    }
}

/// <summary>What one source's table lacks of a mapping: its table altogether, the mapped columns with no default, and the mappings whose default fills a column.</summary>
public sealed record SourceShape(bool TableMissing, IReadOnlyList<string> Lacking, IReadOnlyList<ColumnMapping> Filled)
{
    public bool Matches => !TableMissing && Lacking.Count == 0;

    /// <summary>Why the source does not match, naming the table and the columns, as a sentence's tail: "pos.orders_w lacks the column 'amount'".</summary>
    public string Why(string table) =>
        TableMissing
            ? $"the table {table} is not there, or the login cannot see it"
            : $"{table} lacks the {(Lacking.Count == 1 ? "column" : "columns")} {string.Join(", ", Lacking.Select(c => $"'{c}'"))}";

    /// <summary>The values that fill the columns the source lacks, as text: "'region' with 'none', 'note' with NULL".</summary>
    public string Filling => string.Join(", ", Filled.Select(c => $"'{c.SourceColumn}' with {(c.DefaultNull ? "NULL" : $"'{c.Default}'")}"));
}
