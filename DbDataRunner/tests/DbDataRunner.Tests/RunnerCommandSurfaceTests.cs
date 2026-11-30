using System.Runtime.CompilerServices;
using DbDataKit.Cli;
using DbDataRunner.Server;

namespace DbDataRunner.Tests;

/// <summary>
/// Every verb of <c>dbdatarunner</c> has a summary, a usage, a schema and a trait, and what its commands would offer to an agent is a file, <c>golden/mcp-tools.txt</c>, that changes only when a verb does.
/// The Runner serves no MCP of its own: the file lists every command the rule of <c>ui mcp --ask</c> (<see cref="McpServer.Offered"/>) offers with no command of the Runner's kept out, the verbs that
/// change something included, each with its traits, so a new verb, or a verb whose traits change, is a line in the review of the change. <c>DBDATAKIT_UPDATE_GOLDEN=true</c> writes the file again.
/// </summary>
public sealed class RunnerCommandSurfaceTests
{
    private const string Product = "dbdatarunner";

    private static string GoldenFile([CallerFilePath] string source = "") => Path.Combine(Path.GetDirectoryName(source)!, "golden", "mcp-tools.txt");

    private static McpOptions Offered => new(new HashSet<string>(StringComparer.Ordinal), AllowWrites: true);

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
    public void What_the_runner_offers_to_an_agent_is_the_golden_and_changes_only_when_a_verb_does()
    {
        var offered = CommandSurface.Golden(RunnerCli.Router(), Offered);
        if (string.Equals(Environment.GetEnvironmentVariable("DBDATAKIT_UPDATE_GOLDEN"), "true", StringComparison.OrdinalIgnoreCase))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(GoldenFile())!);
            File.WriteAllText(GoldenFile(), offered);
        }
        Assert.True(File.Exists(GoldenFile()), $"{GoldenFile()} is missing: run the test with DBDATAKIT_UPDATE_GOLDEN=true once.");
        Assert.Equal(File.ReadAllText(GoldenFile()).ReplaceLineEndings("\n"), offered);

        // the server's own process, its pairing and the one-word `pair` stay with the person on the machine
        var tools = offered.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.Split("  ")[0]).ToList();
        Assert.DoesNotContain("server_run", tools);
        Assert.DoesNotContain("pair", tools);
        Assert.Contains("runs_list", tools);
    }

    [Fact]
    public void Adding_a_verb_an_agent_may_call_changes_the_golden()
    {
        var before = CommandSurface.Golden(RunnerCli.Router(), Offered);
        var read = CommandSurface.Golden(With(new Verb("show", "Shows a fake thing", EffectClass.OfflineOnly, "", Nothing, DataSchemas.None)), Offered);
        var write = CommandSurface.Golden(With(new Verb("change", "Changes a fake thing", EffectClass.TargetWrites, "", Nothing, DataSchemas.None)), Offered);

        Assert.Equal(before + "fake_show  reads-definitions\n", read);
        Assert.Equal(before + "fake_change  reads-definitions,reads-data,writes-data,changes-structure\n", write);
    }
}
