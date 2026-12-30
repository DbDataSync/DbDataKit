using System.Runtime.CompilerServices;
using DbDataKit.Cli;
using DbDataKit.Operations;
using DbDataGateway.Server.Hosting;
using DbDataGateway.Server.Serving;

namespace DbDataGateway.Tests.Hosting;

/// <summary>
/// Every verb of <c>dbdatakit-gateway</c> has a summary, a usage, a schema and a trait, and what the Gateway offers to an agent is a file, <c>Hosting/Golden/mcp-tools.txt</c>, that changes only when an
/// operation does: the Gateway's operations (<see cref="GatewayOperations"/>), which its <c>mcp</c> module and the console offer to agents, each with its traits, so an operation that starts offering a
/// write to an agent is a line in the review of the change that adds it. <c>DBDATAKIT_UPDATE_GOLDEN=true</c> writes the file again.
/// </summary>
public sealed class GatewayCommandSurfaceTests
{
    private const string Product = "dbdatakit-gateway";

    private static string GoldenFile([CallerFilePath] string source = "") => Path.Combine(Path.GetDirectoryName(source)!, "Golden", "mcp-tools.txt");

    // the operations' names, traits and roles: nothing here runs them, so they need no services. The console offers them all; the mcp module offers the Gateway's own, not its administrators'
    private static IReadOnlyList<Operation> Own => new GatewayOperations(null!, null!, null!, () => null, null!, null!).All;

    private static IReadOnlyList<Operation> Administrators => new DbDataGateway.Server.Management.GatewayAdminOperations((_, _, _, _, _, _) => null!).All;

    private static IReadOnlyList<Operation> Outbound => DbDataGateway.Server.Management.GatewayOutbound.Operations(null, () => null).All;

    private static IReadOnlyList<Operation> Publishing => new DbDataGateway.Server.Management.GatewayPublishOperations((_, _, _, _, _) => null!).All;

    private static IReadOnlyList<Operation> Access => new DbDataGateway.Server.Management.GatewayAccessOperations(null!, () => null!).All;

    private static IReadOnlyList<Operation> Export => new DbDataGateway.Server.Management.GatewayExportOperations(null!, () => null!).All;

    private static IReadOnlyList<Operation> Failures => new DbDataKit.Web.FailureOperations(null!).All;

    private static IReadOnlyList<Operation> Operations => [.. Own, .. Administrators, .. Outbound, .. Publishing, .. Access, .. Export, .. Failures];

    private static Task<int> Nothing(string[] args, CliContext context) => Task.FromResult(0);

    private static NounRouter With(params Verb[] verbs) => new(Product, [.. Cli.Router().Nouns, new Noun("fake", "A noun only this test has", verbs)], "0");

    [Fact]
    public void Every_verb_of_the_gateway_has_a_summary_a_usage_a_schema_and_a_trait()
    {
        Assert.Empty(CommandSurface.Audit(Product, () => Cli.Router()));
    }

    [Fact]
    public void A_fake_verb_with_no_schema_fails_naming_the_product_and_the_verb()
    {
        var problems = CommandSurface.Audit(Product, () => With(new Verb("verb", "A verb with no schema", EffectClass.OfflineOnly, "", Nothing)));
        Assert.Equal([$"{Product}: 'fake verb' has no data schema; every verb says what its JSON document holds (DataSchemas.None when it holds nothing)."], problems);
    }

    [Fact]
    public void What_the_gateway_offers_to_an_agent_is_the_golden_and_changes_only_when_an_operation_does()
    {
        var offered = OperationSurface.Golden(Operations);
        if (string.Equals(Environment.GetEnvironmentVariable("DBDATAKIT_UPDATE_GOLDEN"), "true", StringComparison.OrdinalIgnoreCase))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(GoldenFile())!);
            File.WriteAllText(GoldenFile(), offered);
        }
        Assert.True(File.Exists(GoldenFile()), $"{GoldenFile()} is missing: run the test with DBDATAKIT_UPDATE_GOLDEN=true once.");
        Assert.Equal(File.ReadAllText(GoldenFile()).ReplaceLineEndings("\n"), offered);

        // secrets, trust and pairing are kept out of an agent's hands; the semantic layer's reads are offered
        var tools = offered.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.Split("  ")[0]).ToList();
        Assert.DoesNotContain(tools, t => t.StartsWith("secret_", StringComparison.Ordinal) || t.StartsWith("query_", StringComparison.Ordinal) || t.StartsWith("identity_", StringComparison.Ordinal) || t.StartsWith("apps_", StringComparison.Ordinal));
        Assert.DoesNotContain("server_pair", tools);
        Assert.Contains("semantic_model_query", tools);
    }

    [Fact]
    public void The_mcp_module_offers_each_operation_under_the_name_the_golden_lists_for_it()
    {
        // one operation has one name: the module's tool is the operation's tool name, a line of the golden
        var module = McpTools.Create(new GatewayOperations(null!, null!, null!, () => null, null!, null!), McpTools.Pipeline()).Select(t => t.Name).ToList();
        var golden = File.ReadAllText(GoldenFile()).ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.Split("  ")[0]).ToHashSet(StringComparer.Ordinal);

        Assert.Equal(Own.Select(o => o.ToolName).Order(StringComparer.Ordinal), module.Order(StringComparer.Ordinal));
        Assert.DoesNotContain(module, name => name.StartsWith("data_source_", StringComparison.Ordinal));
        Assert.All(module, name => Assert.Contains(name, golden));
        Assert.Contains("semantic_model_query", module);
        Assert.Contains("entity_row_list", module);
    }

    [Fact]
    public void Every_operation_of_the_gateway_passes_the_audit_and_the_reads_of_data_say_so()
    {
        Assert.Empty(OperationSurface.Audit(Product, Operations));
        Assert.Empty(OperationSurface.RoleStoring(Operations));
        // the agent data rules act on the operations that read data: the query and the rows do, the lists and descriptions do not; a failure's detail and a log entry can quote a row
        Assert.Equal(["semantic-model query", "semantic-model members", "entity-row list", "entity-row show", "entity-row history", "entity-row write", "entity-draft show", "entity-draft discard", "entity-draft submit", "change-request show", "access explain", "access explain-any", "access coverage", "failure show", "log search"],
            Operations.Where(o => o.Traits.HasFlag(Traits.ReadsData)).Select(o => o.Name));
        Assert.Equal(("viewer", "author", "viewer"), (Find("semantic-model query").Needs.Single().Role, Find("entity-row write").Needs.Single().Role, Find("dashboard draft").Needs.Single().Role));
        // the data sources are an administrator's, and removing one says it deletes
        Assert.All(Administrators, o => Assert.Equal("admin", o.Needs.Single().Role));
        Assert.True(Find("data-source remove").Traits.HasFlag(Traits.Deletes));
        Assert.Equal(["data-source write", "data-source remove"], Administrators.Where(o => o.Traits.HasFlag(Traits.WritesDefinitions)).Select(o => o.Name));
        // what is published is read by a viewer (the apps, their instances, the lineage) and changed by an administrator; the models' definitions and a data source's schema are an administrator's
        Assert.Equal(["app list", "app show", "app-instance list", "lineage show"], Publishing.Where(o => o.Needs.Single().Role == "viewer").Select(o => o.Name));
        Assert.All(Publishing.Where(o => o.Traits.HasFlag(Traits.WritesDefinitions)), o => Assert.Equal("admin", o.Needs.Single().Role));
        Assert.False(Find("data-source schema").Traits.HasFlag(Traits.ReadsData));

        // a viewer is answered about themselves and the names of what has rules; anything about another person, the rules, coverage, the mask key and the export component are an administrator's
        Assert.Equal(["access rules", "access explain"], Access.Where(o => o.Needs.Single().Role == "viewer").Select(o => o.Name));
        Assert.All(Export, o => Assert.Equal("admin", o.Needs.Single().Role));

        static Operation Find(string name) => Operations.Single(o => o.Name == name);
    }
}
