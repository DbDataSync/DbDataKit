using System.Runtime.CompilerServices;
using DbDataKit.Operations;

namespace DbDataKit.Identity.Tests;

/// <summary>
/// What the identity home offers to an agent is a file, <c>golden/mcp-tools.txt</c>, that changes only when one of the home's operations does: a Gateway that serves the home offers these besides its
/// own (whose golden is the Gateway's), and the development MCP forwarder's list is checked against both (<c>scripts/check_dev_mcp_tools.py</c>). <c>DBDATAKIT_UPDATE_GOLDEN=true</c> writes the file again.
/// </summary>
public sealed class IdentityOperationsGoldenTests
{
    private static string GoldenFile([CallerFilePath] string source = "") => Path.Combine(Path.GetDirectoryName(source)!, "golden", "mcp-tools.txt");

    [Fact]
    public void What_the_home_offers_to_an_agent_is_the_golden_and_changes_only_when_an_operation_does()
    {
        // the operations' names and traits only: nothing here runs them, so they need no state
        var offered = OperationSurface.Golden(new IdentityOperations(null!, "https://identity.example.invalid/").All);
        if (string.Equals(Environment.GetEnvironmentVariable("DBDATAKIT_UPDATE_GOLDEN"), "true", StringComparison.OrdinalIgnoreCase))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(GoldenFile())!);
            File.WriteAllText(GoldenFile(), offered);
        }
        Assert.True(File.Exists(GoldenFile()), $"{GoldenFile()} is missing: run the test with DBDATAKIT_UPDATE_GOLDEN=true once.");
        Assert.Equal(File.ReadAllText(GoldenFile()).ReplaceLineEndings("\n"), offered);
    }

    [Fact]
    public void Every_operation_of_the_home_passes_the_audit_and_the_ones_that_store_roles_are_listed()
    {
        var operations = new IdentityOperations(null!, "https://identity.example.invalid/").All;
        Assert.Empty(OperationSurface.Audit("dbdatakit-gateway identity", operations));
        // the roles an administrator assigns to people and groups, maps to external groups and gives with an invitation, are data to these; no other operation of the home uses the type of a role
        Assert.Equal(["person invite", "role-assignment list", "role-assignment set", "group-mapping list", "group-mapping set"], OperationSurface.RoleStoring(operations));
        Assert.All(operations, o => Assert.Equal(["admin"], o.Needs.Select(n => n.Role)));
    }
}
