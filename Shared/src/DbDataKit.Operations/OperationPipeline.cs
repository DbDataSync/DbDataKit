using System.Text.Json;
using System.Text.Json.Nodes;
using DbDataKit.Cli;

namespace DbDataKit.Operations;

/// <summary>What the person is asked before an agent's step runs: the operation, its input, what it may touch, and who asks through what. Every adapter shows the same <see cref="Preview"/>.</summary>
public sealed record OperationApprovalPrompt(string Operation, JsonObject Input, Traits Traits, string Person, OperationConnection Connection, string? Via)
{
    /// <summary>One line the person reads: <c>note add {"title":"Q3"}  [reads-definitions, writes-definitions]</c>.</summary>
    public string Preview => $"{Operation} {Input.ToJsonString(Compact)}  [{string.Join(", ", Traits.Names())}]";

    private static readonly JsonSerializerOptions Compact = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
}

/// <summary>Asks the person whether an agent's step may run: the MCP client's own prompt, the console's inbox or chat, a test's script.</summary>
public interface IOperationApprover
{
    Task<ApprovalDecision> AskAsync(OperationApprovalPrompt prompt, CancellationToken cancellation);
}

/// <summary>One conversation or MCP session: what the person approved once for the rest of it (a step whose setting is ask once).</summary>
public sealed class OperationSession
{
    private readonly HashSet<string> _approvedOnce = new(StringComparer.Ordinal);

    internal bool WasApproved(string operation) { lock (_approvedOnce) return _approvedOnce.Contains(operation); }

    internal void Approved(string operation) { lock (_approvedOnce) _approvedOnce.Add(operation); }
}

/// <summary>Why a call gave no output. <see cref="Kind"/> is one of <see cref="OperationErrorKinds"/>; <see cref="Message"/> is the sentence every adapter gives the caller.</summary>
public sealed record OperationError(string Kind, string Message);

public static class OperationErrorKinds
{
    /// <summary>The input does not fit the operation's schema. Nothing ran.</summary>
    public const string Input = "input";

    /// <summary>The caller does not hold the role the operation needs. Nothing ran.</summary>
    public const string Role = "role";

    /// <summary>The person did not approve the agent's step. Nothing ran.</summary>
    public const string NotApproved = "not-approved";

    /// <summary>The agent's step needs the person's approval and nobody can be asked. Nothing ran.</summary>
    public const string NoApprover = "no-approver";

    /// <summary>The operation ran and the answer is no, or it could not do what was asked (<see cref="OperationFailedException"/>).</summary>
    public const string Failed = "failed";
}

/// <summary>The answer to one call: the output (as JSON with the operation's output schema, and as the typed value) or the error.</summary>
public sealed record OperationResult(JsonObject? Output, object? Value, OperationError? Error)
{
    public bool Ok => Error is null;

    public static OperationResult Refused(string kind, string message) => new(null, null, new OperationError(kind, message));
}

/// <summary>
/// The one path every adapter calls an operation through. The decision point is here and nowhere else: it compares the role the operation names with the caller's role names, checks the input against
/// the operation's schema, and, when an agent makes the call, asks the person as the operation's traits say (reads do not ask, writes of definitions ask once per session, writes of data, structure
/// changes, deletes, outward and elevated steps ask every time). Only then does the handler run. A refusal says why in a sentence that is the same whichever adapter the call came through.
/// </summary>
/// <param name="prompting">When an agent's step is asked about, by its traits; null uses the traits table of the approval gates (<see cref="McpGate.Default"/>).</param>
public sealed class OperationPipeline(Func<Traits, Prompting>? prompting = null)
{
    /// <summary>Runs one call.</summary>
    /// <param name="operation">The operation.</param>
    /// <param name="caller">Who calls, made by the adapter.</param>
    /// <param name="input">The input as JSON; null is an empty object.</param>
    /// <param name="approver">Asks the person when an agent's step needs it; null means nobody can be asked, so such a step is refused.</param>
    /// <param name="session">The conversation or MCP session, for steps approved once; null asks every time.</param>
    /// <param name="cancellation">Stops the handler.</param>
    public async Task<OperationResult> InvokeAsync(Operation operation, OperationCaller caller, JsonNode? input, IOperationApprover? approver = null, OperationSession? session = null, CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentNullException.ThrowIfNull(caller);

        if (!caller.Roles.Contains(operation.Role))
            return OperationResult.Refused(OperationErrorKinds.Role,
                $"'{operation.Name}' needs the role '{operation.Role}', and {caller.Person} holds {(caller.Roles.Count == 0 ? "no role" : string.Join(", ", caller.Roles.Order(StringComparer.Ordinal)))} here. Nothing ran.");

        if (input is not null and not JsonObject)
            return OperationResult.Refused(OperationErrorKinds.Input, $"The input of '{operation.Name}' is a JSON object. Nothing ran.");
        var given = (JsonObject?)input?.DeepClone() ?? new JsonObject();
        if (operation.CheckInput(given) is { Count: > 0 } problems)
            return OperationResult.Refused(OperationErrorKinds.Input, $"The input of '{operation.Name}' does not fit its schema: {string.Join("; ", problems)}. Nothing ran.");
        object typed;
        try { typed = operation.ReadInput(given); }
        catch (OperationInputException ex) { return OperationResult.Refused(OperationErrorKinds.Input, $"{ex.Message} Nothing ran."); }
        catch (JsonException ex) { return OperationResult.Refused(OperationErrorKinds.Input, $"The input of '{operation.Name}' could not be read: {ex.Message} Nothing ran."); }

        if (caller.IsAgent)
        {
            var setting = (prompting ?? McpGate.Default)(operation.Traits);
            if (setting == Prompting.Ask || (setting == Prompting.AskOnce && session?.WasApproved(operation.Name) != true))
            {
                if (approver is null)
                    return OperationResult.Refused(OperationErrorKinds.NoApprover, $"'{operation.Name}' needs {caller.Person}'s approval when an agent asks for it, and there is no way to ask them here. Nothing ran.");
                var decision = await approver.AskAsync(new OperationApprovalPrompt(operation.Name, (JsonObject)given.DeepClone(), operation.Traits, caller.Person, caller.Connection, caller.Via), cancellation).ConfigureAwait(false);
                if (!decision.Approved)
                    return OperationResult.Refused(OperationErrorKinds.NotApproved, $"{caller.Person} did not approve '{operation.Name}'{(string.IsNullOrWhiteSpace(decision.Note) ? "" : $" ({decision.Note})")}. Nothing ran and nothing changed.");
                if (setting == Prompting.AskOnce) session?.Approved(operation.Name);
            }
        }

        object value;
        try { value = await operation.RunAsync(caller, typed, cancellation).ConfigureAwait(false); }
        catch (OperationFailedException ex) { return OperationResult.Refused(OperationErrorKinds.Failed, ex.Message); }

        var output = JsonSerializer.SerializeToNode(value, operation.OutputType, OperationJson.Options) as JsonObject
            ?? throw new InvalidOperationException($"The output of '{operation.Name}' is not a JSON object.");
        return new OperationResult(output, value, null);
    }
}
