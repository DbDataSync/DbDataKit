namespace DbDataKit.Operations;

/// <summary>
/// One call as the audit records it: when, which operation, the whole caller (the person, their roles and groups, the scope, the channel, how they connected, the model provider or MCP client), how it
/// ended, the sentence the caller was given for a refusal or a failure, the agent data rule that refused it or asked for it, whether the person was asked, and what it acts on: the objects its needs name
/// and the values of the input properties that name its target and what it acts in (<see cref="Target"/>, <see cref="Details"/>). Nothing else of the input, and never the output: a secret or a row of data has no place in an audit line.
/// </summary>
/// <param name="At">When the call ended.</param>
/// <param name="Operation">The operation's name (<c>note add</c>).</param>
/// <param name="Caller">Who called, as the decision point saw them (with the channel the input named).</param>
/// <param name="Outcome"><see cref="OperationAuditOutcomes.Ran"/>, <see cref="OperationAuditOutcomes.Fault"/>, or the kind of the refusal (<see cref="OperationErrorKinds"/>).</param>
/// <param name="Message">The sentence the caller read for a refusal or a failure; for a fault, the exception's type; null when the call ran.</param>
/// <param name="Rule">The agent data rule that refused the call or asked for it, in words; null when no rule did.</param>
/// <param name="Approval">Whether the person was asked: <see cref="OperationApprovals"/>; null when they were not.</param>
public sealed record OperationAuditEntry(DateTimeOffset At, string Operation, OperationCaller Caller, string Outcome, string? Message, string? Rule, string? Approval)
{
    /// <summary>
    /// What the call acted on: the name of the first object its needs name (<see cref="DbDataKit.Operations.Operation.Needs"/>, <c>sales</c> for a project), or, for an operation whose needs name no
    /// object, the value of the input property the operation names as its target (<see cref="DbDataKit.Operations.Operation.TargetInput"/>), as text (<c>n7</c> for <c>{"id":"n7","title":"Q3"}</c>).
    /// The value is read before the call is decided, so a refused call's entry names it as the entry of one that ran does. Null when there is neither.
    /// </summary>
    public string? Target { get; init; }

    /// <summary>Every object the call's needs name, in their order (<c>project 'sales'</c>); the first is the <see cref="Target"/>.</summary>
    public IReadOnlyList<OperationObject> Objects { get; init; } = [];

    /// <summary>
    /// The rest of what the call acted on, in words: when its needs name an object, the other objects (<c>project 'orders'</c>) and the value of the input property the operation names as its target
    /// (<c>path 'models/orders.sql'</c>); then the values of the input properties the operation names for its details (<see cref="DbDataKit.Operations.Operation.DetailInput"/>, <c>group 'g1'</c>).
    /// Empty for an operation whose needs name no object and that names no detail input.
    /// </summary>
    public IReadOnlyList<string> Details { get; init; } = [];
}

/// <summary>The outcomes of a call besides the kinds of refusal.</summary>
public static class OperationAuditOutcomes
{
    /// <summary>The handler ran and gave an output.</summary>
    public const string Ran = "ran";

    /// <summary>The handler or a result stage threw something other than <see cref="OperationFailedException"/>; the exception went on to the adapter's host.</summary>
    public const string Fault = "fault";
}

/// <summary>What the person said to an agent's step.</summary>
public static class OperationApprovals
{
    public const string Approved = "approved";

    public const string Denied = "denied";

    /// <summary>The step was put in the person's inbox and waits for their answer (<see cref="IOperationApprovalQueue"/>).</summary>
    public const string Asked = "asked";

    /// <summary>The step asks once per session and the person approved it earlier in this one.</summary>
    public const string Earlier = "approved-earlier";
}

/// <summary>Where the pipeline records each call. A host writes it to its own audit store; it is called once per call, after the call ended.</summary>
public interface IOperationAudit
{
    void Record(OperationAuditEntry entry);
}

/// <summary>An audit that keeps its entries in memory (tests, and a host that reads them back itself).</summary>
public sealed class OperationAuditLog : IOperationAudit
{
    private readonly List<OperationAuditEntry> _entries = [];

    public IReadOnlyList<OperationAuditEntry> Entries { get { lock (_entries) return [.. _entries]; } }

    public void Record(OperationAuditEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        lock (_entries) _entries.Add(entry);
    }
}
