using DbDataKit.Build.Commands;
using DbDataKit.Build.Commands.Runner;
using DbDataKit.Build.Core;
using DbDataKit.Build.Models;
using static DbDataBuild.Tests.Unit.SchemaConformanceTests;

namespace DbDataBuild.Tests.Unit;

/// <summary>A mapped model that names the replication mapping writing its table takes its name, columns and grain from the mapping; the package records the mapping and the preflight compares the slots' bindings.</summary>
public class ReplicationReferenceTests
{
    private static readonly ReplicationMapping Orders = new("erp-sync/erp/orders", "erp-sync", "erp-sync", "erp", "orders", ["warehouse"], "dbo", "orders",
        [new ColumnDefinition("order_id", "BIGINT", false), new ColumnDefinition("amount", "DECIMAL(18, 2)")], ["order_id"]);

    private sealed class Mappings(params ReplicationMapping[] known) : IReplicationMappings
    {
        public ReplicationLookup Find(string project, string replication, string mapping) =>
            known.FirstOrDefault(m => m.Reference == $"{project}/{replication}/{mapping}") is { } found ? ReplicationLookup.Found(found) : ReplicationLookup.Missing($"The replication `{replication}` of the Sync project `{project}` has no mapping `{mapping}`.");
    }

    private static (DeclaredModel? Model, List<Diagnostic> Diagnostics) Load(string yaml, IReplicationMappings? mappings)
    {
        var diags = new List<Diagnostic>();
        return (DeclaredModelLoader.Load(yaml, "models/dbo/orders.yml", "dbo.orders", diags, replications: mappings), diags);
    }

    [Fact]
    public void A_model_that_names_a_mapping_has_the_mapping_table_as_its_name_columns_and_grain()
    {
        var (model, diags) = Load("replication: erp-sync/erp/orders\nconnections: [sqlserver]\n", new Mappings(Orders));
        Assert.Empty(diags.Select(DiagnosticFormatter.Format));
        Assert.Equal("dbo.orders", model!.Name);
        Assert.Equal([("order_id", "BIGINT", false), ("amount", "DECIMAL(18, 2)", true)], model.Columns.Select(c => (c.Name, c.Type, c.Nullable)));
        Assert.Equal(["order_id"], model.Grain);
        Assert.Equal(["sqlserver"], model.Connections!);
        Assert.Same(Orders, model.Replication);
        Assert.NotNull(Load("kind: mapped\nname: dbo.orders\nreplication: erp-sync/erp/orders\n", new Mappings(Orders)).Model);
    }

    [Theory]
    [InlineData("replication: erp-sync/erp/missing\n", "DDB-106", "has no mapping `missing`")]
    [InlineData("replication: erp-sync/erp\n", "DDB-106", "<sync project>/<replication>/<mapping>")]
    [InlineData("replication: erp-sync/erp/orders\ncolumns:\n  - {name: a, type: INT}\n", "DDB-104", "columns")]
    [InlineData("replication: erp-sync/erp/orders\ngrain: [order_id]\n", "DDB-104", "grain")]
    [InlineData("name: dbo.other\nreplication: erp-sync/erp/orders\n", "DDB-107", "dbo.orders")]
    [InlineData("kind: full\nreplication: erp-sync/erp/orders\n", "DDB-106", "`kind: mapped`")]
    public void A_reference_that_cannot_be_read_is_an_error_in_the_model_file(string yaml, string code, string says)
    {
        var (model, diags) = Load(yaml, new Mappings(Orders));
        Assert.Null(model);
        var found = Assert.Single(diags, d => d.Code == code);
        Assert.Equal("models/dbo/orders.yml", found.Location.File);
        Assert.Contains(says, DiagnosticFormatter.Format(found), StringComparison.Ordinal);
    }

    [Fact]
    public void A_path_that_names_another_table_than_the_mapping_writes_is_an_error()
    {
        var diags = new List<Diagnostic>();
        Assert.Null(DeclaredModelLoader.Load("replication: erp-sync/erp/orders\n", "models/staging/orders.yml", "staging.orders", diags, replications: new Mappings(Orders)));
        Assert.Contains(diags, d => d.Code == "DDB-107" && d.Found.Contains("dbo.orders", StringComparison.Ordinal));
    }

    [Fact]
    public void Outside_a_workspace_and_with_no_record_a_reference_says_where_it_is_resolved()
    {
        var (model, diags) = Load("replication: erp-sync/erp/orders\n", null);
        Assert.Null(model);
        Assert.Contains(diags, d => d.Code == "DDB-106" && d.Found.Contains("the Sync project `erp-sync`", StringComparison.Ordinal));
    }

    [Fact]
    public void The_schema_takes_a_reference_in_place_of_name_and_columns_and_refuses_both()
    {
        Assert.True(SchemaAccepts(LoadSchema("declared-model"), "replication: erp-sync/erp/orders\nconnections: [sqlserver]\n"));
        Assert.True(SchemaAccepts(LoadSchema("model"), "replication: erp-sync/erp/orders\n"));
        Assert.False(SchemaAccepts(LoadSchema("declared-model"), "replication: erp-sync/erp/orders\ncolumns:\n  - {name: a, type: INT}\n"));
        Assert.False(SchemaAccepts(LoadSchema("declared-model"), "replication: erp-sync/erp\n"));
    }

    [Fact]
    public void The_record_the_package_carries_reads_back_and_a_project_loads_its_models_from_it()
    {
        var text = RecordedReplications.Write([Orders, Orders]);
        GoldenFile.Assert("replications/replications.json", text);          // the format's example (docs/formats.json)
        Assert.Equal(text, RecordedReplications.Write(RecordedReplications.Parse(text).Mappings));
        Assert.Equal(Orders.Columns, Assert.Single(RecordedReplications.Parse(text).Mappings).Columns);
        Assert.Throws<InvalidDataException>(() => RecordedReplications.Parse("{\"schema\": \"build-replications/9\"}"));

        var dir = TestSupport.NewProjectDir();
        Directory.CreateDirectory(Path.Combine(dir, "models", "dbo"));
        TestFiles.WriteAllText(Path.Combine(dir, "models/dbo/orders.yml"), "replication: erp-sync/erp/orders\n");
        // no resolver and no record: the check says to publish from the Workspace
        Assert.Contains(ProjectValidator.Validate(dir).Diagnostics, d => d.Code == "DDB-106" && d.Location.File == "models/dbo/orders.yml");

        Directory.CreateDirectory(Path.Combine(dir, "rendered"));
        TestFiles.WriteAllText(Path.Combine(dir, RecordedReplications.Path), text);
        var result = ProjectValidator.Validate(dir);
        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == Severity.Error);
        Assert.Equal(Orders.Reference, Assert.Single(result.MappedModels).Replication!.Reference);
        Assert.Equal(text, PackageSources.Replications(dir));

        // a record of another format fails the model that refers to it, naming the file
        TestFiles.WriteAllText(Path.Combine(dir, RecordedReplications.Path), "{\"schema\": \"build-replications/9\", \"references\": []}");
        Assert.Contains(ProjectValidator.Validate(dir).Diagnostics, d => d.Code == "DDB-106" && d.Found.Contains(RecordedReplications.Path, StringComparison.Ordinal));

        // in a scope (the Workspace's), the resolver answers and the record is not read
        using (ReplicationReferences.Use(new Mappings(Orders)))
            Assert.DoesNotContain(ProjectValidator.Validate(dir).Diagnostics, d => d.Severity == Severity.Error);
    }

    [Fact]
    public async Task The_preflight_warns_naming_both_slots_when_the_channel_binds_them_to_different_connections()
    {
        var read = new BuildPreflight.ReplicationRead("dbo.orders", "erp-sync/erp/orders", "erp-sync", ["warehouse"], "sqlserver");
        Task<string?> Bindings(string package, string slot, CancellationToken _, Dictionary<(string, string), string> bound) => Task.FromResult<string?>(bound.GetValueOrDefault((package, slot)));

        var apart = new Dictionary<(string, string), string> { [("sales-dw", "sqlserver")] = "dw-test", [("erp-sync", "warehouse")] = "dw-prod" };
        var warning = Assert.Single(await BuildPreflight.ReplicationFindingsAsync([read], "sales-dw", (p, s, ct) => Bindings(p, s, ct, apart), CancellationToken.None));
        Assert.Equal(DbDataKit.Runner.Preflight.Warning, warning.Severity);
        Assert.Contains("`sales-dw`'s slot `sqlserver` is bound to `dw-test`", warning.Message, StringComparison.Ordinal);
        Assert.Contains("`erp-sync`'s slot `warehouse` to `dw-prod`", warning.Message, StringComparison.Ordinal);

        var together = new Dictionary<(string, string), string> { [("sales-dw", "sqlserver")] = "dw", [("erp-sync", "warehouse")] = "dw" };
        Assert.Equal(DbDataKit.Runner.Preflight.Info, Assert.Single(await BuildPreflight.ReplicationFindingsAsync([read], "sales-dw", (p, s, ct) => Bindings(p, s, ct, together), CancellationToken.None)).Severity);

        var unbound = new Dictionary<(string, string), string> { [("sales-dw", "sqlserver")] = "dw" };
        var said = Assert.Single(await BuildPreflight.ReplicationFindingsAsync([read], "sales-dw", (p, s, ct) => Bindings(p, s, ct, unbound), CancellationToken.None));
        Assert.Equal(DbDataKit.Runner.Preflight.Warning, said.Severity);
        Assert.Contains("binds no connection to its slot `warehouse`", said.Message, StringComparison.Ordinal);
    }
}
