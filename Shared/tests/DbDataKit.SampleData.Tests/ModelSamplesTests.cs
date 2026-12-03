namespace DbDataKit.SampleData.Tests;

/// <summary>
/// Sample rows of a folder of Store models (<see cref="ModelSamples"/>): each entity is the table <c>model.entity</c>, a table file fills its table,
/// the generator fills the rest, and the same seed gives the same rows.
/// </summary>
public sealed class ModelSamplesTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("dbdk-model-samples-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private void Write(string path, string text)
    {
        var full = Path.Combine(_root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text.ReplaceLineEndings("\n") + "\n");
    }

    private const string Model = """
        schemaVersion: 2
        name: mdm
        storage: {connection: mdm}
        approval: {changes: none}
        entities:
          territory:
            key: [code]
            attributes:
              code: {type: VARCHAR(10), required: true}
              name: {type: VARCHAR(100), required: true}
          customer:
            key: [id]
            attributes:
              id: {type: INT, required: true}
              name: {type: VARCHAR(100)}
              active: {type: BOOLEAN}
        """;

    [Fact]
    public void Each_entity_is_sampled_from_its_table_file_or_generated_the_same_for_one_seed()
    {
        Write("models/mdm.yaml", Model);
        Write("samples/mdm/territory.yaml", "columns: [code, name]\nrows:\n  - [EU, Europe]\n  - [NA, North America]");

        var first = ModelSamples.Run(_root, seed: 7, scale: 20, limit: 50);
        var again = ModelSamples.Run(_root, seed: 7, scale: 20, limit: 50);
        var other = ModelSamples.Run(_root, seed: 8, scale: 20, limit: 50);

        Assert.True(first.Ok, first.Error);
        Assert.Equal(["mdm.territory", "mdm.customer"], first.Entities.Select(e => e.Table));
        var territory = first.Entities[0];
        Assert.Equal("samples/mdm/territory.yaml", territory.File);
        Assert.Equal(2, territory.Rows);
        Assert.Equal(["EU", "NA"], territory.FirstRows.Select(r => (string)r[0]!));
        var customer = first.Entities[1];
        Assert.Null(customer.File);
        Assert.Equal(20, customer.Rows);
        Assert.Equal(["INTEGER", "VARCHAR", "BOOLEAN"], customer.Columns.Select(c => c.Type));
        Assert.Equal(Lines(customer), Lines(again.Entities[1]));
        Assert.NotEqual(Lines(customer), Lines(other.Entities[1]));
    }

    [Fact]
    public void A_sample_file_that_does_not_load_stops_the_run_naming_the_file()
    {
        Write("models/mdm.yaml", Model);
        Write("samples/mdm/territory.yaml", "columns: [code, name]\nrows:\n  - [EU]");

        var result = ModelSamples.Run(_root, seed: 1, scale: 5, limit: 10);

        Assert.False(result.Ok);
        Assert.Contains("samples/mdm/territory.yaml", result.Error);
        Assert.Empty(result.Entities);
    }

    [Fact]
    public void A_value_is_written_as_the_text_a_grid_reads()
    {
        Assert.Equal("true", ModelSamples.Text(true));
        Assert.Equal("12.5", ModelSamples.Text(12.5m));
        Assert.Equal("2026-12-03", ModelSamples.Text(new DateTime(2026, 12, 3)));
        Assert.Equal("2026-12-03T10:30:00", ModelSamples.Text(new DateTime(2026, 12, 3, 10, 30, 0)));
        Assert.Equal("0AFF", ModelSamples.Text(new byte[] { 10, 255 }));
    }

    private static List<string> Lines(EntitySample sample) => sample.FirstRows.Select(r => string.Join("|", r)).ToList();
}
