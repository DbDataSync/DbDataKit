namespace DbDataKit.SampleData;

/// <summary>Sample data could not be made: a query failed, returned other columns than its table, or the queries read each other in a cycle. The message names the file.</summary>
public class SampleDataException : Exception
{
    public SampleDataException(string message) : base(message) { }
    public SampleDataException(string message, Exception inner) : base(message, inner) { }
}

/// <summary>The generator has no values for a column's type. The caller says how its users supply the rows instead.</summary>
public sealed class UnsupportedSampleTypeException(string table, string column, string type)
    : SampleDataException($"Sample values cannot be generated for column `{column}` of type {type} in `{table}`.")
{
    public string Table { get; } = table;
    public string Column { get; } = column;
    public string Type { get; } = type;
}
