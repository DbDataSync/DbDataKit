using System.Runtime.CompilerServices;
using DbDataKit.Cli;
using DbDataKit.Server;

namespace DbDataKit.Server.Tests;

/// <summary>
/// Plan 27a AG01 for the console: every verb of its command line has a summary, a usage, a schema and a trait, and the list of what it offers to an agent (the tools of <see cref="ConsoleToolSource"/>, then the console's operations) is a file, <c>golden/mcp-tools.txt</c>, that changes only when a verb or an operation does. A verb or an operation
/// added to the console that an agent could call shows up here, in the review of the change that adds it. <c>DBDATAKIT_UPDATE_GOLDEN=true</c> writes the file again.
/// </summary>
public sealed class ConsoleCommandSurfaceTests
{
    private static string GoldenFile([CallerFilePath] string source = "") => Path.Combine(Path.GetDirectoryName(source)!, "golden", "mcp-tools.txt");

    /// <summary>The identity home's operations, read for their names, schemas and traits only: none runs here.</summary>
    private static IReadOnlyList<DbDataKit.Operations.Operation> IdentityHomeOperations => new DbDataKit.Identity.IdentityOperations(null!, "https://identity.example.invalid/").All;

    [Fact]
    public void Every_operation_of_the_identity_home_passes_the_audit_and_the_ones_that_store_roles_are_listed()
    {
        Assert.Empty(DbDataKit.Operations.OperationSurface.Audit("dbdatakit identity", IdentityHomeOperations));
        // the roles an administrator assigns to people and groups, and maps to external groups, are data to these; no other operation of the home uses the type of a role
        Assert.Equal(["role-assignment list", "role-assignment set", "group-mapping list", "group-mapping set"], DbDataKit.Operations.OperationSurface.RoleStoring(IdentityHomeOperations));
        Assert.All(IdentityHomeOperations, o => Assert.Equal(["admin"], o.Needs.Select(n => n.Role)));
    }

    [Fact]
    public void Every_verb_of_the_console_has_a_summary_a_usage_a_schema_and_a_trait()
    {
        Assert.Empty(CommandSurface.Audit("dbdatakit", () => ConsoleCli.Router()));
    }

    [Fact]
    public async Task What_the_console_offers_to_an_agent_is_the_golden_and_changes_only_when_a_verb_or_an_operation_does()
    {
        var source = new ConsoleToolSource();
        var commands = CommandSurface.Golden(source.Router(), source.Options);
        await using var host = new ConsoleOperationsHost();
        // the commands the built-in agent runs with the console's authority, then every operation an agent reaches as its person, writes included: the console's own, then the identity home's,
        // which the console offers through its relay from the home it is paired with (dbdatakit identity run, or a Gateway that serves one)
        var offered = commands + DbDataKit.Operations.OperationSurface.Golden(host.Operations) + DbDataKit.Operations.OperationSurface.Golden(IdentityHomeOperations);
        if (string.Equals(Environment.GetEnvironmentVariable("DBDATAKIT_UPDATE_GOLDEN"), "true", StringComparison.OrdinalIgnoreCase))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(GoldenFile())!);
            File.WriteAllText(GoldenFile(), offered);
        }
        Assert.True(File.Exists(GoldenFile()), $"{GoldenFile()} is missing: run the test with DBDATAKIT_UPDATE_GOLDEN=true once.");
        Assert.Equal(File.ReadAllText(GoldenFile()).ReplaceLineEndings("\n"), offered);
        Assert.DoesNotContain("user_", commands);         // the commands that read people, trust and secrets are kept out of what runs with the console's authority
        Assert.DoesNotContain("secret_", commands);
        Assert.Contains("knowledge_check", commands);    // and the ones that only read knowledge are offered
        Assert.Contains("user_update  reads-definitions,writes-definitions", offered);   // an agent changes people only as its person, through the operation
    }
}
