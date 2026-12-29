using System.Text.Json;
using DbDataKit.Agents.Projects;

namespace DbDataKit.Agents.Tests;

/// <summary>An agent project read from its files, its scripted conversations run with no model, and which agents a knowledge item reaches.</summary>
public sealed class AgentProjectTests
{
    private const string Definition = """
        agent: 1
        name: helper
        audience: back-end
        model: {slot: default}
        instructions: [instructions.md]
        skills: [lookup]
        tools:
          - command: user list
        scopes:
          semantic-models: [Sales]
        """;

    private const string Instruction = """
        ---
        knowledge: 1
        title: Name people by their name
        role: instruction
        owner: administrators
        ---
        Call a person by their name.
        """;

    private static Dictionary<string, string> Files(string conversation, string definition = Definition) => new(StringComparer.Ordinal)
    {
        ["agents/helper/agent.yml"] = definition,
        ["agents/helper/instructions.md"] = "Answer about people.",
        ["skills/lookup/SKILL.md"] = "---\nname: lookup\ndescription: How to look people up.\n---\nUse user_list.\n",
        ["knowledge/naming.md"] = Instruction,
        ["agents/helper/tests/conversations/who.yml"] = conversation,
    };

    private const string Passing = """
        conversation: 1
        title: Who can sign in
        fixtures:
          user_list: {users: [{name: Ana}]}
        turns:
          - user: Who can sign in?
            model:
              - call: skill_load
                with: {name: lookup}
              - call: user_list
              - say: Ana can.
            expect:
              - tools-called: [user_list, skill_load]
              - given: [naming.md, instructions.md]
          - user: And who else?
            model:
              - say: Nobody else.
            expect:
              - tools-not-called: user_list
        """;

    private static async Task<ConversationResult> Run(Dictionary<string, string> files)
    {
        var project = AgentProject.Read(files);
        Assert.Empty(project.Diagnostics);
        return await ConversationRunner.RunAsync(project, project.Conversations.Single());
    }

    [Theory]
    [InlineData("knowledge/naming.md", true)]
    [InlineData("knowledge/deep/x.md", true)]
    [InlineData("agents/helper/knowledge/deep/x.md", true)]
    [InlineData("knowledge/README.md", false)]
    [InlineData("knowledge/readme.md", false)]
    [InlineData("knowledge/_index.md", false)]
    [InlineData("knowledge/notes.MD", false)]
    [InlineData("knowledge/readme.md.bak.md", true)]
    [InlineData("agents/helper/instructions.md", false)]
    [InlineData("skills/x/SKILL.md", false)]
    [InlineData("other/knowledge/x.md", false)]
    public void A_knowledge_item_s_file_is_a_Markdown_file_under_a_knowledge_folder(string path, bool expected) =>
        Assert.Equal(expected, AgentProject.IsKnowledgeFile(path));

    [Fact]
    public async Task A_scripted_conversation_runs_the_agent_loop_with_no_model_and_passes()
    {
        var result = await Run(Files(Passing));

        Assert.True(result.Passed, JsonSerializer.Serialize(result));
        Assert.Equal(2, result.Turns.Count);
        Assert.Equal("Ana can.", result.Turns[0].Answer);
        Assert.Equal(["skill_load", "user_list"], result.Turns[0].Calls.Select(c => c.Tool));
        Assert.Contains("Ana", result.Turns[0].Calls[1].Result);
        Assert.Equal(["naming.md", "instructions.md"], result.Turns[0].Given);
    }

    [Fact]
    public async Task A_call_of_a_tool_the_agent_does_not_have_fails_the_check_that_expects_it_and_passes_tools_failed()
    {
        var result = await Run(Files("""
            conversation: 1
            turns:
              - user: Change Olga.
                model:
                  - call: user_update
                  - say: I cannot.
                expect:
                  - tools-called: user_update
                  - tools-failed: user_update
            """));

        var turn = result.Turns.Single();
        Assert.False(turn.Passed);
        Assert.Equal([false, true], turn.Checks.Select(c => c.Passed));
        Assert.Equal("The agent has no tool named 'user_update'.", turn.Calls.Single().Result);
    }

    [Fact]
    public async Task A_tool_with_no_fixture_and_a_script_without_a_last_answer_fail_the_turn_saying_why()
    {
        var missing = await Run(Files("conversation: 1\nturns:\n  - user: Who?\n    model:\n      - call: user_list\n      - say: Unknown.\n"));
        Assert.Contains("gives no fixture for it", missing.Turns.Single().Problem);

        var short_ = await Run(Files("conversation: 1\nfixtures: {user_list: none}\nturns:\n  - user: Who?\n    model:\n      - call: user_list\n"));
        Assert.Contains("no reply left", short_.Turns.Single().Problem);

        var long_ = await Run(Files("conversation: 1\nturns:\n  - user: Who?\n    model:\n      - say: A.\n      - say: B.\n"));
        Assert.Contains("still unused", long_.Turns.Single().Problem);
    }

    [Fact]
    public async Task The_definitions_limits_count_the_whole_conversation_and_an_in_play_subject_brings_its_instruction()
    {
        var files = Files("""
            conversation: 1
            in-play: [semantic-model:Margin]
            turns:
              - user: One?
                model: [{say: A.}]
                expect:
                  - given: margin.md
              - user: Two?
                model: [{say: B.}]
            """, Definition + "\nlimits: {turns: 1}");
        files["knowledge/margin.md"] = "---\nknowledge: 1\ntitle: Margin\nrole: instruction\nowner: administrators\nabout:\n  - semantic-model: Margin\n---\nMargin is net.\n";

        var result = await Run(files);

        Assert.True(result.Turns[0].Passed, result.Turns[0].Checks[0].Message);
        Assert.Contains("limit", result.Turns[1].Problem);
    }

    [Fact]
    public void What_the_project_names_and_lacks_is_a_diagnostic_with_its_file()
    {
        var files = Files("conversation: 2\nturns: []\n", Definition.Replace("name: helper", "name: other").Replace("skills: [lookup]", "skills: [gone]\nsubagents: [missing]"));
        files.Remove("agents/helper/instructions.md");

        var found = AgentProject.Read(files).Diagnostics;

        Assert.Contains(found, d => d.Message.Contains("says its name is `other`", StringComparison.Ordinal) && d.Path == "agents/helper/agent.yml");
        Assert.Contains(found, d => d.Message.Contains("instruction file `instructions.md`", StringComparison.Ordinal));
        Assert.Contains(found, d => d.Message.Contains("skill `gone`", StringComparison.Ordinal));
        Assert.Contains(found, d => d.Message.Contains("subagent `missing`", StringComparison.Ordinal));
        Assert.Contains(found, d => d.Code == ScriptedConversationLoader.BadConversation && d.Message.Contains("format 2", StringComparison.Ordinal));
        Assert.Contains(AgentProject.Read(new Dictionary<string, string>()).Diagnostics, d => d.Code == AgentProject.BadProject && d.Message.Contains("no agent", StringComparison.Ordinal));
    }

    [Fact]
    public void A_conversation_with_a_wrong_check_is_refused_at_its_line_naming_the_near_one()
    {
        var loaded = ScriptedConversationLoader.Load("conversation: 1\nturns:\n  - user: Hi\n    model: [{say: a}]\n    expect:\n      - tools-caled: x\n", "who.yml");

        var d = Assert.Single(loaded.Diagnostics);
        Assert.Equal(6, d.Line);
        Assert.Contains("Did you mean `tools-called`?", d.Message);
    }

    [Theory]
    [InlineData("role: instruction", "", KnowledgeReach.Given)]
    [InlineData("role: instruction", "about:\n  - semantic-model: Sales", KnowledgeReach.Given)]
    [InlineData("role: instruction", "about:\n  - semantic-model: Finance", KnowledgeReach.None)]
    [InlineData("role: guardrail", "about:\n  - connection: erp", KnowledgeReach.InPlay)]
    [InlineData("role: instruction", "for: {audience: front-end}", KnowledgeReach.None)]
    [InlineData("role: instruction", "for: {agent: other}", KnowledgeReach.None)]
    [InlineData("role: reference", "", KnowledgeReach.Search)]
    public void An_item_reaches_an_agent_as_its_turn_would_give_it(string role, string extra, string reach)
    {
        var files = Files(Passing);
        files["knowledge/item.md"] = $"---\nknowledge: 1\ntitle: T\n{role}\nowner: administrators\n{extra}\n---\nText.\n";
        var project = AgentProject.Read(files);

        var found = KnowledgeReach.Of(project.Knowledge.Single(i => i.Id == "item.md"), project.Agents.Single().Definition!, AgentProject.ProjectSource);

        Assert.Equal(reach, found.Reach);
    }

    [Fact]
    public void The_schema_names_the_keys_the_reader_reads()
    {
        using var schema = JsonDocument.Parse(ScriptedConversationLoader.Schema());
        var properties = schema.RootElement.GetProperty("properties");
        Assert.Equal(ScriptedConversationLoader.Keys, properties.EnumerateObject().Select(p => p.Name));
        var turn = properties.GetProperty("turns").GetProperty("items").GetProperty("properties");
        Assert.Equal(ScriptedConversationLoader.TurnKeys, turn.EnumerateObject().Select(p => p.Name));
        Assert.Equal(ScriptedConversationLoader.ReplyKeys, turn.GetProperty("model").GetProperty("items").GetProperty("properties").EnumerateObject().Select(p => p.Name));
        Assert.Equal(ScriptedConversationLoader.CheckKinds, turn.GetProperty("expect").GetProperty("items").GetProperty("properties").EnumerateObject().Select(p => p.Name));
    }
}
