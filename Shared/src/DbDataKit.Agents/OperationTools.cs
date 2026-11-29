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
        [.. operations.Select(operation => new AgentTool(operation.ToolName, $"{operation.Summary} [{DbDataKit.Cli.EffectClasses.Describe(operation.Effect)}]", operation.Traits, operation.InputSchema, $"operation {operation.Name}",
            async (arguments, cancellation) =>
            {
                var result = await pipeline.InvokeAsync(operation, caller, arguments, approver, session, cancellation).ConfigureAwait(false);
                return result.Error is { } error ? new ToolOutcome(error.Message, true) : new ToolOutcome(result.Output!.ToJsonString(), false);
            }))];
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
