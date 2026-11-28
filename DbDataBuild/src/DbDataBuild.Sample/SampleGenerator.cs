using DbDataBuild.Models;
using DbDataKit.SampleData;
using SharedGenerator = DbDataKit.SampleData.SampleGenerator;

namespace DbDataBuild.Sample;

/// <summary>Sample data could not be made for Build: a type with no generator, a sample query that failed. The message names the column or the file and says what to do.</summary>
public sealed class SampleException : Exception
{
    public SampleException(string message) : base(message) { }
    public SampleException(string message, Exception inner) : base(message, inner) { }
}

/// <summary>
/// Deterministic sample rows for a source table, from its declared columns (DESIGN.md 15.2), made by the shared <see cref="SharedGenerator"/> with the grain as the key. A type it has
/// no values for is refused with Build's way out: rows supplied with `--data`.
/// </summary>
public static class SampleGenerator
{
    /// <summary>Rows of text literals ready for an INSERT: SQL literal strings, one per column, in column order.</summary>
    public static IReadOnlyList<string[]> Rows(DeclaredModel source, int count, int seed)
    {
        try { return SharedGenerator.Rows(SampleShapes.Of(source), count, seed); }
        catch (UnsupportedSampleTypeException ex)
        {
            throw new SampleException($"Sample values cannot be generated for column `{ex.Column}` of type {ex.Type}. Supply the rows yourself with --data <directory> (a CSV file named after the table).", ex);
        }
    }
}
