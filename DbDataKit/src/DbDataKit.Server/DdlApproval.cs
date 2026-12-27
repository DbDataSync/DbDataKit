using System.Text.Json.Nodes;
using DbDataKit.Operations;
using DbDataKit.Runner;
using DbDataKit.Web.Trust;

namespace DbDataKit.Server;

/// <summary>
/// The console's one approval of a run of a task that creates, alters or drops tables: a call of a Runner's <c>task run</c> that carries the exact statements a person read (<c>statements</c>). The console
/// signs those statements with the run (<see cref="ConsoleRelay.ControlApprovalAsync"/>) when it sends the call, and the Runner starts such a task only with that signature. A person's own call from the
/// console's screen is their approval; an agent's call waits in the person's inbox every time, showing the statements, and is signed only once they approve it (<see cref="Stage"/>).
/// Design: docs/agent-tools.md#the-runners-tools
/// </summary>
public static class DdlApproval
{
    /// <summary>The noun and verb of the Runner's operation that starts a run.</summary>
    public const string Noun = "task";

    /// <inheritdoc cref="Noun"/>
    public const string Verb = "run";

    /// <summary>The input property that carries the statements a person approves.</summary>
    public const string StatementsInput = "statements";

    /// <summary>What the console signs for one run: the task, the version (null: the served one), every input and the statements.</summary>
    public sealed record Run(TaskRef Task, string? Version, IReadOnlyDictionary<string, string> Inputs, string Statements);

    /// <summary>The run a call of <paramref name="noun"/> <paramref name="verb"/> with <paramref name="input"/> asks the console to sign; null for any other call, and for a run that carries no <c>statements</c>.</summary>
    public static Run? Carries(string noun, string verb, JsonObject input)
    {
        ArgumentNullException.ThrowIfNull(input);
        // the statements may be empty: a run that changes no table structure (a deploy that only loads seeds) is approved as making none
        if (noun != Noun || verb != Verb || Text(input[StatementsInput]) is not { } statements) return null;
        if (Text(input["package"]) is not { } package || Text(input["channel"]) is not { } channel || Text(input["task"]) is not { } task) return null;
        var inputs = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, value) in input["inputs"] as JsonObject ?? []) inputs[name] = Text(value) ?? value?.ToJsonString() ?? "";
        return new Run(new TaskRef(package, channel, task), Text(input["version"]) is { Length: > 0 } version ? version.Trim() : null, inputs, statements);
    }

    /// <summary>
    /// Runs <paramref name="run"/> on the Runner <paramref name="instance"/> as <paramref name="caller"/>: the Runner's <c>task run</c>, relayed through the console's pipeline, which checks the caller's role on the Runner, signs the
    /// statements when it sends the call and records it. Null when the Runner does not list <c>task run</c> (it did not answer since the console started).
    /// </summary>
    public static async Task<OperationResult?> StartAsync(ConsoleServerOperations operations, OperationPipeline pipeline, RegisteredInstance instance, OperationCaller caller, Run run, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(operations);
        ArgumentNullException.ThrowIfNull(pipeline);
        ArgumentNullException.ThrowIfNull(run);
        if (await operations.OfAsync(instance, Noun, Verb, cancellation).ConfigureAwait(false) is not { } operation) return null;
        var inputs = new JsonObject();
        foreach (var (name, value) in run.Inputs) inputs[name] = value;
        var input = new JsonObject
        {
            ["package"] = run.Task.Package, ["channel"] = run.Task.Channel, ["task"] = run.Task.Task, ["inputs"] = inputs, ["version"] = run.Version, [StatementsInput] = run.Statements,
        };
        return await pipeline.InvokeAsync(operation, operations.CallerOn(operation, caller), input, cancellation: cancellation).ConfigureAwait(false);
    }

    private static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    /// <summary>
    /// The rule that an agent's call of a Runner's <c>task run</c> carrying statements asks the person every time, whatever the install's prompting says of <c>task run</c>: the person reads the statements in
    /// the inbox and approves them, and only then does the console sign them.
    /// </summary>
    public sealed class Stage : IOperationRuleStage
    {
        /// <summary>The rule in words, as the person's prompt and the audit name it.</summary>
        public const string Rule = "the console's rule that a run with statements that change table structure asks the person every time";

        public ValueTask<OperationRuleDecision> DecideAsync(Operation operation, OperationCaller caller, JsonObject input, CancellationToken cancellation)
        {
            ArgumentNullException.ThrowIfNull(operation);
            ArgumentNullException.ThrowIfNull(input);
            return ValueTask.FromResult(operation is RelayedOperation && Carries(operation.Noun, operation.Verb, input) is not null ? OperationRuleDecision.Ask(Rule) : OperationRuleDecision.Allow);
        }
    }
}
