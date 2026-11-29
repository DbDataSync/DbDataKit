namespace DbDataKit.SampleData;

/// <summary>A column of a table that sample data is made for: its name, its DuckDB type and whether it takes NULL.</summary>
public sealed record ColumnShape(string Name, string Type, bool Nullable = true);

/// <summary>
/// A table that sample data is made for, as the project that owns it declares it: the name (<c>schema.table</c>, or a bare table in <c>main</c>),
/// the columns in order and the key columns (empty when it has none). A product maps its own model of a table to this shape.
/// </summary>
public sealed record TableShape(string Name, IReadOnlyList<ColumnShape> Columns, IReadOnlyList<string> Key);
