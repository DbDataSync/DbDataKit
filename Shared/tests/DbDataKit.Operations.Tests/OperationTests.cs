using System.Text.Json.Nodes;
using DbDataKit.Cli;
using DbDataKit.Web.Trust;

namespace DbDataKit.Operations.Tests;

public sealed class OperationTests
{
    [Fact]
    public void The_input_schema_is_made_from_the_input_type_closed_in_snake_case_with_what_is_required_and_described()
    {
        var schema = new Notes().Add.InputSchema;

        Assert.Equal("object", (string?)schema["type"]);
        Assert.False((bool)schema["additionalProperties"]!);
        Assert.Equal(["title", "priority", "tags", "pinned"], schema["properties"]!.AsObject().Select(p => p.Key));
        Assert.Equal(["title"], schema["required"]!.AsArray().Select(r => (string?)r));
        Assert.Equal("The note's title.", (string?)schema["properties"]!["title"]!["description"]);
    }

    [Fact]
    public void The_output_schema_is_closed_at_every_level()
    {
        var schema = new Notes().List.OutputSchema;

        Assert.Empty(OperationJson.OpenParts(schema));
        Assert.False((bool)schema["properties"]!["notes"]!["items"]!["additionalProperties"]!);
    }

    [Fact]
    public void An_output_schema_written_with_DataSchemas_is_the_operations_schema()
    {
        var operation = new Operation<NoteListInput, JsonObject>("note", "count", "Counts the notes", EffectClass.OfflineOnly, (_, _, _) => Task.FromResult(new JsonObject { ["count"] = 0 }))
        {
            DataSchema = DataSchemas.Object([("count", DataSchemas.Integer)], "count"),
        };

        Assert.Equal(JsonNode.Parse(DataSchemas.Object([("count", DataSchemas.Integer)], "count"))!.ToJsonString(), operation.OutputSchema.ToJsonString());
        Assert.Empty(OperationSurface.Audit("notes", [operation]));
    }

    [Fact]
    public void Traits_and_role_default_from_the_effect_class()
    {
        var notes = new Notes();

        Assert.Equal(TraitTable.For(EffectClass.RepoFilesOnly), notes.Add.Traits);
        Assert.Equal(("author", null, null), (notes.Add.Needs.Single().Role, notes.Add.Needs.Single().Kind, notes.Add.Needs.Single().Input));   // one need, on the server
        Assert.Equal("viewer", notes.List.Needs.Single().Role);
        Assert.Equal(Traits.ReadsDefinitions | Traits.WritesDefinitions | Traits.Deletes, notes.Remove.Traits);
        Assert.Equal("note_add", notes.Add.ToolName);
    }

    [Fact]
    public void The_role_an_effect_class_needs_is_the_name_of_the_role_the_management_api_asks_for()
    {
        foreach (var effect in Enum.GetValues<EffectClass>())
            Assert.Equal(ServerRoles.Names(ManagementAuthorization.RoleFor(effect)).Single(), OperationRoles.For(effect));
    }

    [Fact]
    public async Task A_role_is_a_name_so_a_role_defined_later_needs_no_change_to_the_operation_or_the_pipeline()
    {
        var notes = new Notes();
        var operation = new Operation<NoteListInput, NoteList>("note", "audit", "Lists the notes for an audit", EffectClass.OfflineOnly, (_, _, _) => Task.FromResult(new NoteList([]))) { Needs = [Need.OnServer("support-analyst")] };

        Assert.True((await new OperationPipeline().InvokeAsync(operation, OperationCaller.Of("ana", ["support-analyst"], OperationConnection.Web), null)).Ok);
        var refused = await new OperationPipeline().InvokeAsync(operation, OperationCaller.Of("bo", ["operator", "viewer"], OperationConnection.Web), null);
        Assert.Equal("'note audit' needs the role 'support-analyst', and bo holds operator, viewer here. Nothing ran.", refused.Error!.Message);
        Assert.Empty(notes.All);
    }

    [Fact]
    public void The_web_role_names_of_a_server_role_include_what_it_implies()
    {
        Assert.True(OperationEndpoints.RoleNames(ServerRole.Admin).SetEquals(["viewer", "operator", "author", "approver", "admin"]));
    }

    [Fact]
    public void An_operation_lists_the_rule_kinds_it_accepts_and_a_rule_of_another_kind_is_refused_naming_both()
    {
        var notes = new Notes();
        var masked = new Operation<NoteListInput, NoteList>("note", "read", "Reads notes", EffectClass.TargetReadOnly, (_, _, _) => Task.FromResult(new NoteList([]))) { RuleKinds = ["mask"] };

        Assert.Null(OperationRules.Check(notes.List, "refuse"));
        Assert.Null(OperationRules.Check(masked, "mask"));
        Assert.Equal("A rule of the kind 'mask' cannot be set on the operation 'note list': it accepts allow, refuse, ask.", OperationRules.Check(notes.List, "mask"));
        Assert.Empty(notes.List.RuleKinds);
    }

    [Fact]
    public void The_catalog_refuses_an_operation_that_drops_a_trait_its_effect_class_implies_naming_it()
    {
        var notes = new Notes();
        var dropped = new Operation<NoteListInput, NoteList>("note", "wipe", "Wipes notes", EffectClass.TargetWrites, (_, _, _) => Task.FromResult(new NoteList([]))) { Traits = Traits.ReadsData };

        var error = Assert.Throws<ArgumentException>(() => new OperationCatalog([.. notes.Operations, dropped]));
        Assert.Contains("'note wipe'", error.Message);
    }

    [Theory]
    [InlineData("Note", "add", "lower-case")]
    [InlineData("note", "", "lower-case")]
    public void The_catalog_refuses_a_name_that_is_not_a_noun_and_a_verb(string noun, string verb, string expected)
    {
        var bad = new Operation<NoteListInput, NoteList>(noun, verb, "Something", EffectClass.OfflineOnly, (_, _, _) => Task.FromResult(new NoteList([])));
        Assert.Contains(expected, Assert.Throws<ArgumentException>(() => new OperationCatalog([bad])).Message);
    }

    [Fact]
    public void The_catalog_refuses_two_operations_of_one_name_and_a_generic_kind_listed_as_its_own()
    {
        var notes = new Notes();
        Assert.Contains("Two operations are named 'note add'", Assert.Throws<ArgumentException>(() => new OperationCatalog([notes.Add, notes.Add])).Message);
        var generic = new Operation<NoteListInput, NoteList>("note", "read", "Reads notes", EffectClass.OfflineOnly, (_, _, _) => Task.FromResult(new NoteList([]))) { RuleKinds = ["ask"] };
        Assert.Contains("rule kind 'ask'", Assert.Throws<ArgumentException>(() => new OperationCatalog([generic])).Message);
    }

    [Fact]
    public async Task A_person_is_not_asked_about_their_own_step()
    {
        var notes = new Notes();
        var approver = new RecordingApprover();
        var result = await new OperationPipeline().InvokeAsync(notes.Remove, OperationCaller.Of("ana", ["author"], OperationConnection.Web), new JsonObject { ["id"] = "n1" }, approver);

        Assert.Equal("There is no note 'n1'.", result.Error!.Message);
        Assert.Empty(approver.Asked);
    }

    [Fact]
    public async Task An_agents_step_that_needs_the_person_and_cannot_ask_them_is_refused()
    {
        var notes = new Notes();
        var result = await new OperationPipeline().InvokeAsync(notes.Add, OperationCaller.Of("ana", ["author"], OperationConnection.EmbeddedAgent, "anthropic"), new JsonObject { ["title"] = "x" });

        Assert.Equal(OperationErrorKinds.NoApprover, result.Error!.Kind);
        Assert.Empty(notes.All);
    }

    [Fact]
    public async Task A_step_approved_once_is_not_asked_again_in_the_session_and_a_deleting_step_is_asked_every_time()
    {
        var notes = new Notes();
        var pipeline = new OperationPipeline();
        var session = new OperationSession();
        var approver = new RecordingApprover(true, true, true);
        var agent = OperationCaller.Of("ana", ["author"], OperationConnection.EmbeddedAgent, "anthropic");

        await pipeline.InvokeAsync(notes.Add, agent, new JsonObject { ["title"] = "one" }, approver, session);
        await pipeline.InvokeAsync(notes.Add, agent, new JsonObject { ["title"] = "two" }, approver, session);
        await pipeline.InvokeAsync(notes.Remove, agent, new JsonObject { ["id"] = "n1" }, approver, session);
        await pipeline.InvokeAsync(notes.Remove, agent, new JsonObject { ["id"] = "n2" }, approver, session);

        Assert.Equal(["note add", "note remove", "note remove"], approver.Asked.Select(p => p.Operation));
        Assert.Empty(notes.All);
    }

    [Fact]
    public async Task The_prompting_of_a_host_decides_when_an_agents_step_is_asked()
    {
        var notes = new Notes();
        var approver = new RecordingApprover(true);
        var result = await new OperationPipeline(_ => Prompting.Ask).InvokeAsync(notes.List, OperationCaller.Of("ana", ["viewer"], OperationConnection.McpClient, "claude-desktop"), null, approver);

        Assert.True(result.Ok);
        Assert.Single(approver.Asked);
    }

    [Fact]
    public async Task An_input_that_is_not_an_object_is_refused()
    {
        var result = await new OperationPipeline().InvokeAsync(new Notes().List, OperationCaller.Of("ana", ["viewer"], OperationConnection.Web), new JsonArray());
        Assert.Equal(OperationErrorKinds.Input, result.Error!.Kind);
    }
}
