using System.Text.Json.Nodes;
using DbDataKit.Cli;
using DbDataKit.Web.Trust;

namespace DbDataKit.Operations.Tests;

/// <summary>The audit of a service's operations, the golden list of tools, and what the command line and MCP show of an operation.</summary>
public sealed class SurfaceTests
{
    private static Operation<NoteListInput, NoteList> Listing(string verb, Func<OperationCaller, NoteListInput, CancellationToken, Task<NoteList>> handler) =>
        new("note", verb, "Lists notes", EffectClass.OfflineOnly, handler);

    [Fact]
    public void Operations_that_leave_roles_to_the_decision_point_pass_the_audit()
    {
        Assert.Empty(OperationSurface.Audit("notes", new Notes().Operations));
    }

    [Fact]
    public void A_handler_that_reads_the_callers_roles_fails_the_audit_naming_the_operation()
    {
        var own = Listing("mine", (caller, _, _) => Task.FromResult(new NoteList(caller.Roles.Contains("admin") ? [] : [])));

        var problem = Assert.Single(OperationSurface.Audit("notes", [own]));
        Assert.Equal("notes note mine: its handler checks a role itself (reads OperationCaller.Roles); the decision point checks the role the operation names, and nothing else may.", problem);
    }

    [Fact]
    public void A_handler_that_checks_a_server_role_in_an_async_helper_fails_the_audit_naming_the_operation()
    {
        var own = Listing("guarded", async (caller, input, cancellation) => await GuardedAsync(input, cancellation));

        var problem = Assert.Single(OperationSurface.Audit("notes", [own]));
        Assert.StartsWith("notes note guarded: its handler checks a role itself (calls ServerRoles.", problem);
    }

    [Fact]
    public void A_handler_that_tests_a_flag_of_a_server_role_fails_the_audit()
    {
        var held = ServerRole.Viewer;
        var own = Listing("flagged", (_, _, _) => Task.FromResult(new NoteList(held.HasFlag(ServerRole.Admin) ? [] : [])));

        Assert.Contains("ServerRole", Assert.Single(OperationSurface.Audit("notes", [own])));
    }

    /// <summary>A grant of a role kept as data, as an identity home stores the roles it assigns: it uses the type ServerRole and checks none.</summary>
    private static readonly Dictionary<string, ServerRole> Granted = [];

    private static Operation<NoteRemoveInput, Removed> Grant(bool storesRoles) =>
        new("role", storesRoles ? "grant" : "grant-unmarked", "Grants a person the author role", EffectClass.RepoFilesOnly, (_, input, _) =>
        {
            Granted[input.Id] = ServerRole.Author;
            return Task.FromResult(new Removed(input.Id));
        }) { TargetInput = ["id"], StoresRoles = storesRoles };

    [Fact]
    public void The_mark_of_an_operation_that_stores_roles_exempts_that_operation_alone_from_the_use_of_server_role()
    {
        var marked = Grant(storesRoles: true);
        var unmarked = Grant(storesRoles: false);

        var problem = Assert.Single(OperationSurface.Audit("identity", [marked, unmarked]));
        Assert.StartsWith("identity role grant-unmarked: its handler checks a role itself (", problem);
        Assert.Equal(["role grant"], OperationSurface.RoleStoring([marked, unmarked, new Notes().Add]));
    }

    /// <summary>A grant kept by its role names, as an identity home writes and lists the roles it assigns.</summary>
    private static Operation<NoteRemoveInput, Removed> GrantByName(bool storesRoles) =>
        new("role", storesRoles ? "name" : "name-unmarked", "Grants a person the roles a name gives", EffectClass.RepoFilesOnly, (_, input, _) =>
        {
            if (!ServerRoles.TryParse([input.Id], out var roles)) throw new OperationFailedException("not a role");
            Granted[string.Join(',', ServerRoles.Names(roles))] = roles;
            return Task.FromResult(new Removed(input.Id));
        }) { TargetInput = ["id"], StoresRoles = storesRoles };

    [Fact]
    public void An_operation_that_stores_roles_may_turn_roles_into_names_and_back_and_no_other_may()
    {
        var problem = Assert.Single(OperationSurface.Audit("identity", [GrantByName(storesRoles: true), GrantByName(storesRoles: false)]));
        Assert.StartsWith("identity role name-unmarked: its handler checks a role itself (calls ServerRoles.TryParse)", problem);
    }

    [Fact]
    public void An_operation_that_stores_roles_is_still_reported_when_it_checks_a_role()
    {
        var reads = new Operation<NoteListInput, NoteList>("role", "mine", "Lists roles", EffectClass.OfflineOnly, (caller, _, _) => Task.FromResult(new NoteList(caller.Roles.Contains("admin") ? [] : [])))
        {
            StoresRoles = true,
        };
        var tables = new Operation<NoteListInput, NoteList>("role", "guarded", "Lists roles", EffectClass.OfflineOnly, async (_, input, cancellation) => await GuardedAsync(input, cancellation))
        {
            StoresRoles = true,
        };

        Assert.Equal(
            [
                "identity role mine: its handler checks a role itself (reads OperationCaller.Roles); the decision point checks the role the operation names, and nothing else may.",
                "identity role guarded: its handler checks a role itself (calls ServerRoles.Allows); the decision point checks the role the operation names, and nothing else may.",
            ],
            OperationSurface.Audit("identity", [reads, tables]));
    }

    private static async Task<NoteList> GuardedAsync(NoteListInput input, CancellationToken cancellation)
    {
        await Task.Yield();
        if (!ServerRoles.Allows(ServerRole.Viewer, ServerRole.Admin)) throw new OperationFailedException("not allowed");
        return new NoteList([]);
    }

    [Fact]
    public void An_output_with_an_open_part_fails_the_audit_naming_where()
    {
        var open = new Operation<NoteListInput, Loose>("note", "loose", "Gives anything", EffectClass.OfflineOnly, (_, _, _) => Task.FromResult(new Loose(new JsonObject())));

        Assert.Equal("notes note loose: its output schema is open at /properties/extra/additionalProperties; an output lists every property it has.", Assert.Single(OperationSurface.Audit("notes", [open])));
    }

    public sealed record Loose(JsonObject Extra);

    [Fact]
    public void The_golden_of_operations_has_the_lines_the_golden_of_their_commands_has()
    {
        var notes = new Notes();
        var router = Adapters.Router(notes, OperationCaller.Of("ana", ["author"], OperationConnection.CommandLine), null);

        Assert.Equal(CommandSurface.Golden(router, new McpOptions(new HashSet<string>(), AllowWrites: true)), OperationSurface.Golden(notes.Operations));
        Assert.Equal("note_add  reads-definitions,writes-definitions\nnote_list  reads-definitions\nnote_remove  reads-definitions,writes-definitions,deletes\n", OperationSurface.Golden(notes.Operations));
        Assert.Empty(CommandSurface.Audit("notes", router));
    }

    [Fact]
    public async Task The_verb_has_the_operations_summary_effect_usage_and_output_schema_and_prints_its_text()
    {
        var notes = new Notes();
        var router = Adapters.Router(notes, OperationCaller.Of("ana", ["author"], OperationConnection.CommandLine), null);
        var verb = router.Nouns.Single().Verbs.Single(v => v.Name == "add");

        Assert.Equal(("Adds a note", EffectClass.RepoFilesOnly), (verb.Summary, verb.Effect));
        Assert.Equal("--title <title> [--priority <priority>] [--tags <tags>]... [--pinned]", verb.Usage);
        Assert.Contains("data_note_add", router.OutputSchema());

        using var output = new StringWriter();
        using var error = new StringWriter();
        Assert.Equal(0, await router.RunAsync(["note", "add", "--title", "Q3", "--pinned"], new CliContext(output, error, TextReader.Null)));
        Assert.Equal("Added n1: Q3", output.ToString().Trim());
        Assert.True(notes.All.Single().Pinned);
    }

    [Theory]
    [InlineData(new[] { "note", "add", "Q3" }, "takes options only")]
    [InlineData(new[] { "note", "add", "--colour", "red" }, "has no option --colour")]
    [InlineData(new[] { "note", "add", "--title", "Q3", "--priority", "high" }, "'high' is not a number")]
    [InlineData(new[] { "note", "add" }, "does not fit its schema")]
    public async Task Arguments_that_do_not_make_the_input_are_a_usage_error(string[] args, string expected)
    {
        var notes = new Notes();
        using var output = new StringWriter();
        using var error = new StringWriter();
        Assert.Equal(CliExit.Usage, await Adapters.Router(notes, OperationCaller.Of("ana", ["author"], OperationConnection.CommandLine), null).RunAsync(args, new CliContext(output, error, TextReader.Null)));
        Assert.Contains(expected, error.ToString());
        Assert.Empty(notes.All);
    }

    [Fact]
    public async Task The_mcp_tools_have_the_operations_schemas_and_traits()
    {
        var notes = new Notes();
        var mcp = new OperationMcp(new OperationCatalog(notes.Operations), new OperationPipeline(), "notes", "1.0");
        var reply = await mcp.HandleAsync(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = "tools/list" }, OperationCaller.Of("ana", ["viewer"], OperationConnection.McpClient), null, null);

        var tools = reply!["result"]!["tools"]!.AsArray();
        Assert.Equal(["note_add", "note_list", "note_remove"], tools.Select(t => (string?)t!["name"]));
        var add = tools[0]!;
        Assert.Equal(notes.Add.InputSchema.ToJsonString(), add["inputSchema"]!.ToJsonString());
        Assert.Equal(notes.Add.OutputSchema.ToJsonString(), add["outputSchema"]!.ToJsonString());
        Assert.False((bool)add["annotations"]!["readOnlyHint"]!);
        Assert.True((bool)tools[1]!["annotations"]!["readOnlyHint"]!);
        Assert.Null(await mcp.HandleAsync(new JsonObject { ["jsonrpc"] = "2.0", ["method"] = "notifications/initialized" }, OperationCaller.Of("ana", [], OperationConnection.McpClient), null, null));
    }
}
