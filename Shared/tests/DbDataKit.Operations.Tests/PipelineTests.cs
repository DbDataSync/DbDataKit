using System.Text.Json.Nodes;
using DbDataKit.Agents;
using DbDataKit.Cli;

namespace DbDataKit.Operations.Tests;

/// <summary>A rule that refuses an agent's read of data in <c>prod</c> through one model provider: what the agent data rules will set, as a test writes it.</summary>
public sealed class RefuseReadsInProd(string via) : IOperationRuleStage
{
    public List<OperationCaller> Asked { get; } = [];

    public ValueTask<OperationRuleDecision> DecideAsync(Operation operation, OperationCaller caller, JsonObject input, CancellationToken cancellation)
    {
        Asked.Add(caller);
        return ValueTask.FromResult(caller.Via == via && caller.Channel == "prod" && operation.Traits.HasFlag(Traits.ReadsData)
            ? OperationRuleDecision.Refuse($"the rule 'reads-data: refuse' of the model provider '{via}', set on the channel prod")
            : OperationRuleDecision.Allow);
    }
}

/// <summary>A rule stage that gives one answer to every call.</summary>
public sealed class Always(OperationRuleDecision decision) : IOperationRuleStage
{
    public ValueTask<OperationRuleDecision> DecideAsync(Operation operation, OperationCaller caller, JsonObject input, CancellationToken cancellation) => ValueTask.FromResult(decision);
}

/// <summary>A result stage that replaces every <c>title</c> in the output with dots: what masking one field will look like.</summary>
public sealed class MaskTitles : IOperationResultStage
{
    public ValueTask<JsonObject> ShapeAsync(Operation operation, OperationCaller caller, JsonObject output, CancellationToken cancellation)
    {
        Mask(output);
        return ValueTask.FromResult(output);

        static void Mask(JsonNode? node)
        {
            if (node is JsonObject item)
            {
                if (item.ContainsKey("title")) item["title"] = "•••";
                foreach (var (_, child) in item) Mask(child);
            }
            else if (node is JsonArray list) foreach (var child in list) Mask(child);
        }
    }
}

/// <summary>A result stage that adds a property the output schema does not have.</summary>
public sealed class AddsAProperty : IOperationResultStage
{
    public ValueTask<JsonObject> ShapeAsync(Operation operation, OperationCaller caller, JsonObject output, CancellationToken cancellation)
    {
        output["colour"] = "red";
        return ValueTask.FromResult(output);
    }
}

public sealed class PipelineTests
{
    private static readonly string[] People = ["cli", "web"];
    private static readonly string[] Agents = ["mcp", "agent"];

    private static void Seed(Notes notes) => notes.All.Add(new Note("n1", "Q3 plan", 1, [], false, "bo"));

    private static OperationCaller Person(string adapter) => OperationCaller.Of("ana", ["viewer"], adapter == "cli" ? OperationConnection.CommandLine : OperationConnection.Web,
        groups: ["finance"], scope: OperationScope.Project("sales"));

    private static OperationCaller AgentOf(string adapter) => OperationCaller.Of("ana", ["viewer"], adapter == "mcp" ? OperationConnection.McpClient : OperationConnection.EmbeddedAgent, "cloud-model",
        groups: ["finance"], scope: OperationScope.Project("sales"));

    [Fact]
    public async Task The_same_read_by_a_person_and_by_an_agent_is_audited_with_the_whole_caller_and_only_the_agents_call_is_narrowed_by_the_rules()
    {
        foreach (var (personAdapter, agentAdapter) in People.Zip(Agents))
        {
            var audit = new OperationAuditLog();
            var rules = new RefuseReadsInProd("cloud-model");
            var pipeline = new OperationPipeline(new OperationPipelineOptions { Rules = [rules], Audit = audit });
            var input = new JsonObject { ["channel"] = "prod" };
            string[] args = ["--channel", "prod"];

            var notes = new Notes();
            Seed(notes);
            var person = await Adapters.CallAsync(personAdapter, notes, "note search", input, args, Person(personAdapter), null, pipeline);
            var agent = await Adapters.CallAsync(agentAdapter, notes, "note search", input, args, AgentOf(agentAdapter), null, pipeline);

            Assert.Null(person.Error);
            Assert.Equal("Q3 plan", (string?)person.Output!["notes"]![0]!["title"]);
            Assert.Equal("'note search' is refused for ana's agent by the rule 'reads-data: refuse' of the model provider 'cloud-model', set on the channel prod. Nothing ran.", agent.Error);
            Assert.Single(rules.Asked);
            Assert.True(rules.Asked[0].IsAgent);

            var entries = audit.Entries;
            Assert.Equal(2, entries.Count);
            Assert.Equal([OperationAuditOutcomes.Ran, OperationErrorKinds.Rule], entries.Select(e => e.Outcome));
            Assert.All(entries, e => Assert.Equal("note search", e.Operation));
            Assert.Equal($"ana (roles viewer; groups finance) on project 'sales' in prod, {(personAdapter == "cli" ? "on the command line" : "on the web")}", entries[0].Caller.Describe());
            Assert.Equal(agentAdapter == "mcp"
                ? "ana (roles viewer; groups finance) on project 'sales' in prod, through the MCP client 'cloud-model'"
                : "ana (roles viewer; groups finance) on project 'sales' in prod, through the built-in agent on the model provider 'cloud-model'", entries[1].Caller.Describe());
            Assert.Null(entries[0].Rule);
            Assert.Equal("the rule 'reads-data: refuse' of the model provider 'cloud-model', set on the channel prod", entries[1].Rule);
            Assert.Equal(agent.Error, entries[1].Message);
        }
    }

    [Fact]
    public async Task The_agents_read_in_another_channel_runs()
    {
        var pipeline = new OperationPipeline(new OperationPipelineOptions { Rules = [new RefuseReadsInProd("cloud-model")] });
        foreach (var adapter in Agents)
        {
            var notes = new Notes();
            Seed(notes);
            var answer = await Adapters.CallAsync(adapter, notes, "note search", new JsonObject { ["channel"] = "dev" }, [], AgentOf(adapter), null, pipeline);
            Assert.Null(answer.Error);
            Assert.Single(answer.Output!["notes"]!.AsArray());
        }
    }

    [Fact]
    public async Task A_result_stage_that_changes_one_field_of_the_closed_output_is_applied_by_every_adapter()
    {
        var pipeline = new OperationPipeline(new OperationPipelineOptions { Results = [new MaskTitles()] });
        foreach (var adapter in Adapters.Names)
        {
            var notes = new Notes();
            Seed(notes);
            var caller = Agents.Contains(adapter) ? AgentOf(adapter) : Person(adapter);
            var answer = await Adapters.CallAsync(adapter, notes, "note list", new JsonObject(), [], caller, null, pipeline);
            Assert.Equal("""{"notes":[{"id":"n1","title":"•••","priority":1,"tags":[],"pinned":false,"added_by":"bo"}]}""", answer.Output!.ToJsonString(OperationJson.Options));
        }
    }

    [Fact]
    public async Task The_command_lines_text_is_made_from_the_shaped_output()
    {
        var pipeline = new OperationPipeline(new OperationPipelineOptions { Results = [new MaskTitles()] });
        using var output = new StringWriter();
        var exit = await Adapters.Router(new Notes(), OperationCaller.Of("ana", ["author"], OperationConnection.CommandLine), null, pipeline)
            .RunAsync(["note", "add", "--title", "Q3 plan"], new CliContext(output, TextWriter.Null, TextReader.Null));

        Assert.Equal(0, exit);
        Assert.Equal("Added n1: •••", output.ToString().Trim());
    }

    [Fact]
    public async Task A_result_stage_that_opens_the_closed_output_is_a_fault_and_is_audited()
    {
        var audit = new OperationAuditLog();
        var pipeline = new OperationPipeline(new OperationPipelineOptions { Results = [new AddsAProperty()], Audit = audit });

        var fault = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            pipeline.InvokeAsync(new Notes().List, OperationCaller.Of("ana", ["viewer"], OperationConnection.McpClient, "claude-desktop"), null));

        Assert.Contains("AddsAProperty", fault.Message);
        Assert.Contains("does not fit its schema", fault.Message);
        var entry = Assert.Single(audit.Entries);
        Assert.Equal((OperationAuditOutcomes.Fault, "System.InvalidOperationException"), (entry.Outcome, entry.Message));
    }

    [Fact]
    public async Task A_failure_with_diagnostics_is_audited_as_failed_with_its_target_and_carries_them_to_the_caller()
    {
        var audit = new OperationAuditLog();
        var pipeline = new OperationPipeline(new OperationPipelineOptions { Audit = audit });

        var result = await pipeline.InvokeAsync(new Notes().Remove, OperationCaller.Of("ana", ["author"], OperationConnection.Web), new JsonObject { ["id"] = "x9" });

        var error = result.Error!;
        Assert.Equal((OperationErrorKinds.Failed, "bad_id", 1), (error.Kind, error.Code, error.Diagnostics.Count));
        Assert.Equal(8, error.Diagnostics[0].Column);
        var entry = Assert.Single(audit.Entries);
        Assert.Equal((OperationErrorKinds.Failed, "x9", "That is not a note's id, so nothing was removed."), (entry.Outcome, entry.Target, entry.Message));
    }

    [Fact]
    public async Task A_person_never_reaches_the_rule_stage()
    {
        var pipeline = new OperationPipeline(new OperationPipelineOptions { Rules = [new Always(OperationRuleDecision.Refuse("the rule 'refuse' set for everyone"))] });
        foreach (var connection in new[] { OperationConnection.Web, OperationConnection.CommandLine })
            Assert.True((await pipeline.InvokeAsync(new Notes().Search, OperationCaller.Of("ana", ["viewer"], connection), new JsonObject { ["channel"] = "prod" })).Ok);
    }

    [Fact]
    public async Task A_role_refusal_comes_before_the_rules_and_is_audited()
    {
        var audit = new OperationAuditLog();
        var rules = new RefuseReadsInProd("cloud-model");
        var pipeline = new OperationPipeline(new OperationPipelineOptions { Rules = [rules], Audit = audit });

        var result = await pipeline.InvokeAsync(new Notes().Search, OperationCaller.Of("ana", [], OperationConnection.McpClient, "cloud-model"), new JsonObject { ["channel"] = "prod" });

        Assert.Equal(OperationErrorKinds.Role, result.Error!.Kind);
        Assert.Empty(rules.Asked);
        var entry = Assert.Single(audit.Entries);
        Assert.Equal((OperationErrorKinds.Role, result.Error.Message), (entry.Outcome, entry.Message));
    }

    [Fact]
    public async Task A_rule_that_asks_makes_even_a_read_wait_for_the_person_every_time_and_the_prompt_names_the_rule_and_the_channel()
    {
        var audit = new OperationAuditLog();
        var pipeline = new OperationPipeline(new OperationPipelineOptions { Rules = [new Always(OperationRuleDecision.Ask("the rule 'reads-data: ask' of the MCP client 'desk'"))], Audit = audit });
        var approver = new RecordingApprover(true, false);
        var session = new OperationSession();
        var agent = OperationCaller.Of("ana", ["viewer"], OperationConnection.McpClient, "desk");

        Assert.True((await pipeline.InvokeAsync(new Notes().Search, agent, new JsonObject { ["channel"] = "prod" }, approver, session)).Ok);
        Assert.Equal(OperationErrorKinds.NotApproved, (await pipeline.InvokeAsync(new Notes().Search, agent, new JsonObject { ["channel"] = "prod" }, approver, session)).Error!.Kind);

        Assert.All(approver.Asked, p => Assert.Equal(("prod", "the rule 'reads-data: ask' of the MCP client 'desk'"), (p.Channel, p.Rule)));
        Assert.Equal([OperationApprovals.Approved, OperationApprovals.Denied], audit.Entries.Select(e => e.Approval));
    }

    [Fact]
    public async Task Refuse_wins_over_ask_and_ask_over_allow_whatever_the_order_of_the_stages()
    {
        var refuse = new Always(OperationRuleDecision.Refuse("the rule 'refuse' of the channel prod"));
        var ask = new Always(OperationRuleDecision.Ask("the rule 'ask' of the model provider 'm'"));
        var allow = new Always(OperationRuleDecision.Allow);
        var agent = OperationCaller.Of("ana", ["viewer"], OperationConnection.EmbeddedAgent, "m");

        foreach (var stages in new IOperationRuleStage[][] { [ask, refuse, allow], [allow, refuse, ask] })
        {
            var result = await new OperationPipeline(new OperationPipelineOptions { Rules = stages }).InvokeAsync(new Notes().List, agent, null, new RecordingApprover());
            Assert.Equal("'note list' is refused for ana's agent by the rule 'refuse' of the channel prod. Nothing ran.", result.Error!.Message);
        }
        var asked = new RecordingApprover(true);
        Assert.True((await new OperationPipeline(new OperationPipelineOptions { Rules = [allow, ask] }).InvokeAsync(new Notes().List, agent, null, asked)).Ok);
        Assert.Equal("the rule 'ask' of the model provider 'm'", Assert.Single(asked.Asked).Rule);
    }

    [Fact]
    public async Task A_rule_stage_that_refuses_without_naming_the_rule_or_answers_another_kind_is_a_fault()
    {
        var agent = OperationCaller.Of("ana", ["viewer"], OperationConnection.EmbeddedAgent, "m");
        await Assert.ThrowsAsync<InvalidOperationException>(() => new OperationPipeline(new OperationPipelineOptions { Rules = [new Always(new OperationRuleDecision(OperationRules.Refuse))] }).InvokeAsync(new Notes().List, agent, null));
        await Assert.ThrowsAsync<InvalidOperationException>(() => new OperationPipeline(new OperationPipelineOptions { Rules = [new Always(new OperationRuleDecision("mask", "the rule 'mask'"))] }).InvokeAsync(new Notes().List, agent, null));
    }

    [Fact]
    public async Task The_channel_the_input_names_is_the_callers_channel_for_the_rules_and_the_audit()
    {
        var audit = new OperationAuditLog();
        var rules = new RefuseReadsInProd("m");
        var pipeline = new OperationPipeline(new OperationPipelineOptions { Rules = [rules], Audit = audit });

        await pipeline.InvokeAsync(new Notes().Search, OperationCaller.Of("ana", ["viewer"], OperationConnection.EmbeddedAgent, "m", channel: "dev"), new JsonObject { ["channel"] = "prod" });

        Assert.Equal("prod", Assert.Single(rules.Asked).Channel);
        Assert.Equal("prod", Assert.Single(audit.Entries).Caller.Channel);
    }

    [Fact]
    public void The_catalog_refuses_a_channel_input_the_input_does_not_have()
    {
        var bad = new Operation<NoteListInput, NoteList>("note", "find", "Finds notes", EffectClass.TargetReadOnly, (_, _, _) => Task.FromResult(new NoteList([]))) { ChannelInput = "channel" };
        Assert.Equal("The operation 'note find' says its input names the channel in 'channel', and its input has no text property of that name.", OperationCatalog.Problem(bad));
        Assert.Null(OperationCatalog.Problem(new Notes().Search));
    }

    [Fact]
    public async Task A_queued_step_waits_without_running_and_runs_once_when_called_again_with_the_persons_answer()
    {
        var audit = new OperationAuditLog();
        var pipeline = new OperationPipeline(new OperationPipelineOptions { Audit = audit });
        var agent = OperationCaller.Of("ana", ["author", "viewer"], OperationConnection.McpClient, "desk");
        var notes = new Notes();
        var inbox = new Inbox();

        var waiting = await pipeline.InvokeAsync(notes.Add, agent, new JsonObject { ["title"] = "Q3" }, inbox);

        Assert.Equal((OperationErrorKinds.Pending, "r1"), (waiting.Error!.Kind, waiting.Error.Request));
        Assert.Equal("'note add' waits for ana's approval (request r1). It runs once when they approve it. Nothing ran yet.", waiting.Error.Message);
        Assert.Empty(notes.All);
        Assert.Equal("note add {\"title\":\"Q3\"}  [reads-definitions, writes-definitions]", Assert.Single(inbox.Queued).Preview);
        // reads never wait
        Assert.True((await pipeline.InvokeAsync(notes.List, agent, null, inbox)).Ok);

        // the person approved it: the host calls again with their answer
        var ran = await pipeline.InvokeAsync(notes.Add, agent, new JsonObject { ["title"] = "Q3" }, new RecordingApprover(true));

        Assert.True(ran.Ok);
        Assert.Single(notes.All);
        Assert.Equal([(OperationErrorKinds.Pending, OperationApprovals.Asked), (OperationAuditOutcomes.Ran, null), (OperationAuditOutcomes.Ran, OperationApprovals.Approved)],
            audit.Entries.Select(e => (e.Outcome, e.Approval)));
    }

    private sealed class Inbox : IOperationApprovalQueue
    {
        public List<OperationApprovalPrompt> Queued { get; } = [];

        public Task<string> QueueAsync(OperationApprovalPrompt prompt, CancellationToken cancellation)
        {
            Queued.Add(prompt);
            return Task.FromResult($"r{Queued.Count}");
        }
    }

    [Fact]
    public async Task A_step_approved_once_is_audited_as_approved_earlier()
    {
        var audit = new OperationAuditLog();
        var pipeline = new OperationPipeline(new OperationPipelineOptions { Audit = audit });
        var session = new OperationSession();
        var agent = OperationCaller.Of("ana", ["author"], OperationConnection.McpClient, "desk");
        var notes = new Notes();

        await pipeline.InvokeAsync(notes.Add, agent, new JsonObject { ["title"] = "one" }, new RecordingApprover(true), session);
        await pipeline.InvokeAsync(notes.Add, agent, new JsonObject { ["title"] = "two" }, new RecordingApprover(), session);
        await pipeline.InvokeAsync(notes.Add, OperationCaller.Of("ana", ["author"], OperationConnection.Web), new JsonObject { ["title"] = "three" });

        Assert.Equal([OperationApprovals.Approved, OperationApprovals.Earlier, null], audit.Entries.Select(e => e.Approval));
        Assert.Equal(3, notes.All.Count);
    }

    [Fact]
    public async Task The_install_policys_minimum_and_the_agent_definitions_setting_reach_the_pipeline_through_the_same_resolver_as_the_other_tools()
    {
        var policy = new PromptingPolicy(new Dictionary<Traits, Prompting> { [Traits.ReadsData] = Prompting.Ask }, new Dictionary<string, Prompting>());
        var pipeline = new OperationPipeline(new OperationPipelineOptions { Prompting = OperationPrompting.From(policy, new Dictionary<string, Prompting> { ["note_list"] = Prompting.Ask }) });
        var notes = new Notes();

        // the policy's minimum for reading data asks about a read of data, through an MCP client and the built-in agent alike
        foreach (var connection in new[] { OperationConnection.McpClient, OperationConnection.EmbeddedAgent })
        {
            var approver = new RecordingApprover(true);
            Assert.True((await pipeline.InvokeAsync(notes.Search, OperationCaller.Of("ana", ["viewer"], connection, "m"), new JsonObject { ["channel"] = "dev" }, approver)).Ok);
            Assert.Single(approver.Asked);
        }

        // the agent definition's setting is the built-in agent's; an MCP client has none
        var mcp = new RecordingApprover();
        Assert.True((await pipeline.InvokeAsync(notes.List, OperationCaller.Of("ana", ["viewer"], OperationConnection.McpClient, "m"), null, mcp)).Ok);
        Assert.Empty(mcp.Asked);
        var embedded = new RecordingApprover(true);
        Assert.True((await pipeline.InvokeAsync(notes.List, OperationCaller.Of("ana", ["viewer"], OperationConnection.EmbeddedAgent, "m"), null, embedded)).Ok);
        Assert.Single(embedded.Asked);

        // the same resolver, the same answer: an operation's tool is asked about as an agent tool of the same name and traits would be
        var tool = OperationTools.From([notes.Search], new OperationPipeline(), OperationCaller.Of("ana", ["viewer"], OperationConnection.EmbeddedAgent, "m"), null, new OperationSession()).Single();
        Assert.Equal(PromptingResolver.Resolve(tool, policy, null), OperationPrompting.From(policy)(notes.Search, OperationCaller.Of("ana", ["viewer"], OperationConnection.McpClient, "m")));
    }

    [Fact]
    public async Task An_audit_entry_holds_the_value_of_the_target_input_and_nothing_else_of_the_input()
    {
        var audit = new OperationAuditLog();
        var pipeline = new OperationPipeline(new OperationPipelineOptions { Audit = audit });
        var notes = new Notes();
        var ana = OperationCaller.Of("ana", ["author"], OperationConnection.Web);
        await pipeline.InvokeAsync(notes.Add, ana, new JsonObject { ["title"] = "secret plan" });

        await pipeline.InvokeAsync(notes.Remove, ana, new JsonObject { ["id"] = "n1" });
        await pipeline.InvokeAsync(notes.Remove, ana, new JsonObject { ["id"] = "n9" });
        await pipeline.InvokeAsync(notes.Remove, OperationCaller.Of("bo", ["viewer"], OperationConnection.Web), new JsonObject { ["id"] = "n1" });

        // the add names no target, so its entry holds none of its input (the title); a remove holds the id it acted on, run, failed or refused
        Assert.Equal([null, "n1", "n9", "n1"], audit.Entries.Select(e => e.Target));
        Assert.DoesNotContain(audit.Entries, e => e.ToString().Contains("secret plan", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_refused_call_records_the_target_input_and_nothing_else_of_the_input()
    {
        var audit = new OperationAuditLog();
        var pipeline = new OperationPipeline(new OperationPipelineOptions { Audit = audit, Rules = [new Always(OperationRuleDecision.Refuse("the rule 'refuse' of a test"))] });
        var tag = new Operation<NoteAddInput, Note>("note", "tag", "Tags a note", EffectClass.RepoFilesOnly, (_, _, _) => Task.FromResult(new Note("n1", "t", 0, [], false, "ana")))
        {
            TargetInput = ["title"],
        };
        var vic = OperationCaller.Of("vic", ["viewer"], OperationConnection.Web);
        var ana = OperationCaller.Of("ana", ["author"], OperationConnection.Web);
        var agent = OperationCaller.Of("ana", ["author"], OperationConnection.McpClient, "claude-desktop");

        // Vic holds no role that lets him tag; Ana's input does not fit; her agent's call is refused by a rule
        await pipeline.InvokeAsync(tag, vic, new JsonObject { ["title"] = "Q3", ["tags"] = new JsonArray("secret-tag"), ["priority"] = 41 });
        await pipeline.InvokeAsync(tag, ana, new JsonObject { ["title"] = "Q4", ["priority"] = "secret-priority" });
        await pipeline.InvokeAsync(tag, agent, new JsonObject { ["title"] = "Q5", ["tags"] = new JsonArray("secret-tag") });

        Assert.Equal([(OperationErrorKinds.Role, "Q3"), (OperationErrorKinds.Input, "Q4"), (OperationErrorKinds.Rule, "Q5")], audit.Entries.Select(e => (e.Outcome, e.Target)));
        Assert.All(audit.Entries, e => Assert.Empty(e.Details));
        Assert.DoesNotContain(audit.Entries, e => e.ToString().Contains("secret", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_target_is_the_first_of_the_target_inputs_the_call_gives()
    {
        var audit = new OperationAuditLog();
        var pipeline = new OperationPipeline(new OperationPipelineOptions { Audit = audit });
        var find = new Operation<NoteSearchInput, NoteList>("note", "pick", "Picks notes", EffectClass.RepoFilesOnly, (_, _, _) => Task.FromResult(new NoteList([])))
        {
            TargetInput = ["prefix", "channel"],
        };
        var ana = OperationCaller.Of("ana", ["author"], OperationConnection.Web);

        await pipeline.InvokeAsync(find, ana, new JsonObject { ["channel"] = "prod", ["prefix"] = "Q3" });
        await pipeline.InvokeAsync(find, ana, new JsonObject { ["channel"] = "prod" });

        Assert.Equal(["Q3", "prod"], audit.Entries.Select(e => e.Target));
    }

    [Fact]
    public async Task The_detail_inputs_go_into_the_details_whether_the_call_ran_or_was_refused()
    {
        var audit = new OperationAuditLog();
        var pipeline = new OperationPipeline(new OperationPipelineOptions { Audit = audit });
        var share = new Operation<NoteSearchInput, NoteList>("note", "share", "Shares a channel's notes with a person", EffectClass.RepoFilesOnly, (_, _, _) => Task.FromResult(new NoteList([])))
        {
            TargetInput = ["prefix"],
            DetailInput = ["channel"],
        };

        await pipeline.InvokeAsync(share, OperationCaller.Of("ana", ["author"], OperationConnection.Web), new JsonObject { ["channel"] = "prod", ["prefix"] = "bo" });
        await pipeline.InvokeAsync(share, OperationCaller.Of("vic", ["viewer"], OperationConnection.Web), new JsonObject { ["channel"] = "dev", ["prefix"] = "bo" });

        Assert.Equal([OperationAuditOutcomes.Ran, OperationErrorKinds.Role], audit.Entries.Select(e => e.Outcome));
        Assert.Equal("bo", audit.Entries[0].Target);
        Assert.Equal([["channel 'prod'"], ["channel 'dev'"]], audit.Entries.Select(e => e.Details));
    }

    [Fact]
    public void The_catalog_refuses_a_detail_input_that_is_not_text_or_a_number_or_is_also_a_target()
    {
        var bad = new Operation<NoteAddInput, Note>("note", "tag", "Tags a note", EffectClass.RepoFilesOnly, (_, _, _) => Task.FromResult(new Note("n1", "t", 0, [], false, "ana"))) { DetailInput = ["tags"] };
        Assert.Equal("The operation 'note tag' says its audit details name 'tags', and its input has no text or number property of that name.", OperationCatalog.Problem(bad));
        var both = new Operation<NoteAddInput, Note>("note", "tag", "Tags a note", EffectClass.RepoFilesOnly, (_, _, _) => Task.FromResult(new Note("n1", "t", 0, [], false, "ana"))) { TargetInput = ["title"], DetailInput = ["title"] };
        Assert.Equal("The operation 'note tag' names a detail input twice, or as a target input too.", OperationCatalog.Problem(both));
    }

    [Fact]
    public void The_catalog_refuses_a_target_input_that_is_not_text_or_a_number_or_is_named_twice()
    {
        var tags = new Operation<NoteAddInput, Note>("note", "tag", "Tags a note", EffectClass.RepoFilesOnly, (_, _, _) => Task.FromResult(new Note("n1", "t", 0, [], false, "ana"))) { TargetInput = ["title", "tags"] };
        Assert.Equal("The operation 'note tag' says its input names its target in 'tags', and its input has no text or number property of that name.", OperationCatalog.Problem(tags));
        var twice = new Operation<NoteAddInput, Note>("note", "tag", "Tags a note", EffectClass.RepoFilesOnly, (_, _, _) => Task.FromResult(new Note("n1", "t", 0, [], false, "ana"))) { TargetInput = ["title", "priority", "title"] };
        Assert.Equal("The operation 'note tag' names a target input twice.", OperationCatalog.Problem(twice));
    }

    [Fact]
    public async Task An_operation_that_asks_every_time_asks_an_agent_again_in_the_same_session_and_never_asks_a_person()
    {
        var notes = new Notes();
        var add = new Operation<NoteAddInput, Note>("note", "add", "Adds a note", EffectClass.RepoFilesOnly, notes.Add.Handler as Func<OperationCaller, NoteAddInput, CancellationToken, Task<Note>> ?? throw new InvalidOperationException())
        {
            AsksEveryTime = true,
        };
        var pipeline = new OperationPipeline();
        var session = new OperationSession();
        var approver = new RecordingApprover(true, true, true);
        var agent = OperationCaller.Of("ana", ["author"], OperationConnection.McpClient, "claude-desktop");

        Assert.True((await pipeline.InvokeAsync(add, agent, new JsonObject { ["title"] = "one" }, approver, session)).Ok);
        Assert.True((await pipeline.InvokeAsync(add, agent, new JsonObject { ["title"] = "two" }, approver, session)).Ok);
        // without the mark, the same writes of definitions ask once per session
        Assert.True((await pipeline.InvokeAsync(notes.Add, agent, new JsonObject { ["title"] = "three" }, approver, session)).Ok);
        Assert.True((await pipeline.InvokeAsync(notes.Add, agent, new JsonObject { ["title"] = "four" }, approver, session)).Ok);
        Assert.True((await pipeline.InvokeAsync(add, OperationCaller.Of("ana", ["author"], OperationConnection.Web), new JsonObject { ["title"] = "five" }, approver, session)).Ok);

        Assert.Equal(3, approver.Asked.Count);
    }

    [Fact]
    public async Task A_persons_read_of_definitions_is_not_recorded_and_their_agents_is()
    {
        var audit = new OperationAuditLog();
        var pipeline = new OperationPipeline(new OperationPipelineOptions { Audit = audit });
        var notes = new Notes();

        await pipeline.InvokeAsync(notes.List, OperationCaller.Of("ana", ["viewer"], OperationConnection.Web), null);
        await pipeline.InvokeAsync(notes.List, OperationCaller.Of("ana", ["viewer"], OperationConnection.CommandLine), null);
        await pipeline.InvokeAsync(notes.List, OperationCaller.Of("ana", ["viewer"], OperationConnection.McpClient, "claude-desktop"), null);
        await pipeline.InvokeAsync(notes.Search, OperationCaller.Of("ana", ["viewer"], OperationConnection.Web), new JsonObject { ["channel"] = "prod" });
        await pipeline.InvokeAsync(notes.Add, OperationCaller.Of("ana", ["viewer"], OperationConnection.Web), new JsonObject { ["title"] = "Q3" });

        // the agent's list; the person's read of data; the person's refused change
        Assert.Equal([("note list", OperationConnection.McpClient), ("note search", OperationConnection.Web), ("note add", OperationConnection.Web)],
            audit.Entries.Select(e => (e.Operation, e.Caller.Connection)));
    }

    [Fact]
    public void The_catalog_refuses_a_target_input_the_input_does_not_have()
    {
        var bad = new Operation<NoteListInput, NoteList>("note", "find", "Finds notes", EffectClass.OfflineOnly, (_, _, _) => Task.FromResult(new NoteList([]))) { TargetInput = ["id"] };
        Assert.Equal("The operation 'note find' says its input names its target in 'id', and its input has no text or number property of that name.", OperationCatalog.Problem(bad));
        Assert.Null(OperationCatalog.Problem(new Notes().Remove));
    }

    [Fact]
    public async Task A_failure_carries_the_reason_its_handler_gave_and_a_web_call_is_answered_with_its_status()
    {
        var missing = new Operation<NoteRemoveInput, Removed>("note", "drop", "Drops a note", EffectClass.RepoFilesOnly, (_, input, _) =>
            throw new OperationFailedException($"There is no note '{input.Id}'.") { Reason = OperationFailures.NotFound });
        var result = await new OperationPipeline().InvokeAsync(missing, OperationCaller.Of("ana", ["author"], OperationConnection.Web), new JsonObject { ["id"] = "n9" });

        Assert.Equal((OperationErrorKinds.Failed, OperationFailures.NotFound), (result.Error!.Kind, result.Error.Reason));
        Assert.Equal(404, DbDataKit.Web.Trust.OperationEndpoints.StatusOf(result.Error));
        Assert.Equal(409, DbDataKit.Web.Trust.OperationEndpoints.StatusOf(new OperationError(OperationErrorKinds.Failed, "taken") { Reason = OperationFailures.Conflict }));
        Assert.Equal(422, DbDataKit.Web.Trust.OperationEndpoints.StatusOf(new OperationError(OperationErrorKinds.Failed, "no")));
    }

    [Fact]
    public void A_caller_describes_itself_whole_in_one_line()
    {
        Assert.Equal("ana (roles none) on this server, on the web", OperationCaller.Of("ana", [], OperationConnection.Web).Describe());
        Assert.Equal("bo (roles admin, viewer; groups ops, sales) on app 'orders' in dev, through the built-in agent on the model provider 'local-llm'",
            OperationCaller.Of("bo", ["viewer", "admin"], OperationConnection.EmbeddedAgent, "local-llm", ["sales", "ops"], OperationScope.App("orders"), "dev").Describe());
    }
}
