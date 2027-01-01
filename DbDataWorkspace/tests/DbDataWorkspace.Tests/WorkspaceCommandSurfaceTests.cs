using System.Runtime.CompilerServices;
using DbDataKit.Authoring.Server;
using DbDataKit.Cli;
using DbDataKit.Operations;
using DbDataWorkspace.Server;

namespace DbDataWorkspace.Tests;

/// <summary>
/// Every verb of <c>dbdatakit-workspace</c> has a summary, a usage, a schema and a trait, and what the Workspace offers to an agent is a file, <c>golden/mcp-tools.txt</c>, that changes only when an operation
/// does: the Workspace's operations (<see cref="WorkspaceOperations"/>), which the console offers to agents on its MCP endpoint, each with its traits, so a new operation, or one whose traits change, is a
/// line in the review of the change. The <c>secret</c> verbs are mounted only when the command line is called with them; the audit checks them too, on a store in a folder of its own.
/// <c>DBDATAKIT_UPDATE_GOLDEN=true</c> writes the file again.
/// </summary>
public sealed class WorkspaceCommandSurfaceTests
{
    private const string Product = "dbdatakit-workspace";

    private static string GoldenFile([CallerFilePath] string source = "") => Path.Combine(Path.GetDirectoryName(source)!, "golden", "mcp-tools.txt");

    // the operations' names, traits and roles, as the server serves them (its own, then failure show): nothing here runs them, so they need no store
    private static IReadOnlyList<Operation> Operations => [.. new WorkspaceOperations(null!, null!, null!, null!).All, .. new DbDataKit.Web.FailureOperations(null!).All];

    private static Task<int> Nothing(string[] args, CliContext context) => Task.FromResult(0);

    private static NounRouter With(params Verb[] verbs) => new(Product, [.. WorkspaceCli.Router().Nouns, new Noun("fake", "A noun only this test has", verbs)], "0");

    [Fact]
    public void Every_verb_of_the_workspace_has_a_summary_a_usage_a_schema_and_a_trait()
    {
        Assert.Empty(CommandSurface.Audit(Product, () => WorkspaceCli.Router()));
    }

    [Fact]
    public void The_secret_verbs_of_the_workspace_have_a_summary_a_usage_a_schema_and_a_trait()
    {
        var directory = Directory.CreateTempSubdirectory("dbdw-surface-").FullName;
        try
        {
            var router = WorkspaceCli.Router(invocation: ["secret", "list", "--repo", directory]);
            Assert.Contains(router.Nouns, n => n.Name == "secret");
            Assert.Empty(CommandSurface.Audit(Product, router));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public void A_fake_verb_with_no_schema_fails_naming_the_product_and_the_verb()
    {
        var problems = CommandSurface.Audit(Product, () => With(new Verb("verb", "A verb with no schema", EffectClass.OfflineOnly, "", Nothing)));
        Assert.Equal([$"{Product}: 'fake verb' has no data schema; every verb says what its JSON document holds (DataSchemas.None when it holds nothing)."], problems);
    }

    [Fact]
    public void What_the_workspace_offers_to_an_agent_is_the_golden_and_changes_only_when_an_operation_does()
    {
        var offered = OperationSurface.Golden(Operations);
        if (string.Equals(Environment.GetEnvironmentVariable("DBDATAKIT_UPDATE_GOLDEN"), "true", StringComparison.OrdinalIgnoreCase))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(GoldenFile())!);
            File.WriteAllText(GoldenFile(), offered);
        }
        Assert.True(File.Exists(GoldenFile()), $"{GoldenFile()} is missing: run the test with DBDATAKIT_UPDATE_GOLDEN=true once.");
        Assert.Equal(File.ReadAllText(GoldenFile()).ReplaceLineEndings("\n"), offered);

        // the server's own process and pairing stay with the person on the machine; no secret is an agent's
        var tools = offered.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.Split("  ")[0]).ToList();
        Assert.DoesNotContain("server_run", tools);
        Assert.DoesNotContain(tools, t => t.StartsWith("secret_", StringComparison.Ordinal));
        Assert.Contains("project_create", tools);
        Assert.Contains("file_write", tools);
    }

    [Fact]
    public void Every_operation_of_the_workspace_passes_the_audit_and_names_its_workspace_first()
    {
        Assert.Empty(OperationSurface.Audit(Product, Operations));
        Assert.Empty(OperationSurface.RoleStoring(Operations));
        // the workspace an operation acts in is always the input's first property, so the roles held in it can be read from it (the operations of the failures and the log act in no project: they read
        // and set the server's own failures and log)
        var server = new DbDataKit.Web.FailureOperations(null!).All.Select(o => o.Name).ToHashSet();
        foreach (var operation in Operations.Where(o => o.Name is not "project list" && !server.Contains(o.Name)))
            Assert.Equal(WorkspaceOperations.WorkspaceInputName, operation.InputSchema["properties"]!.AsObject().First().Key);
        Assert.Equal(("admin", "approver", "author", "viewer"), (Find("project create").Needs.Single().Role, Find("draft merge").Needs.Single().Role, Find("file write").Needs.Single().Role, Find("file read").Needs.Single().Role));

        static Operation Find(string name) => Operations.Single(o => o.Name == name);
    }
}
