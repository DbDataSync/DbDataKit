using System.Text.Json.Nodes;
using DbDataKit.Cli;
using DbDataStore.Server;

namespace DbDataStore.Tests;

/// <summary><c>dbdatastore project sample</c> on a folder of Store models: each entity's rows, from its table file or generated, the same for one seed, as the JSON document the Workspace reads.</summary>
public sealed class StoreSampleCommandTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("dbdatastore-sample-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private void Write(string path, string text)
    {
        var full = Path.Combine(_root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text.ReplaceLineEndings("\n") + "\n");
    }

    private async Task<(int Exit, JsonNode Document)> Sample(params string[] options)
    {
        var (output, error) = (new StringWriter(), new StringWriter());
        var exit = await StoreCli.RunAsync(["project", "sample", "--project", _root, "--format", "json", .. options], output, error);
        return (exit, JsonNode.Parse(output.ToString())!);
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
              joined: {type: DATE}
        """;

    [Fact]
    public async Task Each_entity_gets_its_rows_and_the_same_seed_gives_the_same_rows()
    {
        Write("models/mdm.yaml", Model);
        Write("samples/mdm/territory.yaml", "columns: [code, name]\nrows:\n  - [EU, Europe]\n  - [NA, North America]");

        var (exit, first) = await Sample("--seed", "7", "--scale", "12", "--limit", "5");
        var (_, again) = await Sample("--seed", "7", "--scale", "12", "--limit", "5");

        Assert.Equal(CliExit.Ok, exit);
        var entities = first["data"]!["entities"]!.AsArray();
        Assert.Equal(["mdm.territory", "mdm.customer"], entities.Select(e => (string)e!["table"]!));
        Assert.Equal("samples/mdm/territory.yaml", (string)entities[0]!["file"]!);
        Assert.Equal("[[\"EU\",\"Europe\"],[\"NA\",\"North America\"]]", entities[0]!["rows"]!.ToJsonString());
        Assert.Null(entities[1]!["file"]);
        Assert.Equal(12, (int)entities[1]!["count"]!);
        Assert.Equal(5, entities[1]!["rows"]!.AsArray().Count);
        Assert.Equal(["INTEGER", "VARCHAR", "DATE"], entities[1]!["columns"]!.AsArray().Select(c => (string)c!["type"]!));
        Assert.Equal(entities.ToJsonString(), again["data"]!["entities"]!.ToJsonString());
    }

    [Fact]
    public async Task A_sample_file_that_does_not_load_fails_naming_the_file()
    {
        Write("models/mdm.yaml", Model);
        Write("samples/mdm/territory.yaml", "columns: [code, name]\nrows:\n  - [EU]");

        var (exit, document) = await Sample();

        Assert.Equal(CliExit.Failure, exit);
        Assert.Contains("samples/mdm/territory.yaml", document["errors"]!.ToJsonString());
        Assert.Empty(document["data"]!["entities"]!.AsArray());
    }

    [Fact]
    public async Task A_model_that_does_not_load_is_named_and_gets_no_rows()
    {
        Write("models/mdm.yaml", Model);
        Write("models/broken.yaml", "schemaVersion: 2\nname: broken\nentities: [");

        var (exit, document) = await Sample("--scale", "3");

        Assert.Equal(CliExit.Ok, exit);
        Assert.Equal(["mdm.territory", "mdm.customer"], document["data"]!["entities"]!.AsArray().Select(e => (string)e!["table"]!));
        Assert.StartsWith("models/broken.yaml does not load as a model", (string)document["messages"]![0]!);
    }

    [Fact]
    public async Task A_folder_with_no_models_and_a_scale_out_of_range_are_refused()
    {
        Assert.Equal(CliExit.Failure, (await Sample()).Exit);
        Write("models/mdm.yaml", Model);
        var (output, error) = (new StringWriter(), new StringWriter());
        Assert.Equal(CliExit.Usage, await StoreCli.RunAsync(["project", "sample", "--project", _root, "--scale", "0"], output, error));
    }
}
