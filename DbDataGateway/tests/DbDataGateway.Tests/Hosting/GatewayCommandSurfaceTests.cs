using System.Runtime.CompilerServices;
using DbDataKit.Cli;
using DbDataKit.Operations;
using DbDataGateway.Server.Hosting;
using DbDataGateway.Server.Serving;

namespace DbDataGateway.Tests.Hosting;

/// <summary>
/// Every verb of <c>dbdatagateway</c> has a summary, a usage, a schema and a trait, and what its <c>ui mcp</c> offers to an agent is a file, <c>Hosting/Golden/mcp-tools.txt</c>, that changes only when a verb
/// does. The file lists what <c>ui mcp --ask</c> offers, the widest of its settings: the verbs that change something are lines too, each with its traits, so a command that starts offering a write, or a
/// secret, to an agent is a line in the review of the change that adds it. After the commands the file lists the Gateway's operations (<see cref="GatewayOperations"/>), which its <c>mcp</c> module
/// and the console offer to agents. <c>DBDATAKIT_UPDATE_GOLDEN=true</c> writes the file again.
/// </summary>
public sealed class GatewayCommandSurfaceTests
{
    private const string Product = "dbdatagateway";

    private static string GoldenFile([CallerFilePath] string source = "") => Path.Combine(Path.GetDirectoryName(source)!, "Golden", "mcp-tools.txt");

    private static McpOptions Offered => new(new HashSet<string>(Cli.NotForAgents, StringComparer.Ordinal), AllowWrites: true);

    // the operations' names, traits and roles: nothing here runs them, so they need no services
    private static IReadOnlyList<Operation> Operations => new GatewayOperations(null!, null!, null!, () => null, null!, null!).All;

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
    public void What_the_gateway_offers_to_an_agent_is_the_golden_and_changes_only_when_a_verb_does()
    {
        var offered = CommandSurface.Golden(Cli.Router(), Offered) + OperationSurface.Golden(Operations);
        if (string.Equals(Environment.GetEnvironmentVariable("DBDATAKIT_UPDATE_GOLDEN"), "true", StringComparison.OrdinalIgnoreCase))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(GoldenFile())!);
            File.WriteAllText(GoldenFile(), offered);
        }
        Assert.True(File.Exists(GoldenFile()), $"{GoldenFile()} is missing: run the test with DBDATAKIT_UPDATE_GOLDEN=true once.");
        Assert.Equal(File.ReadAllText(GoldenFile()).ReplaceLineEndings("\n"), offered);

        // secrets, rows, trust and pairing are kept out of an agent's hands; the semantic layer's reads are offered
        var tools = offered.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.Split("  ")[0]).ToList();
        Assert.DoesNotContain(tools, t => t.StartsWith("secret_", StringComparison.Ordinal) || t.StartsWith("query_", StringComparison.Ordinal) || t.StartsWith("identity_", StringComparison.Ordinal) || t.StartsWith("apps_", StringComparison.Ordinal));
        Assert.DoesNotContain("server_pair", tools);
        Assert.Contains("semantic_describe", tools);
        Assert.Contains("semantic_model_query", tools);
    }

    [Fact]
    public void The_mcp_module_offers_each_operation_under_the_name_the_golden_lists_for_it()
    {
        // one operation has one name: the module's tool is the operation's tool name, the line of the golden after the commands
        var module = McpTools.Create(new GatewayOperations(null!, null!, null!, () => null, null!, null!), McpTools.Pipeline()).Select(t => t.Name).ToList();
        var golden = File.ReadAllText(GoldenFile()).ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.Split("  ")[0]).ToHashSet(StringComparer.Ordinal);

        Assert.Equal(Operations.Select(o => o.ToolName).Order(StringComparer.Ordinal), module.Order(StringComparer.Ordinal));
        Assert.All(module, name => Assert.Contains(name, golden));
        Assert.Contains("semantic_model_query", module);
        Assert.Contains("entity_row_list", module);
    }

    [Fact]
    public void Every_operation_of_the_gateway_passes_the_audit_and_the_reads_of_data_say_so()
    {
        Assert.Empty(OperationSurface.Audit(Product, Operations));
        Assert.Empty(OperationSurface.RoleStoring(Operations));
        // the agent data rules act on the operations that read data: the query and the rows do, the lists and descriptions do not
        Assert.Equal(["semantic-model query", "semantic-model members", "entity-row list", "entity-row show", "entity-row history", "entity-row write", "entity-draft show", "entity-draft discard", "entity-draft submit", "change-request show"],
            Operations.Where(o => o.Traits.HasFlag(Traits.ReadsData)).Select(o => o.Name));
        Assert.Equal(("viewer", "author", "viewer"), (Find("semantic-model query").Role, Find("entity-row write").Role, Find("dashboard draft").Role));

        static Operation Find(string name) => Operations.Single(o => o.Name == name);
    }

    [Fact]
    public void The_semantic_verbs_that_answer_with_data_read_data_so_refusing_data_leaves_them_out()
    {
        var refusing = CommandSurface.Golden(Cli.Router(), Offered with { RefuseData = true });
        var tools = refusing.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.Split("  ")[0]).ToList();
        Assert.DoesNotContain("semantic_query", tools);
        Assert.DoesNotContain("semantic_members", tools);
        Assert.Contains("semantic_describe", tools);
        Assert.Contains("semantic_explain", tools);
    }

    [Fact]
    public void Adding_a_verb_an_agent_may_call_changes_the_golden()
    {
        var before = CommandSurface.Golden(Cli.Router(), Offered);
        var read = CommandSurface.Golden(With(new Verb("show", "Shows a fake thing", EffectClass.OfflineOnly, "", Nothing, DataSchemas.None)), Offered);
        var write = CommandSurface.Golden(With(new Verb("change", "Changes a fake thing", EffectClass.TargetWrites, "", Nothing, DataSchemas.None)), Offered);

        Assert.Equal(before + "fake_show  reads-definitions\n", read);
        Assert.Equal(before + "fake_change  reads-definitions,reads-data,writes-data,changes-structure\n", write);
    }
}
