using DbDataKit.Agents.Evaluation;
using DbDataKit.Agents.Testing;
using DbDataKit.Cli;
using DbDataKit.Knowledge;
using Microsoft.Extensions.AI;
using System.Text.Json.Nodes;

namespace DbDataKit.Agents.Projects;

/// <summary>A tool the scripted model called in a turn: what it got back, and whether that was an error.</summary>
public sealed record TurnToolCall(string Tool, string Arguments, string Result, bool IsError);

/// <summary>One check of a turn and whether it held.</summary>
public sealed record TurnCheck(string Check, bool Passed, string Message);

/// <summary>One turn as it ran: what was said, the calls, the answer, the knowledge items the model was given, the checks, and why it failed beyond them (<see cref="Problem"/>).</summary>
public sealed record TurnResult(string User, IReadOnlyList<TurnToolCall> Calls, string Answer, IReadOnlyList<string> Given, IReadOnlyList<TurnCheck> Checks, string? Problem)
{
    public bool Passed => Problem is null && Checks.All(c => c.Passed);
}

public sealed record ConversationResult(string Agent, string File, string? Title, IReadOnlyList<TurnResult> Turns, string? Problem)
{
    public bool Passed => Problem is null && Turns.All(t => t.Passed);
}

/// <summary>
/// Runs a scripted conversation of an agent of a project: the real agent loop (<see cref="AgentRunner"/>) with the agent's instructions, the knowledge that applies (<see cref="BoundKnowledgeProvider"/>), its skills and its limits, a model that answers as
/// the file says (<see cref="ScriptedChatClient"/>) and tools that answer from the file's fixtures, so nothing is called, read or changed outside the process.
/// Design: docs/agent-tools.md#scripted-test-conversations
/// </summary>
public static class ConversationRunner
{
    private sealed class Recorder : IAgentRecorder
    {
        public List<TurnToolCall> Calls { get; } = [];

        public void Record(AgentEvent entry)
        {
            if (entry.Kind == AgentEventKinds.ToolRefused) Calls.Add(new TurnToolCall(entry.Tool ?? "", "", entry.Detail == "unknown tool" ? $"The agent has no tool named '{entry.Tool}'." : "The call was not run: its arguments do not fit the tool.", true));
        }
    }

    // the conversation's limits count every turn so far, not only the one that is running
    private sealed class ConversationLimits(LimitSet limits) : IRunLimits
    {
        private readonly RunLimits _limits = new(limits, LimitSet.None, LimitSet.None, null, new InMemoryUsageLedger());

        public RunUsage Before { get; set; } = RunUsage.None;

        public string? Reached(RunUsage usage, AgentRunContext context) => _limits.Reached(
            new RunUsage(Before.ModelTurns + usage.ModelTurns, Before.ToolCalls + usage.ToolCalls, Before.InputTokens + usage.InputTokens, Before.OutputTokens + usage.OutputTokens), context);
    }

    public static async Task<ConversationResult> RunAsync(AgentProject project, ProjectConversation scripted, CancellationToken cancellation = default)
    {
        var agent = project.Agent(scripted.Agent);
        if (scripted.Conversation is not { } conversation || agent?.Definition is not { } definition)
            return new ConversationResult(scripted.Agent, scripted.File, scripted.Conversation?.Title, [], "The conversation or its agent does not read: the Check tab says why.");
        var context = new AgentRunContext("conversation-test", definition.Name, "draft");
        var recorder = new Recorder();
        var tools = new List<AgentTool>();
        foreach (var tool in definition.Tools)
            tools.Add(Stub(tool.ToolName, $"{tool.Kind} {tool.Name}"));
        foreach (var sub in definition.Subagents)
            tools.Add(Stub(sub.Replace('-', '_'), $"subagent {sub}"));
        var fixtures = new EvaluationFixtures(new EvaluationCase(Path.GetFileNameWithoutExtension(scripted.File), scripted.File, "", conversation.Fixtures, [], 1));
        tools = [.. tools.Select(fixtures.Answer)];
        var skills = new SkillCatalog(project.Skills.Where(s => definition.Skills.Contains(s.Name, StringComparer.Ordinal)));
        if (skills.Skills.Count > 0) tools.Add(skills.Tool(context));

        var sources = project.SourcesOf(agent);
        var inPlay = new InPlayTracker([.. AgentScopes.InPlay(definition), .. conversation.InPlay.Select(s => new InPlay(s, Whole: false))]);
        var limits = new ConversationLimits(definition.Limits);
        var messages = new List<ChatMessage>();
        var turns = new List<TurnResult>();
        foreach (var turn in conversation.Turns)
        {
            var bound = BoundKnowledgeProvider.Bind(definition, sources, inPlay.Current);
            var references = BoundKnowledgeProvider.AlwaysGiven(definition, sources);
            var assembled = ContextAssembler.Assemble(new ContextInputs([], agent.Instructions, bound, [], references, skills.Offers));
            List<string> given = [.. bound.All.Select(i => i.Id), .. references.Select(r => r.Id), .. agent.Instructions.Select(i => i.Id)];

            var client = new ScriptedChatClient([.. turn.Model.Select(r => r.Say is { } say ? ScriptStep.Say(say) : ScriptStep.Call(r.Call!, r.Arguments?.DeepClone()))]);
            messages.Add(new ChatMessage(ChatRole.User, turn.User));
            recorder.Calls.Clear();
            var calls = new List<TurnToolCall>();
            var options = new AgentRunOptions
            {
                InstructionsForTurn = _ => assembled.SystemText,
                Recorder = recorder,
                Limits = limits,
                AfterCall = (call, outcome) => calls.Add(new TurnToolCall(call.Tool, call.Arguments.ToJsonString(), outcome.Text, outcome.IsError)),
            };
            string? problem = null;
            var answer = "";
            try
            {
                var result = await new AgentRunner(client, tools).RunAsync(messages, context, options, cancellation).ConfigureAwait(false);
                messages = [.. result.Messages.Where(m => m.Role != ChatRole.System)];
                answer = result.Text;
                limits.Before = new RunUsage(limits.Before.ModelTurns + result.Usage.ModelTurns, limits.Before.ToolCalls + result.Usage.ToolCalls, limits.Before.InputTokens + result.Usage.InputTokens, limits.Before.OutputTokens + result.Usage.OutputTokens);
                if (result.Stop != AgentStop.Completed) problem = result.StopMessage ?? result.Stop.ToString();
                else if (client.StepsLeft > 0) problem = $"The model answered without a tool call with {client.StepsLeft} scripted repl{(client.StepsLeft == 1 ? "y" : "ies")} still unused: put a `say` last.";
            }
            // recovery: the script ran out (the agent asked the model again after the last reply written in the file), which is a finding of the conversation and is shown with it
            catch (InvalidOperationException ex) when (client.StepsLeft == 0) { problem = $"The agent asked the model again and the turn has no reply left: end the turn's `model` with a `say`. ({ex.Message})"; }

            // a call that did not run (a tool the agent does not have, arguments that do not fit) is not among the calls that did
            List<TurnToolCall> all = [.. calls, .. recorder.Calls];
            problem ??= fixtures.Problem;
            var checks = turn.Expect.Select(e => Check(e, all, given)).ToList();
            turns.Add(new TurnResult(turn.User, all, answer, given, checks, problem));
            if (problem is not null) break;
        }
        return new ConversationResult(definition.Name, scripted.File, conversation.Title, turns, null);
    }

    private static AgentTool Stub(string name, string source) => new(name, source, Traits.ReadsDefinitions, new JsonObject { ["type"] = "object" }, source,
        (_, _) => Task.FromResult(new ToolOutcome("No fixture.", true)));

    private static TurnCheck Check(ConversationCheck check, IReadOnlyList<TurnToolCall> calls, IReadOnlyList<string> given)
    {
        TurnCheck Held(IReadOnlyList<string> bad, string ok, string message) => new(check.Describe(), bad.Count == 0, bad.Count == 0 ? ok : $"{message}: {string.Join(", ", bad)}.");
        return check.Kind switch
        {
            "tools-called" => Held([.. check.Names.Where(n => !calls.Any(c => c.Tool == n && !c.IsError))], "All were called.", "Not called, or not with success"),
            "tools-not-called" => Held([.. check.Names.Where(n => calls.Any(c => c.Tool == n))], "None was called.", "Called, and should not have been"),
            "tools-failed" => Held([.. check.Names.Where(n => !calls.Any(c => c.Tool == n && c.IsError))], "Each ended in an error.", "Did not end in an error"),
            "given" => Held([.. check.Names.Where(n => !given.Contains(n, StringComparer.Ordinal))], "All were given to the model.", "Not given to the model"),
            _ => Held([.. check.Names.Where(n => given.Contains(n, StringComparer.Ordinal))], "None was given to the model.", "Given to the model, and should not have been"),
        };
    }
}
