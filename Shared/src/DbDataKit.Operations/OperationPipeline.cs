using System.Text.Json;
using System.Text.Json.Nodes;
using DbDataKit.Cli;

namespace DbDataKit.Operations;

/// <summary>What the person is asked before an agent's step runs: the operation, its input, what it may touch, and who asks through what. Every adapter shows the same <see cref="Preview"/>.</summary>
public sealed record OperationApprovalPrompt(string Operation, JsonObject Input, Traits Traits, string Person, OperationConnection Connection, string? Via)
{
    /// <summary>The channel the step acts in, when it has one, so the person sees a step in <c>prod</c> as such.</summary>
    public string? Channel { get; init; }

    /// <summary>The agent data rule that asks for this step, in words, when a rule (not the traits) is why the person is asked; null otherwise.</summary>
    public string? Rule { get; init; }

    /// <summary>One line the person reads: <c>note add {"title":"Q3"}  [reads-definitions, writes-definitions]</c>.</summary>
    public string Preview => $"{Operation} {Input.ToJsonString(Compact)}  [{string.Join(", ", Traits.Names())}]";

    private static readonly JsonSerializerOptions Compact = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
}

/// <summary>Asks the person whether an agent's step may run: the MCP client's own prompt, the console's inbox or chat, a test's script.</summary>
public interface IOperationApprover
{
    Task<ApprovalDecision> AskAsync(OperationApprovalPrompt prompt, CancellationToken cancellation);
}

/// <summary>
/// An approver that does not wait for the answer: it puts the agent's step where the person answers it later (an inbox) and gives the request's id. The pipeline then ends the call as
/// <see cref="OperationErrorKinds.Pending"/>, and nothing runs. Once the person approved, the host calls the operation again with an approver that gives their answer, so the step runs once, with the
/// roles and rules as they are then. A transport that cannot hold a call open while the person decides (MCP over plain HTTP posts) uses it.
/// </summary>
public interface IOperationApprovalQueue : IOperationApprover
{
    /// <summary>Puts the step where the person answers it and returns the request's id, as the agent asks about it later.</summary>
    Task<string> QueueAsync(OperationApprovalPrompt prompt, CancellationToken cancellation);

    /// <summary>A queue is never asked to wait: the pipeline queues the step instead.</summary>
    Task<ApprovalDecision> IOperationApprover.AskAsync(OperationApprovalPrompt prompt, CancellationToken cancellation) =>
        throw new NotSupportedException("An approval queue does not wait for the person: the pipeline queues the step with QueueAsync.");
}

/// <summary>One conversation or MCP session: what the person approved once for the rest of it (a step whose setting is ask once).</summary>
public sealed class OperationSession
{
    private readonly HashSet<string> _approvedOnce = new(StringComparer.Ordinal);

    internal bool WasApproved(string operation) { lock (_approvedOnce) return _approvedOnce.Contains(operation); }

    internal void Approved(string operation) { lock (_approvedOnce) _approvedOnce.Add(operation); }
}

/// <summary>Why a call gave no output. <see cref="Kind"/> is one of <see cref="OperationErrorKinds"/>; <see cref="Message"/> is the sentence every adapter gives the caller.</summary>
public sealed record OperationError(string Kind, string Message)
{
    /// <summary>For a failure (<see cref="OperationErrorKinds.Failed"/>), the reason the handler gave (<see cref="OperationFailures"/>); null otherwise.</summary>
    public string? Reason { get; init; }

    /// <summary>For a failure, the short word the handler gave it (<see cref="OperationFailedException.Code"/>); null otherwise.</summary>
    public string? Code { get; init; }

    /// <summary>For a failure, the problems the handler found in what the input gave, each with its line (<see cref="OperationFailedException.Diagnostics"/>); empty otherwise.</summary>
    public IReadOnlyList<OperationDiagnostic> Diagnostics { get; init; } = [];

    /// <summary>For a failure, the data of the operation's own shape it carries (<see cref="OperationFailedException.Details"/>); null otherwise.</summary>
    public JsonObject? Details { get; init; }

    /// <summary>
    /// What a reader of text is given: the <see cref="Message"/>, then each of the <see cref="Diagnostics"/> on a line of its own (<see cref="OperationDiagnostic.ToString"/>), then the
    /// <see cref="Details"/> as JSON on one line. The command line, the MCP tool and the built-in agent's tool give this.
    /// </summary>
    public string Text => string.Join('\n', [Message, .. Diagnostics.Select(d => d.ToString()), .. Details is null ? Array.Empty<string>() : [Details.ToJsonString()]]);

    /// <summary>
    /// The answer's JSON body every web adapter gives: <c>{"error": "...", "code": "stale", "diagnostics": [...], "details": {...}}</c>, <c>code</c> and <c>details</c> only when the failure has them and
    /// <c>diagnostics</c> only when there are any. <see cref="OperationFailedException.FromAnswer"/> reads it back.
    /// </summary>
    public JsonObject Answer()
    {
        var body = new JsonObject { ["error"] = Message };
        if (Code is not null) body["code"] = Code;
        if (Diagnostics.Count > 0) body["diagnostics"] = new JsonArray([.. Diagnostics.Select(d => (JsonNode)d.ToJson())]);
        if (Details is not null) body["details"] = Details.DeepClone();
        return body;
    }

    /// <summary>For a step that waits for the person (<see cref="OperationErrorKinds.Pending"/>), the id of the approval request; null otherwise.</summary>
    public string? Request { get; init; }
}

public static class OperationErrorKinds
{
    /// <summary>
    /// The caller is not one the pipeline can decide: an agent's caller that does not name its model provider or MCP client (<see cref="OperationCaller.Via"/>). A fault of the code that made the caller, not
    /// of the person or the agent. Nothing ran.
    /// </summary>
    public const string Caller = "caller";

    /// <summary>The input does not fit the operation's schema. Nothing ran.</summary>
    public const string Input = "input";

    /// <summary>The caller does not hold what one of the operation's needs asks for: a role on the server or on the object the input names. Nothing ran.</summary>
    public const string Role = "role";

    /// <summary>An agent data rule refuses the agent's call. Nothing ran.</summary>
    public const string Rule = "rule";

    /// <summary>The person did not approve the agent's step. Nothing ran.</summary>
    public const string NotApproved = "not-approved";

    /// <summary>The agent's step needs the person's approval and nobody can be asked. Nothing ran.</summary>
    public const string NoApprover = "no-approver";

    /// <summary>The agent's step waits in the person's inbox (<see cref="IOperationApprovalQueue"/>). Nothing ran yet; it runs once when they approve it.</summary>
    public const string Pending = "pending";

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
/// What an agent data rule says about one call: <c>allow</c>, <c>refuse</c> or <c>ask</c> (<see cref="OperationRules.Generic"/>), and, for refuse and ask, the rule in words: its kind and where it was set
/// (<c>the rule 'reads-data: refuse' of the model provider 'openai', set in models/_slots.yml</c>). The refusal the caller reads and the audit both carry those words.
/// </summary>
public sealed record OperationRuleDecision(string Kind, string? Rule = null)
{
    public static readonly OperationRuleDecision Allow = new(OperationRules.Allow);

    /// <summary>
    /// For a refusal that no rule made, why the stage cannot decide the call: what decides an agent's access cannot be read (<c>agent-policy.yml does not read: ...</c>, <c>the location of model provider
    /// 'cloud-model' can't be read</c>). The refusal the caller reads and the audit carry it; null for an answer of a rule.
    /// </summary>
    public string? Reason { get; init; }

    public static OperationRuleDecision Refuse(string rule) => new(OperationRules.Refuse, rule);

    /// <summary>A refusal because what decides the agent's access cannot be read, whatever the rules say: the stage stops the agent and says why, and never loosens.</summary>
    public static OperationRuleDecision Stop(string reason) => new(OperationRules.Refuse) { Reason = reason };

    public static OperationRuleDecision Ask(string rule) => new(OperationRules.Ask, rule);
}

/// <summary>
/// A stage of the decision point that reads the agent data rules: what it answers can only narrow what the role check allowed. The pipeline asks it only when an agent makes the call, after the role and the
/// input are checked and the caller's channel is known; a person's own call never reaches it. Several stages combine with the strictest winning: refuse, then ask, then allow.
/// </summary>
public interface IOperationRuleStage
{
    ValueTask<OperationRuleDecision> DecideAsync(Operation operation, OperationCaller caller, JsonObject input, CancellationToken cancellation);
}

/// <summary>
/// A stage after the handler that shapes a result (a masked column, sample data in place of real values) for the caller. It gets the output as JSON and returns the output to give; the operation's closed
/// <see cref="Operation.OutputSchema"/> says what it holds, and the pipeline refuses, as a fault, an output the stage made that does not fit it. It runs for every caller; the stage decides by the caller.
/// </summary>
public interface IOperationResultStage
{
    ValueTask<JsonObject> ShapeAsync(Operation operation, OperationCaller caller, JsonObject output, CancellationToken cancellation);
}

/// <summary>What the pipeline is given beyond the operation and the call: when an agent's step is asked about, the rule and result stages, the audit and the clock.</summary>
public sealed record OperationPipelineOptions
{
    /// <summary>
    /// When an agent's step is asked about, for this operation and caller (an install policy's minimums and an agent definition's settings are read here); null uses the traits table
    /// (<see cref="TraitPrompting.Default"/>). A rule that answers ask makes the step ask every time whatever this says.
    /// </summary>
    public Func<Operation, OperationCaller, Prompting>? Prompting { get; init; }

    /// <summary>The agent data rules, read for an agent's call only.</summary>
    public IReadOnlyList<IOperationRuleStage> Rules { get; init; } = [];

    /// <summary>The result stages, in order, after the handler.</summary>
    public IReadOnlyList<IOperationResultStage> Results { get; init; } = [];

    /// <summary>Where the calls are recorded, with the whole caller: every agent's call, and a person's call unless the operation only reads definitions; null records nothing.</summary>
    public IOperationAudit? Audit { get; init; }

    public TimeProvider Time { get; init; } = TimeProvider.System;
}

/// <summary>
/// The one path every adapter calls an operation through. The decision point is here and nowhere else. It checks a call in this order and stops at the first refusal: for an agent's call, that it names the model provider or MCP client it runs through (<see cref="OperationCaller.Via"/>); every need of the
/// operation (<see cref="Operation.Needs"/>) against the roles the caller holds for it (<see cref="OperationRoles.Held"/>: their roles on the server and on the object the input names, <c>admin</c> holding every role), naming each that does not hold; the input against the operation's schema (and sets the caller's channel from it when the operation's input names one); for an agent's call, the agent data rules
/// (<see cref="IOperationRuleStage"/>); for an agent's call, the person's approval as the operation's traits, the host's prompting and the rules say (reads do not ask, writes of definitions ask once per
/// session, writes of data, structure changes, deletes, outward and elevated steps ask every time, and so does an operation that says it does, <see cref="Operation.AsksEveryTime"/>; an approver that queues the step ends the call there, as pending). Then the handler runs, the result stages shape its output (<see cref="IOperationResultStage"/>), and
/// the audit records the call with the whole caller and how it ended: every call of an agent, and every call of a person except one of an operation that only reads definitions. A refusal says why in a sentence that is the same whichever adapter the call came through.
/// </summary>
public sealed class OperationPipeline
{
    private readonly OperationPipelineOptions _options;

    /// <param name="prompting">When an agent's step is asked about, by its traits; null uses the traits table (<see cref="TraitPrompting.Default"/>).</param>
    public OperationPipeline(Func<Traits, Prompting>? prompting = null)
        : this(new OperationPipelineOptions { Prompting = prompting is null ? null : (operation, _) => prompting(operation.Traits) })
    {
    }

    public OperationPipeline(OperationPipelineOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
    }

    /// <summary>Runs one call.</summary>
    /// <param name="operation">The operation.</param>
    /// <param name="caller">Who calls, made by the adapter.</param>
    /// <param name="input">The input as JSON; null is an empty object.</param>
    /// <param name="approver">Asks the person when an agent's step needs it; null means nobody can be asked, so such a step is refused.</param>
    /// <param name="session">The conversation or MCP session, for steps approved once; null asks every time.</param>
    /// <param name="cancellation">Stops the handler.</param>
    /// <param name="callerNow">Makes the caller again once the person has answered a prompt, so that what they hold then decides what runs; null keeps <paramref name="caller"/>.</param>
    public async Task<OperationResult> InvokeAsync(Operation operation, OperationCaller caller, JsonNode? input, IOperationApprover? approver = null, OperationSession? session = null, CancellationToken cancellation = default,
        Func<OperationCaller>? callerNow = null)
    {
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentNullException.ThrowIfNull(caller);
        var call = new Call(operation, caller);
        // the value of the input that names what the call acts on is read before anything is decided and is the only value of the input kept, so a refused call's entry names its target too
        if (input is JsonObject named && operation.TargetInput.FirstOrDefault(name => named[name] is JsonValue) is { } targetName && named[targetName] is JsonValue targetValue)
            call.Named = (targetName, targetValue.TryGetValue<string>(out var text) ? text : targetValue.ToJsonString());

        // what an agent runs through decides which rules hold for it: an agent's caller without it is a fault of the code that made the caller, so nothing runs
        if (caller.IsAgent && string.IsNullOrWhiteSpace(caller.Via))
            return Refuse(call, OperationErrorKinds.Caller, $"'{operation.Name}' is refused: this agent's call does not name its model provider or MCP client. Nothing ran.");

        // the values the operation names for its audit details are kept from the start, so a refused call's entry has them as one that ran does
        if (input is JsonObject detailed)
            call.Detailed = [.. operation.DetailInput.Where(name => detailed[name] is JsonValue).Select(name => $"{name} '{Text((JsonValue)detailed[name]!)}'")];

        // every need must hold: the caller's roles on the server and on the object the input names, compared by name (Design: docs/agent-tools.md#who-may-run-an-operation)
        var needs = NeedsChecked.Of(operation, caller, input as JsonObject ?? new JsonObject());
        call.Objects = needs.Objects;
        if (needs.Failed.Count > 0) return Refuse(call, OperationErrorKinds.Role, needs.Refusal(operation));

        if (input is not null and not JsonObject)
            return Refuse(call, OperationErrorKinds.Input, $"The input of '{operation.Name}' is a JSON object. Nothing ran.");
        var given = (JsonObject?)input?.DeepClone() ?? new JsonObject();
        if (operation.CheckInput(given) is { Count: > 0 } problems)
            return Refuse(call, OperationErrorKinds.Input, $"The input of '{operation.Name}' does not fit its schema: {string.Join("; ", problems)}. Nothing ran.");
        object typed;
        try { typed = operation.ReadInput(given); }
        catch (OperationInputException ex) { return Refuse(call, OperationErrorKinds.Input, $"{ex.Message} Nothing ran."); }
        catch (JsonException ex) { return Refuse(call, OperationErrorKinds.Input, $"The input of '{operation.Name}' could not be read: {ex.Message} Nothing ran."); }
        if (operation.ChannelInput is { } channelInput && given[channelInput] is JsonValue channelValue && channelValue.TryGetValue<string>(out var channel))
            call.Caller = caller = caller with { Channel = channel };

        if (caller.IsAgent)
        {
            var rule = await RulesAsync(operation, caller, given, cancellation).ConfigureAwait(false);
            call.Rule = rule.Rule;
            if (rule.Reason is { } reason)
                return Refuse(call, OperationErrorKinds.Rule, $"'{operation.Name}' is refused for {caller.Person}'s agent: {reason}. Nothing ran.");
            if (rule.Kind == OperationRules.Refuse)
                return Refuse(call, OperationErrorKinds.Rule, $"'{operation.Name}' is refused for {caller.Person}'s agent by {rule.Rule}. Nothing ran.");

            var setting = rule.Kind == OperationRules.Ask || operation.AsksEveryTime ? Prompting.Ask : (_options.Prompting ?? ((o, _) => TraitPrompting.Default(o.Traits)))(operation, caller);
            if (setting == Prompting.AskOnce && session?.WasApproved(operation.Name) == true)
                call.Approval = OperationApprovals.Earlier;
            else if (setting is Prompting.Ask or Prompting.AskOnce)
            {
                if (approver is null)
                    return Refuse(call, OperationErrorKinds.NoApprover, $"'{operation.Name}' needs {caller.Person}'s approval when an agent asks for it, and there is no way to ask them here. Nothing ran.");
                var prompt = new OperationApprovalPrompt(operation.Name, (JsonObject)given.DeepClone(), operation.Traits, caller.Person, caller.Connection, caller.Via)
                {
                    Channel = caller.Channel,
                    Rule = rule.Kind == OperationRules.Ask ? rule.Rule : null,
                };
                if (approver is IOperationApprovalQueue queue)
                {
                    var request = await queue.QueueAsync(prompt, cancellation).ConfigureAwait(false);
                    call.Approval = OperationApprovals.Asked;
                    var waiting = $"'{operation.Name}' waits for {caller.Person}'s approval (request {request}). It runs once when they approve it. Nothing ran yet.";
                    Record(call, OperationErrorKinds.Pending, waiting);
                    return new OperationResult(null, null, new OperationError(OperationErrorKinds.Pending, waiting) { Request = request });
                }
                var decision = await approver.AskAsync(prompt, cancellation).ConfigureAwait(false);
                if (!decision.Approved)
                {
                    call.Approval = OperationApprovals.Denied;
                    return Refuse(call, OperationErrorKinds.NotApproved, $"{caller.Person} did not approve '{operation.Name}'{(string.IsNullOrWhiteSpace(decision.Note) ? "" : $" ({decision.Note})")}. Nothing ran and nothing changed.");
                }
                call.Approval = OperationApprovals.Approved;
                // the answer may be long in coming: the step runs with what the person holds now, not with what they held when it was asked
                if (callerNow is not null)
                {
                    call.Caller = caller = callerNow() with { Channel = caller.Channel };
                    var held = NeedsChecked.Of(operation, caller, input as JsonObject ?? new JsonObject());
                    if (held.Failed.Count > 0) return Refuse(call, OperationErrorKinds.Role, held.Refusal(operation));
                }
                if (setting == Prompting.AskOnce) session?.Approved(operation.Name);
            }
        }

        JsonObject output;
        object value;
        try
        {
            value = await operation.RunAsync(caller, typed, cancellation).ConfigureAwait(false);
            output = JsonSerializer.SerializeToNode(value, operation.OutputType, OperationJson.Options) as JsonObject
                ?? throw new InvalidOperationException($"The output of '{operation.Name}' is not a JSON object.");
            if (_options.Results.Count > 0)
            {
                foreach (var stage in _options.Results)
                {
                    output = await stage.ShapeAsync(operation, caller, output, cancellation).ConfigureAwait(false)
                        ?? throw new InvalidOperationException($"The result stage {stage.GetType().Name} gave no output for '{operation.Name}'.");
                    if (operation.CheckOutput(output) is { Count: > 0 } broken)
                        throw new InvalidOperationException($"The result stage {stage.GetType().Name} gave an output of '{operation.Name}' that does not fit its schema: {string.Join("; ", broken)}.");
                }
                value = operation.ReadOutput(output);
            }
        }
        catch (OperationFailedException ex)
        {
            Record(call, OperationErrorKinds.Failed, ex.Message);
            return new OperationResult(null, null, new OperationError(OperationErrorKinds.Failed, ex.Message) { Reason = ex.Reason, Code = ex.Code, Diagnostics = ex.Diagnostics, Details = ex.Details });
        }
        catch (Exception ex)
        {
            // the fault goes on to the adapter's host as it was; a failure to record it goes with it, never in its place. The audit gets the exception's type only: its message may hold a value.
            try { Record(call, OperationAuditOutcomes.Fault, ex.GetType().FullName); }
            catch (Exception auditFailure) { throw new AggregateException($"'{operation.Name}' failed and its audit entry could not be written.", ex, auditFailure); }
            throw;
        }

        Record(call, OperationAuditOutcomes.Ran, null);
        return new OperationResult(output, value, null);
    }

    private async ValueTask<OperationRuleDecision> RulesAsync(Operation operation, OperationCaller caller, JsonObject input, CancellationToken cancellation)
    {
        var strictest = OperationRuleDecision.Allow;
        foreach (var stage in _options.Rules)
        {
            var decision = await stage.DecideAsync(operation, caller, (JsonObject)input.DeepClone(), cancellation).ConfigureAwait(false);
            if (decision.Kind == OperationRules.Refuse) return Explained(stage, decision);
            if (decision.Kind == OperationRules.Ask) { if (strictest.Kind != OperationRules.Ask) strictest = Explained(stage, decision); }
            else if (decision.Kind != OperationRules.Allow)
                throw new InvalidOperationException($"The rule stage {stage.GetType().Name} answered '{decision.Kind}' for '{operation.Name}'; a rule stage answers {string.Join(", ", OperationRules.Generic)}.");
        }
        return strictest;

        static OperationRuleDecision Explained(IOperationRuleStage stage, OperationRuleDecision decision) =>
            string.IsNullOrWhiteSpace(decision.Rule) && (decision.Kind != OperationRules.Refuse || string.IsNullOrWhiteSpace(decision.Reason))
                ? throw new InvalidOperationException($"The rule stage {stage.GetType().Name} answered '{decision.Kind}' without naming the rule; a refusal and an ask say which rule and where it was set.")
                : decision;
    }

    private OperationResult Refuse(Call call, string kind, string message)
    {
        Record(call, kind, message);
        return OperationResult.Refused(kind, message);
    }

    private void Record(Call call, string outcome, string? message)
    {
        // a person browsing a server's own records leaves no entries; their agent's same call does, and so does a person's call that changes something or reads data
        if (!call.Caller.IsAgent && (call.Operation.Traits & ~Traits.ReadsDefinitions) == Traits.None) return;
        // the first object the needs name is the target and the others are details, with the value of the input that names what the call acts on in it; an operation with no object has that value as its target;
        // the values the operation names for its details come last
        var details = call.Objects.Skip(1).Select(o => o.ToString()).ToList();
        if (call.Objects.Count > 0 && call.Named is { } named) details.Add($"{named.Name} '{named.Value}'");
        details.AddRange(call.Detailed);
        _options.Audit?.Record(new OperationAuditEntry(_options.Time.GetUtcNow(), call.Operation.Name, call.Caller, outcome, message, call.Rule, call.Approval)
        {
            Target = call.Objects.Count > 0 ? call.Objects[0].Name : call.Named?.Value,
            Objects = call.Objects,
            Details = details,
        });
    }

    /// <summary>A value of the input as the audit writes it: text as it is, a number as JSON.</summary>
    private static string Text(JsonValue value) => value.TryGetValue<string>(out var text) ? text : value.ToJsonString();

    /// <summary>What the audit is told of one call as the decision point goes along.</summary>
    private sealed class Call(Operation operation, OperationCaller caller)
    {
        public Operation Operation { get; } = operation;

        public OperationCaller Caller { get; set; } = caller;

        public string? Rule { get; set; }

        public string? Approval { get; set; }

        /// <summary>The input property that names what the call acts on (<see cref="Operation.TargetInput"/>) and its value, read before the call is decided.</summary>
        public (string Name, string Value)? Named { get; set; }

        public IReadOnlyList<OperationObject> Objects { get; set; } = [];

        /// <summary>The values of the input properties the operation names for the details (<see cref="Operation.DetailInput"/>), as <c>group 'g1'</c>.</summary>
        public IReadOnlyList<string> Detailed { get; set; } = [];
    }
}
