using System.Runtime.CompilerServices;
using DbDataKit.Authoring.Server;
using DbDataKit.Cli;
using DbDataKit.Operations;
using DbDataWorkspace.Server;

namespace DbDataWorkspace.Tests;

/// <summary>
/// Every verb of <c>dbdataworkspace</c> has a summary, a usage, a schema and a trait, and what its commands would offer to an agent is a file, <c>golden/mcp-tools.txt</c>, that changes only when a verb
/// does. The Workspace serves no MCP of its own: the file lists every command the rule of <c>ui mcp --ask</c> (<see cref="McpServer.Offered"/>) offers with no command of the Workspace's kept out, the
/// verbs that change something included, each with its traits, so a new verb, or a verb whose traits change, is a line in the review of the change. The <c>secret</c> verbs are mounted only when the
/// command line is called with them, so the router the file is made from has none; the audit checks them too, on a store in a folder of its own. After the commands the file lists the Workspace's operations
/// (<see cref="WorkspaceOperations"/>), which the console offers to agents on its MCP endpoint. <c>DBDATAKIT_UPDATE_GOLDEN=true</c> writes the file again.
/// </summary>
public sealed class WorkspaceCommandSurfaceTests
{
    private const string Product = "dbdataworkspace";

    private static string GoldenFile([CallerFilePath] string source = "") => Path.Combine(Path.GetDirectoryName(source)!, "golden", "mcp-tools.txt");

    private static McpOptions Offered => new(new HashSet<string>(StringComparer.Ordinal), AllowWrites: true);

    // the operations' names, traits and roles: nothing here runs them, so they need no store
    private static IReadOnlyList<Operation> Operations => new WorkspaceOperations(null!, null!, null!, null!).All;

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
    public void What_the_workspace_offers_to_an_agent_is_the_golden_and_changes_only_when_a_verb_does()
    {
        var offered = CommandSurface.Golden(WorkspaceCli.Router(), Offered) + OperationSurface.Golden(Operations);
        if (string.Equals(Environment.GetEnvironmentVariable("DBDATAKIT_UPDATE_GOLDEN"), "true", StringComparison.OrdinalIgnoreCase))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(GoldenFile())!);
            File.WriteAllText(GoldenFile(), offered);
        }
        Assert.True(File.Exists(GoldenFile()), $"{GoldenFile()} is missing: run the test with DBDATAKIT_UPDATE_GOLDEN=true once.");
        Assert.Equal(File.ReadAllText(GoldenFile()).ReplaceLineEndings("\n"), offered);

        // the server's own process and the one-word `pair` stay with the person on the machine; the secret verbs are not mounted unless called
        var tools = offered.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.Split("  ")[0]).ToList();
        Assert.DoesNotContain("server_run", tools);
        Assert.DoesNotContain(tools, t => t.StartsWith("secret_", StringComparison.Ordinal));
        Assert.Contains("project_add", tools);
        Assert.Contains("file_write", tools);
    }

    [Fact]
    public void Every_operation_of_the_workspace_passes_the_audit_and_names_its_project_first()
    {
        Assert.Empty(OperationSurface.Audit(Product, Operations));
        Assert.Empty(OperationSurface.RoleStoring(Operations));
        // the project an operation acts in is always the input's first property, so the project's roles can be read from it
        foreach (var operation in Operations.Where(o => o.Name != "project list"))
            Assert.Equal(WorkspaceOperations.ProjectInput, operation.InputSchema["properties"]!.AsObject().First().Key);
        Assert.Equal(("admin", "approver", "author", "viewer"), (Find("project create").Needs.Single().Role, Find("workspace merge").Needs.Single().Role, Find("file write").Needs.Single().Role, Find("file read").Needs.Single().Role));

        static Operation Find(string name) => Operations.Single(o => o.Name == name);
    }

    [Fact]
    public void Adding_a_verb_an_agent_may_call_changes_the_golden()
    {
        var before = CommandSurface.Golden(WorkspaceCli.Router(), Offered);
        var read = CommandSurface.Golden(With(new Verb("show", "Shows a fake thing", EffectClass.OfflineOnly, "", Nothing, DataSchemas.None)), Offered);
        var write = CommandSurface.Golden(With(new Verb("change", "Changes a fake thing", EffectClass.TargetWrites, "", Nothing, DataSchemas.None)), Offered);

        Assert.Equal(before + "fake_show  reads-definitions\n", read);
        Assert.Equal(before + "fake_change  reads-definitions,reads-data,writes-data,changes-structure\n", write);
    }
}
