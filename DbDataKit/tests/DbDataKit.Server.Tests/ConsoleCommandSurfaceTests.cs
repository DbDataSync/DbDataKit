using System.Runtime.CompilerServices;
using DbDataKit.Cli;
using DbDataKit.Server;

namespace DbDataKit.Server.Tests;

/// <summary>
/// Plan 27a AG01 for the console: every verb of its command line has a summary, a usage, a schema and a trait, and the list of what it offers to an agent (the console's operations, which its built-in agent and its MCP endpoint offer alike, as the person) is a file, <c>golden/mcp-tools.txt</c>, that changes only when a verb or an operation does. A verb or an operation
/// added to the console that an agent could call shows up here, in the review of the change that adds it. <c>DBDATAKIT_UPDATE_GOLDEN=true</c> writes the file again.
/// </summary>
public sealed class ConsoleCommandSurfaceTests
{
    private static string GoldenFile([CallerFilePath] string source = "") => Path.Combine(Path.GetDirectoryName(source)!, "golden", "mcp-tools.txt");

    [Fact]
    public void Every_verb_of_the_console_has_a_summary_a_usage_a_schema_and_a_trait()
    {
        Assert.Empty(CommandSurface.Audit("dbdatakit", () => ConsoleCli.Router()));
    }

    [Fact]
    public async Task What_the_console_offers_to_an_agent_is_the_golden_and_changes_only_when_a_verb_or_an_operation_does()
    {
        await using var host = new ConsoleOperationsHost();
        // every operation an agent reaches as its person, writes included, and no command runs with the console's own authority; the identity home's operations are a
        // Gateway's, which the console offers as that server's (their golden is the identity library's)
        var offered = DbDataKit.Operations.OperationSurface.Golden(host.Operations);
        if (string.Equals(Environment.GetEnvironmentVariable("DBDATAKIT_UPDATE_GOLDEN"), "true", StringComparison.OrdinalIgnoreCase))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(GoldenFile())!);
            File.WriteAllText(GoldenFile(), offered);
        }
        Assert.True(File.Exists(GoldenFile()), $"{GoldenFile()} is missing: run the test with DBDATAKIT_UPDATE_GOLDEN=true once.");
        Assert.Equal(File.ReadAllText(GoldenFile()).ReplaceLineEndings("\n"), offered);
        Assert.Contains("user_update  reads-definitions,writes-definitions", offered);   // an agent changes people only as its person, through the operation
    }
}
