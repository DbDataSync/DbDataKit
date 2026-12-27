using System.Text.Json;
using System.Text.Json.Nodes;
using Json.Schema;

namespace DbDataKit.Operations.Tests;

/// <summary>One operation served by the command line, the web endpoint, the MCP tool and the agent tool gives the same result, the same refusal and the same approval prompt through each.</summary>
public sealed class FourAdaptersTests
{
    private static readonly JsonObject AddInput = new() { ["title"] = "Q3 plan", ["priority"] = 2, ["tags"] = new JsonArray("finance", "draft") };
    private static readonly string[] AddArgs = ["--title", "Q3 plan", "--priority", "2", "--tags", "finance", "--tags", "draft"];

    private static OperationCaller Agent(params string[] roles) => OperationCaller.Of("ana", roles, OperationConnection.McpClient, "claude-desktop");

    private static async Task<List<(Answer Answer, Notes Notes, RecordingApprover Approver)>> EachAsync(string operation, JsonObject input, string[] args, OperationCaller caller, Func<RecordingApprover> approver, Action<Notes>? seed = null)
    {
        var answers = new List<(Answer, Notes, RecordingApprover)>();
        foreach (var adapter in Adapters.Names)
        {
            var notes = new Notes();
            seed?.Invoke(notes);
            var asks = approver();
            answers.Add((await Adapters.CallAsync(adapter, notes, operation, input, args, caller, asks), notes, asks));
        }
        return answers;
    }

    [Fact]
    public async Task An_agents_step_gives_the_same_output_and_asks_the_same_prompt_through_every_adapter()
    {
        var answers = await EachAsync("note add", AddInput, AddArgs, Agent("viewer", "author"), () => new RecordingApprover(true));

        Assert.All(answers, a => Assert.Null(a.Answer.Error));
        var expected = """{"id":"n1","title":"Q3 plan","priority":2,"tags":["finance","draft"],"pinned":false,"added_by":"ana"}""";
        Assert.All(answers, a => Assert.Equal(expected, a.Answer.Output!.ToJsonString()));
        Assert.All(answers, a => Assert.Single(a.Notes.All));

        var prompts = answers.Select(a => Assert.Single(a.Approver.Asked)).ToList();
        Assert.All(prompts, p => Assert.Equal("""note add {"title":"Q3 plan","priority":2,"tags":["finance","draft"]}  [reads-definitions, writes-definitions]""", p.Preview));
        Assert.All(prompts, p => Assert.Equal(("ana", "claude-desktop"), (p.Person, p.Via)));
    }

    [Fact]
    public async Task A_missing_role_is_refused_with_the_same_sentence_through_every_adapter_and_nothing_runs()
    {
        var answers = await EachAsync("note add", AddInput, AddArgs, Agent("viewer"), () => new RecordingApprover());

        Assert.All(answers, a => Assert.Equal("'note add' needs the role 'author', and ana holds viewer here. Nothing ran.", a.Answer.Error));
        Assert.All(answers, a => Assert.Empty(a.Notes.All));
        Assert.All(answers, a => Assert.Empty(a.Approver.Asked));
        Assert.Equal(["exit 1", "403", "isError", "isError"], answers.Select(a => a.Answer.Code));
    }

    [Fact]
    public async Task A_read_gives_the_same_output_through_every_adapter_and_asks_nothing()
    {
        var answers = await EachAsync("note list", new JsonObject { ["prefix"] = "Q" }, ["--prefix", "Q"], Agent("viewer"), () => new RecordingApprover(),
            notes => { notes.All.Add(new Note("n1", "Q3 plan", 1, [], false, "bo")); notes.All.Add(new Note("n2", "Budget", 0, [], true, "bo")); });

        var expected = """{"notes":[{"id":"n1","title":"Q3 plan","priority":1,"tags":[],"pinned":false,"added_by":"bo"}]}""";
        Assert.All(answers, a => Assert.Equal(expected, a.Answer.Output!.ToJsonString()));
        Assert.All(answers, a => Assert.Empty(a.Approver.Asked));
    }

    [Fact]
    public async Task A_step_the_person_does_not_approve_changes_nothing_through_every_adapter()
    {
        var answers = await EachAsync("note add", AddInput, AddArgs, Agent("author"), () => new RecordingApprover(false));

        Assert.All(answers, a => Assert.Equal("ana did not approve 'note add' (not now). Nothing ran and nothing changed.", a.Answer.Error));
        Assert.All(answers, a => Assert.Empty(a.Notes.All));
    }

    [Fact]
    public async Task An_input_that_breaks_the_schema_is_refused_with_the_same_sentence_by_the_three_adapters_that_take_json()
    {
        var input = new JsonObject { ["title"] = "Q3 plan", ["colour"] = "red" };
        var answers = new List<Answer>();
        foreach (var adapter in new[] { "web", "mcp" })
            answers.Add(await Adapters.CallAsync(adapter, new Notes(), "note add", input, [], Agent("author"), new RecordingApprover()));
        Assert.All(answers, a => Assert.StartsWith("The input of 'note add' does not fit its schema:", a.Error));
        Assert.Single(answers.Select(a => a.Error).Distinct());
        Assert.Equal("400", answers[0].Code);

        // the agent tool is refused the same input by the agent runtime before it is called, from the same schema
        var tool = DbDataKit.Agents.OperationTools.From(new Notes().Operations, new OperationPipeline(), Agent("author"), null, new OperationSession()).Single(t => t.Name == "note_add");
        Assert.NotEmpty(tool.Validate(input));
    }

    [Fact]
    public async Task A_failure_the_handler_reports_reads_the_same_through_every_adapter()
    {
        var answers = await EachAsync("note remove", new JsonObject { ["id"] = "n9" }, ["--id", "n9"], OperationCaller.Of("ana", ["author"], OperationConnection.Web), () => new RecordingApprover());

        Assert.All(answers, a => Assert.Equal("There is no note 'n9'.", a.Answer.Error));
        Assert.Equal(["exit 1", "422", "isError", "isError"], answers.Select(a => a.Answer.Code));
    }

    [Fact]
    public async Task A_failure_with_a_code_and_diagnostics_gives_them_through_every_adapter()
    {
        var answers = await EachAsync("note remove", new JsonObject { ["id"] = "x9" }, ["--id", "x9"], OperationCaller.Of("ana", ["author"], OperationConnection.Web), () => new RecordingApprover());

        // a reader of text reads the sentence, then each problem on its line
        const string Line = "input:1:8: error NOTE-001: An id is n and a number. note list gives the ids.";
        Assert.All(answers.Where(a => a.Answer.Adapter != "web"), a => Assert.Equal($"That is not a note's id, so nothing was removed.\n{Line}", a.Answer.Error!.ReplaceLineEndings("\n")));
        Assert.Equal(["exit 1", "422", "isError", "isError"], answers.Select(a => a.Answer.Code));

        // the web answers the sentence, the code and the diagnostics as data, 422
        var web = answers.Single(a => a.Answer.Adapter == "web").Answer.Body!;
        Assert.Equal("""{"error":"That is not a note\u0027s id, so nothing was removed.","code":"bad_id","diagnostics":[{"code":"NOTE-001","severity":"error","file":"input","line":1,"column":8,"message":"An id is n and a number.","fix":"note list gives the ids."}],"kind":"failed"}""", web.ToJsonString());

        // the body reads back into the same failure, as the console reads another server's answer
        var back = OperationFailedException.FromAnswer(web, "fallback", prefix: "edge: ");
        Assert.Equal(("edge: That is not a note's id, so nothing was removed.", "bad_id"), (back.Message, back.Code));
        Assert.Equal(new OperationDiagnostic("An id is n and a number.", "NOTE-001", "error", "input", 1, 8, "note list gives the ids."), Assert.Single(back.Diagnostics));
        Assert.Equal("fallback", OperationFailedException.FromAnswer(null, "fallback").Message);
    }

    [Fact]
    public async Task A_failure_with_details_gives_them_through_every_adapter_and_another_server_that_did_not_answer_is_a_502()
    {
        var answers = await EachAsync("note remove", new JsonObject { ["id"] = "n0" }, ["--id", "n0"], OperationCaller.Of("ana", ["author"], OperationConnection.Web), () => new RecordingApprover());

        // a reader of text reads the sentence, then the details as JSON on the next line
        Assert.All(answers.Where(a => a.Answer.Adapter != "web"), a => Assert.Equal("notes-east did not answer.\n{\"steps\":[\"Looked up n0: it is kept on notes-east.\"]}", a.Answer.Error!.ReplaceLineEndings("\n")));
        Assert.Equal(["exit 1", "502", "isError", "isError"], answers.Select(a => a.Answer.Code));

        // the web answers the details beside the sentence, and they read back as the console reads another server's answer
        var web = answers.Single(a => a.Answer.Adapter == "web").Answer.Body!;
        Assert.Equal("""{"error":"notes-east did not answer.","details":{"steps":["Looked up n0: it is kept on notes-east."]},"kind":"failed"}""", web.ToJsonString());
        var back = OperationFailedException.FromAnswer(web, "fallback");
        Assert.Equal("""{"steps":["Looked up n0: it is kept on notes-east."]}""", back.Details!.ToJsonString());
    }

    [Fact]
    public async Task The_output_of_every_adapter_fits_the_operations_closed_output_schema()
    {
        var notes = new Notes();
        var schema = JsonSchema.FromText(notes.Add.OutputSchema.ToJsonString());
        foreach (var (answer, _, _) in await EachAsync("note add", AddInput, AddArgs, Agent("author"), () => new RecordingApprover(true)))
        {
            using var document = JsonDocument.Parse(answer.Output!.ToJsonString());
            Assert.True(schema.Evaluate(document.RootElement).IsValid, answer.Adapter);
        }
        using var extra = JsonDocument.Parse("""{"id":"n1","title":"t","priority":0,"tags":[],"pinned":false,"added_by":"ana","colour":"red"}""");
        Assert.False(schema.Evaluate(extra.RootElement).IsValid);
    }
}
