using System.Text.Json.Nodes;
using DbDataKit.Semantic.Abstractions;
using DbDataKit.Semantic;
using Xunit;

namespace DbDataKit.Semantic.Tests;

/// <summary>
/// The table document of an ad hoc table: typed `columns` and rows as lists, the block of the table file. Its values are cast to the column types
/// by the engine with no database, and a document in the shape from before the block is refused by name.
/// </summary>
public class AdHocTableTests
{
    private static readonly string Root = Path.Combine(AppContext.BaseDirectory, "conformance");

    private static Catalog NewCatalog() => Catalog.Load(Path.Combine(Root, "catalog", "catalog.yaml"));

    private static JsonObject Doc(string json) => JsonNode.Parse(json)!.AsObject();

    private static (QisEngine Engine, IDisposable Executor) NewEngine()
    {
        var cat = NewCatalog();
        var executor = new DuckDbStandInExecutor(File.ReadAllText(Path.Combine(Root, "data", "seed.sql")));
        return (new QisEngine(cat, executor, new Validator(cat), 3), executor);
    }

    private const string Territories = """
        {"spec_version": "0.3", "kind": "table", "name": "adhoc.territories",
         "columns": [{"name": "territory", "type": "string", "key": true}, {"name": "region_code", "type": "string"},
                     {"name": "since", "type": "date"}, {"name": "reps", "type": "integer"}, {"name": "share", "type": "number"},
                     {"name": "active", "type": "boolean"}],
         "rows": [["Pacific", "WST-01", "2025-07-01", 3, 0.7, true],
                  ["Atlantic", "null", null, "4", 0.1, false],
                  ["Mountain", "", "2025-08-01", null, 1, null]],
         "provenance": {"spec": "extraction", "file": "territories.xlsx"}}
        """;

    [Fact]
    public void TheRowsAreCastToTheTypesOfTheirColumns()
    {
        var registry = new TableRegistry(NewCatalog(), _ => []);
        Assert.Empty(registry.RegisterTable(Doc(Territories), out var table));

        var rows = table!.Rows;
        Assert.Equal(["Pacific", "Atlantic", "Mountain"], rows.Select(r => r["territory"]));
        Assert.Equal("2025-07-01", rows[0]["since"]);
        Assert.Equal(3L, rows[0]["reps"]);
        Assert.Equal(4L, rows[1]["reps"]);
        Assert.Equal(0.1m, rows[1]["share"]);
        Assert.Equal(true, rows[0]["active"]);
        // the quoted text "null" is the string and an empty string is text; a JSON null is NULL
        Assert.Equal("null", rows[1]["region_code"]);
        Assert.Equal("", rows[2]["region_code"]);
        Assert.Null(rows[1]["since"]);
        Assert.Null(rows[2]["reps"]);
    }

    [Fact]
    public void TheDescriptorComesFromTheColumnsWithAProfileOfEach()
    {
        var registry = new TableRegistry(NewCatalog(), _ => []);
        Assert.Empty(registry.RegisterTable(Doc(Territories), out var table));

        var d = table!.Descriptor;
        Assert.Equal("1.0", d["descriptor_version"]!.GetValue<string>());
        Assert.Equal("territories", d["name"]!.GetValue<string>());
        Assert.Equal(3, d["x_row_count"]!.GetValue<int>());
        Assert.Equal("territories.xlsx", d["x_provenance"]!["file"]!.GetValue<string>());
        var fields = d["schema"]!["fields"]!.AsArray();
        Assert.Equal(["string", "string", "date", "integer", "number", "boolean"], fields.Select(f => f!["type"]!.GetValue<string>()));
        Assert.Equal(["territory"], d["schema"]!["primaryKey"]!.AsArray().Select(k => k!.GetValue<string>()));
        var since = fields[2]!["x_profile"]!;
        Assert.Equal(1, since["nulls"]!.GetValue<int>());
        Assert.Equal(2, since["distinct"]!.GetValue<int>());
        Assert.Equal(["2025-07-01", "2025-08-01"], since["samples"]!.AsArray().Select(s => s!.GetValue<string>()));
    }

    [Fact]
    public void ARegistrationAnswersWithTheTableAndItsDescriptor()
    {
        var (engine, executor) = NewEngine();
        using var _ = executor;
        var result = engine.Run(Doc(Territories));
        Assert.Equal("complete", result.Status);
        Assert.Equal("adhoc.territories@v1", result.ResultSets![0].Id);
        Assert.Equal(3, result.ResultSets[0].Descriptor["x_row_count"]!.GetValue<int>());
    }

    [Theory]
    [InlineData("""[["Pacific", "many"]]""", "$.rows[0]", "Row 0: `many` is not a value of `reps` (integer)")]
    [InlineData("""[["Pacific", 1], ["Atlantic"]]""", "$.rows[1]", "The row has 1 value(s) and `columns` names 2")]
    [InlineData("""[["Pacific", 1], ["Atlantic", 2], ["Pacific", 3]]""", "$.rows[2]", "Rows 0 and 2: the two rows have the same key (territory)")]
    [InlineData("""[["Pacific", 1], [null, 2]]""", "$.rows[1]", "Row 1: `territory` has `nullable: false`")]
    public void ARowThatDoesNotFitItsColumnsIsRefusedAtItsIndex(string rows, string path, string message)
    {
        var doc = Doc($$"""
            {"spec_version": "0.3", "kind": "table", "name": "adhoc.reps",
             "columns": [{"name": "territory", "type": "string", "key": true, "nullable": false}, {"name": "reps", "type": "integer"}],
             "rows": {{rows}}}
            """);
        var (engine, executor) = NewEngine();
        using var _ = executor;
        var result = engine.Run(doc);
        Assert.Equal("failed", result.Status);
        var error = Assert.Single(result.Errors!);
        Assert.Equal("table_rows_invalid", error.Code);
        Assert.Equal(path, error.Path);
        Assert.Contains(message, error.Message);
    }

    [Fact]
    public void ADatetimeIsHandedOnAsIsoTextAndANumberKeepsItsDigits()
    {
        var registry = new TableRegistry(NewCatalog(), _ => []);
        Assert.Empty(registry.RegisterTable(Doc("""
            {"spec_version": "0.3", "kind": "table", "name": "adhoc.readings",
             "columns": [{"name": "at", "type": "datetime"}, {"name": "value", "type": "number"}],
             "rows": [["2025-07-01T10:30:00", 1234567890.123456789], ["2025-07-02 08:00:00.25", "-1.5e2"], ["2025-07-03", 0]]}
            """), out var table));

        Assert.Equal(["2025-07-01 10:30:00", "2025-07-02 08:00:00.25", "2025-07-03 00:00:00"], table!.Rows.Select(r => r["at"]));
        Assert.Equal([1234567890.123456789m, -150m, 0m], table.Rows.Select(r => r["value"]));
    }

    [Theory]
    [InlineData("boolean", "\"yes\"", "`yes` is not a value of `v` (boolean)")]
    [InlineData("date", "\"2025-13-01\"", "`2025-13-01` is not a value of `v` (date)")]
    [InlineData("datetime", "\"soon\"", "`soon` is not a value of `v` (datetime)")]
    [InlineData("number", "\"1,5\"", "`1,5` is not a value of `v` (number)")]
    [InlineData("integer", "1.5", "`1.5` is not a value of `v` (integer)")]
    public void AValueThatIsNotOfItsColumnsTypeIsRefused(string type, string value, string message)
    {
        var registry = new TableRegistry(NewCatalog(), _ => []);
        var errors = registry.RegisterTable(Doc($$"""
            {"spec_version": "0.3", "kind": "table", "name": "adhoc.values",
             "columns": [{"name": "v", "type": "{{type}}"}], "rows": [[{{value}}]]}
            """), out _);
        var error = Assert.Single(errors);
        Assert.Equal("$.rows[0]", error.Path);
        Assert.Contains(message, error.Message);
    }

    [Fact]
    public void TwoKeysWrittenDifferentlyAreTheSameKeyWhenTheirValuesAre()
    {
        var registry = new TableRegistry(NewCatalog(), _ => []);
        var errors = registry.RegisterTable(Doc("""
            {"spec_version": "0.3", "kind": "table", "name": "adhoc.ids",
             "columns": [{"name": "id", "type": "integer", "key": true}], "rows": [[1], ["01"]]}
            """), out _);
        Assert.Contains("Rows 0 and 1: the two rows have the same key (id)", Assert.Single(errors).Message);
    }

    [Fact]
    public void AColumnTypeThatIsNotADescriptorTypeIsRefusedByTheSchema()
    {
        var (engine, executor) = NewEngine();
        using var _ = executor;
        var result = engine.Run(Doc("""
            {"spec_version": "0.3", "kind": "table", "name": "adhoc.prices",
             "columns": [{"name": "price", "type": "DECIMAL(10,2)"}], "rows": [[1.5]]}
            """));
        Assert.Equal("failed", result.Status);
        Assert.Contains(result.Errors!, e => e.Code == "schema_invalid");
    }

    private const string OldShape = """
        {"spec_version": "0.3", "kind": "table", "name": "adhoc.user_territories",
         "descriptor": {"descriptor_version": "1.0", "name": "user_territories",
                        "schema": {"fields": [{"name": "territory", "type": "string"}]}},
         "rows": [{"territory": "Pacific"}]}
        """;

    [Fact]
    public void ADocumentInTheOldShapeIsRefusedNamingTheTable()
    {
        var (engine, executor) = NewEngine();
        using var _ = executor;
        var result = engine.Run(Doc(OldShape));
        Assert.Equal("failed", result.Status);
        var error = Assert.Single(result.Errors!);
        Assert.Equal("table_old_shape", error.Code);
        Assert.Contains("`adhoc.user_territories`", error.Message);
        Assert.Contains("`columns`", error.Message);
    }

    [Fact]
    public void RowsWrittenAsObjectsAreTheOldShapeToo()
    {
        var (engine, executor) = NewEngine();
        using var _ = executor;
        var result = engine.Run(Doc("""
            {"spec_version": "0.3", "kind": "table", "name": "adhoc.t",
             "columns": [{"name": "territory", "type": "string"}], "rows": [{"territory": "Pacific"}]}
            """));
        Assert.Equal("table_old_shape", Assert.Single(result.Errors!).Code);
        Assert.Equal("$.rows", result.Errors![0].Path);
    }

    [Fact]
    public void AReplayedRunRecordWithAnOldShapedTableIsRefusedNamingTheFile()
    {
        var dir = Path.Combine(Path.GetTempPath(), "adhoc-replay-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var file = Path.Combine(dir, "run.json");
            var record = new JsonObject
            {
                ["setup"] = new JsonArray(Doc(OldShape)),
                ["request"] = Doc("""{"spec_version": "0.3", "kind": "query", "query": {"measures": ["orders.net_revenue"], "limit": 10}}"""),
            };
            File.WriteAllText(file, record.ToJsonString());
            var (engine, executor) = NewEngine();
            using var _ = executor;
            var result = engine.Replay(file);
            Assert.Equal("failed", result.Status);
            var error = Assert.Single(result.Errors!);
            Assert.Equal("table_old_shape", error.Code);
            Assert.StartsWith(file + ": ", error.Message);
            Assert.Contains("`adhoc.user_territories`", error.Message);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
