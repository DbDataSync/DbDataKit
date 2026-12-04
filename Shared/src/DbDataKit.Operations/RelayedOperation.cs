using System.Text;
using System.Text.Json.Nodes;
using DbDataKit.Cli;

namespace DbDataKit.Operations;

/// <summary>
/// An operation as one service tells another about it: its name, summary, effect class and traits, needs, rule kinds, the input properties that name its channel and its target, and its two schemas.
/// A server lists its operations this way (<see cref="Listing"/>), and the console reads each line back as a <see cref="RelayedOperation"/> it offers to agents. The handler is not part of it.
/// Design: docs/agent-tools.md#the-consoles-mcp-endpoint
/// </summary>
public static class OperationDescriptions
{
    /// <summary>The property of a listing that holds the descriptions.</summary>
    public const string OperationsProperty = "operations";

    /// <summary>
    /// One operation's description: <c>{ noun, verb, summary, effect, traits, needs, rule_kinds, channel_input, target_input, detail_input, asks_every_time, input_schema, output_schema }</c>; <c>target_input</c>
    /// and <c>detail_input</c> are lists of names, in order, and <c>needs</c> a list of <c>{ role, kind?, input?, server_input? }</c>, each property named as the input schema spells it.
    /// </summary>
    public static JsonObject Of(Operation operation)
    {
        ArgumentNullException.ThrowIfNull(operation);
        return new JsonObject
        {
            ["noun"] = operation.Noun,
            ["verb"] = operation.Verb,
            ["summary"] = operation.Summary,
            ["effect"] = EffectName(operation.Effect),
            ["traits"] = new JsonArray([.. operation.Traits.Names().Select(n => (JsonNode)JsonValue.Create(n)!)]),
            ["needs"] = new JsonArray([.. operation.Needs.Select(n => (JsonNode)NeedOf(n))]),
            ["rule_kinds"] = new JsonArray([.. operation.RuleKinds.Select(k => (JsonNode)JsonValue.Create(k)!)]),
            ["channel_input"] = operation.ChannelInput,
            ["target_input"] = new JsonArray([.. operation.TargetInput.Select(t => (JsonNode)JsonValue.Create(t)!)]),
            ["detail_input"] = new JsonArray([.. operation.DetailInput.Select(t => (JsonNode)JsonValue.Create(t)!)]),
            ["asks_every_time"] = operation.AsksEveryTime,
            ["input_schema"] = operation.InputSchema,
            ["output_schema"] = operation.OutputSchema,
        };
    }

    /// <summary>A service's operations as it lists them to a console: <c>{ "operations": [ ... ] }</c>, in their order.</summary>
    public static JsonObject Listing(IEnumerable<Operation> operations)
    {
        ArgumentNullException.ThrowIfNull(operations);
        return new JsonObject { [OperationsProperty] = new JsonArray([.. operations.Select(o => (JsonNode)Of(o))]) };
    }

    private static JsonObject NeedOf(OperationNeed need)
    {
        var described = new JsonObject { ["role"] = need.Role };
        if (need.Kind is not null) described["kind"] = need.Kind;
        if (need.Input is not null) described["input"] = need.Input;
        if (need.ServerInput is not null) described["server_input"] = need.ServerInput;
        return described;
    }

    /// <summary>The effect class as a description spells it: <c>repo-files-only</c>.</summary>
    public static string EffectName(EffectClass effect) =>
        string.Concat(effect.ToString().Select((c, i) => i > 0 && char.IsUpper(c) ? "-" + char.ToLowerInvariant(c) : char.ToLowerInvariant(c).ToString()));

    /// <summary>The effect class a description names, or null for a name this version does not know.</summary>
    public static EffectClass? EffectOf(string? name) => Enum.GetValues<EffectClass>().Cast<EffectClass?>().FirstOrDefault(e => EffectName(e!.Value) == name);
}

/// <summary>
/// Another server's operation, offered by this service as its own: made from the description that server listed (<see cref="OperationDescriptions"/>), with a handler that sends the call there. It runs
/// through this service's <see cref="OperationPipeline"/> like any other operation, so its needs (each object read from the input as the server reads it), its input schema, the agent data rules, the person's approval and the audit all happen here
/// before the call is sent; the server then checks the person's roles itself. Its <see cref="Operation.Server"/> names the server, so its name and tool name say where it runs
/// (<c>package_publish_on_runner_east</c>). An output that does not fit the schema the server listed is a failure, never passed on.
/// Design: docs/agent-tools.md#the-consoles-mcp-endpoint
/// </summary>
public sealed class RelayedOperation : Operation
{
    private readonly Func<OperationCaller, JsonObject, CancellationToken, Task<JsonObject>> _send;

    private RelayedOperation(string noun, string verb, string summary, EffectClass effect, JsonObject input, JsonObject output, Func<OperationCaller, JsonObject, CancellationToken, Task<JsonObject>> send)
        : base(noun, verb, summary, effect, input, output) => _send = send;

    public override Delegate Handler => _send;

    /// <summary>
    /// Reads one description into an operation on <paramref name="server"/> whose handler is <paramref name="send"/>, or gives the sentence that says why it cannot: a part missing or of the wrong kind,
    /// an effect class or a trait this version does not know (a trait it does not know might be one that changes something, so the operation is not offered), or anything <see cref="OperationCatalog"/> refuses.
    /// </summary>
    /// <param name="description">One line of a server's listing.</param>
    /// <param name="server">The server's name as lower-case words (<see cref="ServerName"/>).</param>
    /// <param name="send">Sends the call to the server as the caller and gives the server's output, or throws <see cref="OperationFailedException"/> with the server's answer.</param>
    public static (RelayedOperation? Operation, string? Problem) From(JsonObject description, string server, Func<OperationCaller, JsonObject, CancellationToken, Task<JsonObject>> send)
    {
        ArgumentNullException.ThrowIfNull(description);
        ArgumentNullException.ThrowIfNull(send);
        string? Text(string name) => description[name] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
        var noun = Text("noun");
        var verb = Text("verb");
        var called = noun is null || verb is null ? "an operation" : $"'{noun} {verb}'";
        if (noun is null || verb is null || Text("summary") is not { } summary || description["needs"] is not JsonArray { Count: > 0 } listedNeeds)
            return (null, $"{called} of {server} is described without its noun, verb, summary or needs.");
        var needs = new List<OperationNeed>();
        foreach (var node in listedNeeds)
        {
            string? Part(string name) => node?[name] is JsonValue v && v.TryGetValue<string>(out var t) ? t : null;
            if (node is not JsonObject || Part("role") is not { } role) return (null, $"{called} of {server} lists a need without its role.");
            var kind = Part("kind");
            var property = Part("input");
            if ((kind is null) != (property is null)) return (null, $"{called} of {server} lists a need on an object without both its kind and its input.");
            needs.Add(kind is null ? Need.OnServer(role) with { ServerInput = Part("server_input") } : Need.On(kind, property!, role, Part("server_input")));
        }
        if (OperationDescriptions.EffectOf(Text("effect")) is not { } effect) return (null, $"{called} of {server} has the effect class '{Text("effect")}', which this console does not know.");
        if (description["input_schema"] is not JsonObject input || description["output_schema"] is not JsonObject output) return (null, $"{called} of {server} is described without its input or output schema.");
        var traits = Traits.None;
        foreach (var node in description["traits"] as JsonArray ?? [])
        {
            var name = node is JsonValue v && v.TryGetValue<string>(out var t) ? t : null;
            if (name is null || TraitTable.Parse(name) is not { } trait) return (null, $"{called} of {server} has the trait '{name}', which this console does not know.");
            traits |= trait;
        }
        var kinds = new List<string>();
        foreach (var node in description["rule_kinds"] as JsonArray ?? [])
            if (node is JsonValue v && v.TryGetValue<string>(out var kind)) kinds.Add(kind);
            else return (null, $"{called} of {server} lists a rule kind that is not a name.");
        var targets = new List<string>();
        if (description["target_input"] is not null and not JsonArray)
            return (null, $"{called} of {server} gives its target input as other than a list of names.");
        foreach (var node in description["target_input"] as JsonArray ?? [])
            if (node is JsonValue v && v.TryGetValue<string>(out var target)) targets.Add(target);
            else return (null, $"{called} of {server} lists a target input that is not a name.");
        var details = new List<string>();
        if (description["detail_input"] is not null and not JsonArray)
            return (null, $"{called} of {server} gives its detail input as other than a list of names.");
        foreach (var node in description["detail_input"] as JsonArray ?? [])
            if (node is JsonValue v && v.TryGetValue<string>(out var detail)) details.Add(detail);
            else return (null, $"{called} of {server} lists a detail input that is not a name.");

        var operation = new RelayedOperation(noun, verb, summary, effect, input, output, send)
        {
            Traits = traits,
            Needs = needs,
            RuleKinds = kinds,
            ChannelInput = Text("channel_input"),
            TargetInput = targets,
            DetailInput = details,
            AsksEveryTime = description["asks_every_time"] is JsonValue asks && asks.TryGetValue<bool>(out var every) && every,
            Server = server,
        };
        return OperationCatalog.Problem(operation) is { } problem ? (null, problem) : (operation, null);
    }

    /// <summary>
    /// A server's name as lower-case words, as an operation's <see cref="Operation.Server"/> takes it: letters and digits kept and lower-cased, anything else a hyphen (<c>Runner East</c> is
    /// <c>runner-east</c>); a name that does not start with a letter is given the word <c>server</c> before it.
    /// </summary>
    public static string ServerName(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var text = new StringBuilder();
        foreach (var c in name.Trim().ToLowerInvariant())
        {
            if (c is (>= 'a' and <= 'z') or (>= '0' and <= '9')) text.Append(c);
            else if (text.Length > 0 && text[^1] != '-') text.Append('-');
        }
        var word = text.ToString().TrimEnd('-');
        return word.Length > 0 && word[0] is >= 'a' and <= 'z' ? word : word.Length == 0 ? "server" : "server-" + word;
    }

    internal override string? TextOf(object output) => null;

    internal override object ReadInput(JsonObject input) => input.DeepClone();

    internal override async Task<object> RunAsync(OperationCaller caller, object input, CancellationToken cancellation)
    {
        var output = await _send(caller, (JsonObject)input, cancellation).ConfigureAwait(false);
        if (CheckOutput(output) is { Count: > 0 } problems)
            throw new OperationFailedException($"{Server} answered '{Noun} {Verb}' with an output that does not fit the schema it listed: {string.Join("; ", problems)}.");
        return output;
    }
}
