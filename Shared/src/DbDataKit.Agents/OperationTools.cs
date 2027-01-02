using DbDataKit.Cli;
using System.Text.Json.Nodes;
using DbDataKit.Operations;

namespace DbDataKit.Agents;

/// <summary>
/// Operations as an agent's tools: each tool has the operation's tool name, summary, traits and input schema, and a call goes through <see cref="OperationPipeline"/> as the person the agent acts for. The
/// pipeline asks the person about a step as the operation's traits say (with the approver given), so a run that uses these tools is given no <see cref="AgentRunOptions.Gate"/> for them:
/// the same step would be asked about twice.
/// </summary>
public static class OperationTools
{
    /// <param name="operations">The operations offered.</param>
    /// <param name="pipeline">The path every call goes through.</param>
    /// <param name="caller">The person the agent acts for, with <see cref="OperationConnection.EmbeddedAgent"/> and the model provider it runs on.</param>
    /// <param name="approver">Asks the person (the chat's prompt); null for an unattended run, where a step that needs a person is refused.</param>
    /// <param name="session">The conversation, for steps approved once.</param>
    public static IReadOnlyList<AgentTool> From(IEnumerable<Operation> operations, OperationPipeline pipeline, OperationCaller caller, IOperationApprover? approver, OperationSession session) =>
        From(operations, pipeline, _ => caller, approver, session);

    /// <summary>
    /// The same, with the caller made for each call: the person as they are at that moment (their role, their account enabled), on the server of the operation, with the model provider that answered the
    /// turn that asked for the call.
    /// </summary>
    public static IReadOnlyList<AgentTool> From(IEnumerable<Operation> operations, OperationPipeline pipeline, Func<Operation, OperationCaller> caller, IOperationApprover? approver, OperationSession session)
    {
        ArgumentNullException.ThrowIfNull(pipeline);
        ArgumentNullException.ThrowIfNull(caller);
        return [.. operations.Select(operation => Tool(operation, async (arguments, cancellation) =>
        {
            var result = await pipeline.InvokeAsync(operation, caller(operation), arguments, approver, session, cancellation, () => caller(operation)).ConfigureAwait(false);
            return result.Error is { } error ? new ToolOutcome(error.Text, true) : new ToolOutcome(result.Output!.ToJsonString(), false);
        }))];
    }

    /// <summary>
    /// The operations as tools that are only described, never run: what a screen or <c>agent check</c> reads of an agent's tools (their names, traits, schemas and what each asks) when no conversation is
    /// in progress. A call of one is an error that says so.
    /// </summary>
    public static IReadOnlyList<AgentTool> Described(IEnumerable<Operation> operations) =>
        [.. operations.Select(operation => Tool(operation, (_, _) => Task.FromResult(new ToolOutcome($"'{operation.Name}' is only described here and does not run outside a conversation.", true))))];

    private static AgentTool Tool(Operation operation, Func<JsonObject, CancellationToken, Task<ToolOutcome>> invoke) =>
        new(operation.ToolName, $"{operation.Summary} [{DbDataKit.Cli.EffectClasses.Describe(operation.Effect)}]", operation.Traits, operation.InputSchema, $"operation {operation.Name}", invoke)
        {
            // the pipeline asks the person; the gate of the run leaves the tool alone, and the reports of what each tool asks show an operation that asks every time as such
            AsksItself = true,
            DeclaredPrompting = operation.AsksEveryTime ? DbDataKit.Cli.Prompting.Ask : null,
        };

    /// <summary>
    /// The person's prompt of a conversation (<see cref="IApprover"/>, the console's chat and inbox) as the approver an <see cref="OperationPipeline"/> asks: the step is shown with the operation's name, its
    /// input and traits, and the ask and the answer are recorded with the conversation's other events.
    /// </summary>
    /// <param name="approver">The conversation's approver.</param>
    /// <param name="context">The person, the agent and the conversation.</param>
    /// <param name="recorder">Where the ask and the answer are recorded; null records nothing.</param>
    public static IOperationApprover Approver(IApprover approver, AgentRunContext context, IAgentRecorder? recorder = null)
    {
        ArgumentNullException.ThrowIfNull(approver);
        ArgumentNullException.ThrowIfNull(context);
        return new ConversationApprover(approver, context, recorder);
    }

    private sealed class ConversationApprover(IApprover approver, AgentRunContext context, IAgentRecorder? recorder) : IOperationApprover
    {
        public async Task<ApprovalDecision> AskAsync(OperationApprovalPrompt prompt, CancellationToken cancellation)
        {
            var tool = prompt.Operation.Replace(' ', '_').Replace('-', '_');
            var asked = new ApprovalPrompt(tool, $"operation {prompt.Operation}", prompt.Input, prompt.Traits, context.Person, context.Agent, context.AgentVersion);
            Record(AgentEventKinds.Asked, tool, prompt.Rule is null ? asked.Preview : $"{asked.Preview} (asked by {prompt.Rule})");
            var decision = await approver.AskAsync(asked, cancellation).ConfigureAwait(false);
            Record(decision.Approved ? AgentEventKinds.Approved : AgentEventKinds.Denied, tool, decision.Note);
            return decision;
        }

        private void Record(string kind, string tool, string? detail) => recorder?.Record(new AgentEvent(DateTimeOffset.UtcNow, kind, context, 0, tool, detail));
    }
}

/// <summary>
/// The prompting of an <see cref="OperationPipeline"/> from the same three layers an agent's other tools are asked by (<see cref="PromptingResolver"/>): the operation's traits, the install policy's minimum
/// per trait and its setting for the tool by name, and the agent definition's setting for the tool. The strictest applies, so an operation is asked about at least as often as the policy says, whether an
/// MCP client or the built-in agent calls it.
/// </summary>
public static class OperationPrompting
{
    /// <param name="policy">The install policy's prompting part (<see cref="AgentPolicy.Prompting"/>).</param>
    /// <param name="agentSettings">The agent definition's settings by tool name, read for the built-in agent's calls only (an MCP client has no agent definition); null when there is none.</param>
    public static Func<Operation, OperationCaller, DbDataKit.Cli.Prompting> From(PromptingPolicy policy, IReadOnlyDictionary<string, DbDataKit.Cli.Prompting>? agentSettings = null)
    {
        ArgumentNullException.ThrowIfNull(policy);
        return (operation, caller) => PromptingResolver.Resolve(operation.ToolName, operation.Traits, null, policy,
            caller.Connection == OperationConnection.EmbeddedAgent && agentSettings is not null && agentSettings.TryGetValue(operation.ToolName, out var setting) ? setting : null);
    }
}
