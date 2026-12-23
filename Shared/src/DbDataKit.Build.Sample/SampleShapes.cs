using DbDataKit.Build.Models;
using DbDataKit.SampleData;

namespace DbDataKit.Build.Sample;

/// <summary>
/// Build's declared models as the shared library's table shapes (the declared columns, and the grain as the key), and the two refusals Build words
/// itself: a sample query for a table that is no mapped model, and a column type the generator has no values for.
/// </summary>
public static class SampleShapes
{
    public static TableShape Of(DeclaredModel model) => new(model.Name, model.Columns.Select(c => new ColumnShape(c.Name, c.Type, c.Nullable)).ToList(), model.Grain);

    public static IReadOnlyList<TableShape> Of(IReadOnlyList<DeclaredModel> models) => models.Select(Of).ToList();

    /// <summary>Refuses a sample query or table file for a table that is no mapped model, naming the model file Build would need, before the shared runner's plainer refusal.</summary>
    public static void CheckQueries(IReadOnlyList<DeclaredModel> sources, TableQuerySet queries)
    {
        foreach (var q in queries.Queries.Where(q => !sources.Any(d => string.Equals(d.Name, q.Name, StringComparison.OrdinalIgnoreCase))))
            throw new SampleDataException($"{q.File} is a sample for `{q.Name}`, which is not a mapped model of the project (there is no models/{q.Name.Replace('.', '/')}.yml with kind: mapped).");
        foreach (var t in queries.Tables.Where(t => !sources.Any(d => string.Equals(d.Name, t.Name, StringComparison.OrdinalIgnoreCase))))
            throw new SampleDataException($"{t.File} is a sample for `{t.Name}`, which is not a mapped model of the project (there is no models/{t.Name.Replace('.', '/')}.yml with kind: mapped).");
    }

    /// <summary>
    /// Deterministic sample rows for a source table from its declared columns (DESIGN.md 15.2), as SQL literal strings, one per column, in column order.
    /// A type the generator has no values for is refused with Build's way out: rows supplied with `--data`.
    /// </summary>
    public static IReadOnlyList<string[]> GeneratedRows(DeclaredModel source, int count, int seed)
    {
        try { return SampleGenerator.Rows(Of(source), count, seed); }
        catch (UnsupportedSampleTypeException ex)
        {
            throw new SampleDataException($"Sample values cannot be generated for column `{ex.Column}` of type {ex.Type}. Supply the rows yourself with --data <directory> (a CSV file named after the table).", ex);
        }
    }
}
