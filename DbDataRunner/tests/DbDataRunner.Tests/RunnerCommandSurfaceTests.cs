using System.Runtime.CompilerServices;
using DbDataKit.Cli;
using DbDataKit.Operations;
using DbDataKit.Runner.Api;
using DbDataRunner.Server;

namespace DbDataRunner.Tests;

/// <summary>
/// Every verb of <c>dbdatakit-runner</c> has a summary, a usage, a schema and a trait, and what the Runner offers to an agent is a file, <c>golden/mcp-tools.txt</c>, that changes only when an operation
/// does: the Runner's operations (<see cref="RunnerOperations"/>), which the console offers to agents on its MCP endpoint, each with its traits, so a new operation, or one whose traits change, is a
/// line in the review of the change. <c>DBDATAKIT_UPDATE_GOLDEN=true</c> writes the file again.
/// </summary>
public sealed class RunnerCommandSurfaceTests
{
    private const string Product = "dbdatakit-runner";

    private static string GoldenFile([CallerFilePath] string source = "") => Path.Combine(Path.GetDirectoryName(source)!, "golden", "mcp-tools.txt");

    // the operations' names, traits and roles: nothing here runs them, so they need no state
    private static IReadOnlyList<Operation> Operations => new RunnerOperations(null!, null!, () => null!, new RunnerOperationCallers(_ => null!, _ => null!)).All;

    private static Task<int> Nothing(string[] args, CliContext context) => Task.FromResult(0);

    private static NounRouter With(params Verb[] verbs) => new(Product, [.. RunnerCli.Router().Nouns, new Noun("fake", "A noun only this test has", verbs)], "0");

    [Fact]
    public void Every_verb_of_the_runner_has_a_summary_a_usage_a_schema_and_a_trait()
    {
        Assert.Empty(CommandSurface.Audit(Product, () => RunnerCli.Router()));
    }

    [Fact]
    public void A_fake_verb_with_no_schema_fails_naming_the_product_and_the_verb()
    {
        var problems = CommandSurface.Audit(Product, () => With(new Verb("verb", "A verb with no schema", EffectClass.OfflineOnly, "", Nothing)));
        Assert.Equal([$"{Product}: 'fake verb' has no data schema; every verb says what its JSON document holds (DataSchemas.None when it holds nothing)."], problems);
    }

    [Fact]
    public void What_the_runner_offers_to_an_agent_is_the_golden_and_changes_only_when_an_operation_does()
    {
        var offered = OperationSurface.Golden(Operations);
        if (string.Equals(Environment.GetEnvironmentVariable("DBDATAKIT_UPDATE_GOLDEN"), "true", StringComparison.OrdinalIgnoreCase))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(GoldenFile())!);
            File.WriteAllText(GoldenFile(), offered);
        }
        Assert.True(File.Exists(GoldenFile()), $"{GoldenFile()} is missing: run the test with DBDATAKIT_UPDATE_GOLDEN=true once.");
        Assert.Equal(File.ReadAllText(GoldenFile()).ReplaceLineEndings("\n"), offered);

        // the server's own process, its pairing, its secrets and its state stay with the person on the machine
        var tools = offered.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.Split("  ")[0]).ToList();
        Assert.DoesNotContain("server_run", tools);
        Assert.DoesNotContain(tools, t => t.StartsWith("secret_", StringComparison.Ordinal) || t.StartsWith("state_", StringComparison.Ordinal) || t.StartsWith("server_", StringComparison.Ordinal));
        Assert.Contains("package_publish", tools);
        Assert.Contains("task_run", tools);
    }

    [Fact]
    public void Every_operation_of_the_runner_passes_the_audit_and_names_the_role_it_needs()
    {
        Assert.Empty(OperationSurface.Audit(Product, Operations));
        Assert.Empty(OperationSurface.RoleStoring(Operations));
        // reading is a viewer's, starting and stopping work an operator's, publishing an administrator's; what acts on a task names its channel, so a data rule can match it
        Assert.Equal(("admin", "operator", "operator", "viewer"), (Find("package publish").Needs.Single().Role, Find("task run").Needs.Single().Role, Find("run cancel").Needs.Single().Role, Find("run list").Needs.Single().Role));
        Assert.All(Operations.Where(o => o.Name.StartsWith("task ", StringComparison.Ordinal) && o.Name != "task list"), o => Assert.Equal("channel", o.ChannelInput));

        static Operation Find(string name) => Operations.Single(o => o.Name == name);
    }
}
