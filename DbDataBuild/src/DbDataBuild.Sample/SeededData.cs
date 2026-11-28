using DbDataBuild.Models;
using DbDataKit.SampleData;

namespace DbDataBuild.Sample;

/// <summary>
/// The result of running a project's sample queries in an in-memory DuckDB database (the shared <see cref="TableQueryData"/>), kept open so the rows can be read in batches and sent
/// somewhere else (a SQL Server or PostgreSQL source table). The tables are in the order the queries ran, which is the order they can be created and loaded in.
/// </summary>
public sealed class SeededData : IDisposable
{
    private readonly TableQueryData data;

    public IReadOnlyList<SeededTable> Tables { get; }

    private SeededData(TableQueryData data)
    {
        this.data = data;
        Tables = data.Tables.Select(t => new SeededTable(t.Name, t.File, t.Rows)).ToList();
    }

    public static SeededData Run(IReadOnlyList<DeclaredModel> sources, SeedSet seeds, int seed, int? scale)
    {
        SeedRun.CheckSources(sources, seeds);
        try { return new SeededData(TableQueryData.Run(SampleShapes.Of(sources), seeds.ToShared(), seed, scale)); }
        catch (SampleDataException ex) { throw new SampleException(ex.Message, ex); }
    }

    /// <summary>The rows of a table, in a fixed order (every column), as batches of at most <paramref name="rowsPerBatch"/> rows; each row has a value per column, null for NULL.</summary>
    public IEnumerable<IReadOnlyList<object?[]>> Batches(string table, IReadOnlyList<string> columns, int rowsPerBatch) => data.Batches(table, columns, rowsPerBatch);

    public void Dispose() => data.Dispose();
}
