using System.Text.Json;
using System.Text.Json.Nodes;
using DbDataKit.Cli;

namespace DbDataKit.Operations;

/// <summary>
/// One thing a person or an agent can do: a stable name (a noun and a verb, <c>note add</c>), a summary, a typed input and the JSON Schema of it, a closed JSON Schema of its output, the effect class and traits
/// that say what it may touch, what a caller must hold to run it (its needs: a role on the server or on an object the input names) and the rule kinds it accepts beyond the generic ones. The web endpoint, the MCP tool, the agent tool and the command-line verb are all generated from it,
/// and every one of them runs it through <see cref="OperationPipeline"/>, the one place that decides whether a caller may.
/// </summary>
public abstract class Operation
{
    private JsonObject? _input;
    private JsonObject? _output;
    private Json.Schema.JsonSchema? _inputValidator;
    private Json.Schema.JsonSchema? _outputValidator;

    private protected Operation(string noun, string verb, string summary, EffectClass effect, Type inputType, Type outputType)
    {
        Noun = noun;
        Verb = verb;
        Summary = summary;
        Effect = effect;
        InputType = inputType;
        OutputType = outputType;
        Traits = TraitTable.For(effect);
        Needs = [Need.OnServer(OperationRoles.For(effect))];
    }

    /// <summary>An operation known by its description rather than its types (another server's, <see cref="RelayedOperation"/>): its schemas are the ones given.</summary>
    private protected Operation(string noun, string verb, string summary, EffectClass effect, JsonObject inputSchema, JsonObject outputSchema)
        : this(noun, verb, summary, effect, typeof(JsonObject), typeof(JsonObject))
    {
        _input = (JsonObject)inputSchema.DeepClone();
        _output = (JsonObject)outputSchema.DeepClone();
    }

    /// <summary>The thing it acts on, as the command line's noun (<c>note</c>).</summary>
    public string Noun { get; }

    /// <summary>What it does, as the command line's verb (<c>add</c>).</summary>
    public string Verb { get; }

    /// <summary>
    /// The stable name: the noun and the verb (<c>note add</c>), the command a person types after the program's name. An operation of another server names that server too (<c>package publish on
    /// runner-east</c>), so the person's approval, the refusal and the audit say where it runs.
    /// </summary>
    public string Name => Server is null ? $"{Noun} {Verb}" : $"{Noun} {Verb} on {Server}";

    /// <summary>The name as one token (<c>note_add</c>, <c>package_publish_on_runner_east</c>): the MCP tool's and the agent tool's name, the same form the commands' tools have.</summary>
    public string ToolName => Name.Replace(' ', '_').Replace('-', '_');

    /// <summary>
    /// The server it runs on, when a service offers another server's operation (the console offers a paired server's, <see cref="RelayedOperation"/>), as lower-case words (<c>runner-east</c>); null for
    /// the service's own operation.
    /// </summary>
    public string? Server { get; init; }

    /// <summary>One line a person reads in the help and an agent reads as the tool's description.</summary>
    public string Summary { get; }

    /// <summary>What it may touch, as a person reads it in the help (the command's effect class).</summary>
    public EffectClass Effect { get; }

    /// <summary>What it does, as flags. Defaults to what <see cref="Effect"/> maps to; an operation may add traits, never drop a changing one its effect class implies (<see cref="OperationCatalog"/> refuses it).</summary>
    public Traits Traits { get; init; }

    /// <summary>
    /// What a caller must hold to run it, every one: each a role, on the server or on one object the input names (<see cref="Need"/>). Defaults to one need on the server, of the role the effect class
    /// needs (<see cref="OperationRoles.For"/>). Only the decision point compares them; a refusal names each that does not hold.
    /// </summary>
    public IReadOnlyList<OperationNeed> Needs { get; init; }

    /// <summary>The kinds of rule it accepts beyond the generic ones (<see cref="OperationRules.Generic"/>), by name. Empty: only allow, refuse and ask apply to it.</summary>
    public IReadOnlyList<string> RuleKinds { get; init; } = [];

    /// <summary>
    /// The property of its input that names the channel it acts in (<c>channel</c>, as the input schema spells it), or null when the input names none. After the input is checked the pipeline sets the
    /// caller's <see cref="OperationCaller.Channel"/> from it, so the rules and the audit see the channel the operation acts in, whichever adapter the call came through.
    /// </summary>
    public string? ChannelInput { get; init; }

    /// <summary>
    /// The properties of its input that name what it acts on (<c>["id"]</c> for a note's id), as the input schema spells them, in order; empty when it acts on no one thing (a list, a search). The audit
    /// entry of every call records the value of the first of them the call gives as <see cref="OperationAuditEntry.Target"/>, and nothing else of the input, as the management API's audit records the
    /// target of a command. Several are for an operation called with one of several ways to name its target (<c>invite create</c>: <c>["email", "for_user_id"]</c>).
    /// </summary>
    public IReadOnlyList<string> TargetInput { get; init; } = [];

    /// <summary>
    /// The properties of its input whose values the audit records in an entry's <see cref="OperationAuditEntry.Details"/> beside the target, as the input schema spells them, in order: for an operation
    /// whose target is one thing and whose input names a second thing it acts in (<c>group member-add</c> has the person as its target and <c>["group"]</c> here, so the entry reads
    /// <c>group 'g1'</c>). Empty for most operations.
    /// </summary>
    public IReadOnlyList<string> DetailInput { get; init; } = [];

    /// <summary>
    /// Whether an agent's call of it asks the person every time, whatever its traits and the host's prompting say: for a change no trait describes that the person sees each time (the console's
    /// <c>user update</c>, which changes a person's role or disables an account). A person's own call never asks.
    /// </summary>
    public bool AsksEveryTime { get; init; }

    /// <summary>
    /// Whether it stores roles as data and checks none itself (the roles an identity home assigns to a person or maps to a group, the role ceiling of a join token). <see cref="OperationSurface.Audit"/>
    /// then lets its handler use the type <c>ServerRole</c> and still reports every other role check; <see cref="OperationSurface.RoleStoring"/> lists the operations so marked, so each exemption is reviewed.
    /// </summary>
    public bool StoresRoles { get; init; }

    /// <summary>
    /// The JSON Schema of its output written by hand (with <see cref="DataSchemas"/>), for an output whose type cannot say its shape (a <see cref="JsonObject"/>). Null: the schema is made from the output type.
    /// </summary>
    public string? DataSchema { get; init; }

    public Type InputType { get; }

    public Type OutputType { get; }

    /// <summary>The JSON Schema of the input, made from the input type: closed, its property names in snake_case, required where the type requires them.</summary>
    public JsonObject InputSchema => (JsonObject)(_input ??= OperationJson.SchemaOf(InputType)).DeepClone();

    /// <summary>The JSON Schema of the output: <see cref="DataSchema"/> when given, else made from the output type, closed.</summary>
    public JsonObject OutputSchema => (JsonObject)(_output ??= DataSchema is { } text ? ParseSchema(text) : OperationJson.SchemaOf(OutputType)).DeepClone();

    /// <summary>The handler as written, for the audit that reads what it calls (<see cref="OperationSurface.Audit"/>).</summary>
    public abstract Delegate Handler { get; }

    /// <summary>What is wrong with an input, one message each in words the caller can act on; empty when it fits the input schema.</summary>
    public IReadOnlyList<string> CheckInput(JsonNode? input)
    {
        _inputValidator ??= Json.Schema.JsonSchema.FromText(InputSchema.ToJsonString());
        return Problems(_inputValidator, input ?? new JsonObject());
    }

    private static IReadOnlyList<string> Problems(Json.Schema.JsonSchema schema, JsonNode value)
    {
        var result = schema.Evaluate(value, new Json.Schema.EvaluationOptions { OutputFormat = Json.Schema.OutputFormat.List });
        if (result.IsValid) return [];
        var messages = new List<string>();
        foreach (var detail in result.Details ?? [])
            if (detail.Errors is { Count: > 0 } errors)
                foreach (var (keyword, message) in errors)
                    messages.Add($"{(detail.InstanceLocation.ToString() is { Length: > 0 } at ? at : "the input")}: {keyword}: {message}");
        return messages.Count > 0 ? messages : ["it does not fit the operation's schema"];
    }

    /// <summary>What is wrong with an output, one message each; empty when it fits the output schema. The pipeline checks an output a result stage changed, so a stage cannot open the closed schema.</summary>
    public IReadOnlyList<string> CheckOutput(JsonObject output)
    {
        _outputValidator ??= Json.Schema.JsonSchema.FromText(OutputSchema.ToJsonString());
        return Problems(_outputValidator, output);
    }

    /// <summary>The text a person reads on the command line for an output; null when the operation gave none and the output is printed as JSON.</summary>
    internal abstract string? TextOf(object output);

    /// <summary>Reads an input already checked against the schema into the input type; throws <see cref="JsonException"/> or <see cref="OperationInputException"/> when the type cannot take it.</summary>
    internal abstract object ReadInput(JsonObject input);

    /// <summary>Reads an output a result stage shaped back into the output type, so the command line's text is made from what the stage let through.</summary>
    internal object ReadOutput(JsonObject output) =>
        output.Deserialize(OutputType, OperationJson.Options) ?? throw new InvalidOperationException($"The output of '{Name}' read back as null.");

    /// <summary>Runs the handler on an input <see cref="ReadInput"/> made.</summary>
    internal abstract Task<object> RunAsync(OperationCaller caller, object input, CancellationToken cancellation);

    private JsonObject ParseSchema(string text)
    {
        try { return JsonNode.Parse(text) as JsonObject ?? throw new ArgumentException($"The data schema of '{Name}' is not a JSON object."); }
        catch (JsonException ex) { throw new ArgumentException($"The data schema of '{Name}' is not JSON: {ex.Message}", ex); }
    }
}

/// <summary>An operation whose input is a <typeparamref name="TInput"/> and whose output is a <typeparamref name="TOutput"/>.</summary>
/// <param name="noun">The thing it acts on (<c>note</c>).</param>
/// <param name="verb">What it does (<c>add</c>).</param>
/// <param name="summary">One line for the help and the tool's description.</param>
/// <param name="effect">What it may touch; the traits and the role default from it.</param>
/// <param name="handler">Does the work for the caller. It never checks a role: the decision point did before it was called.</param>
public sealed class Operation<TInput, TOutput>(string noun, string verb, string summary, EffectClass effect, Func<OperationCaller, TInput, CancellationToken, Task<TOutput>> handler)
    : Operation(noun, verb, summary, effect, typeof(TInput), typeof(TOutput))
    where TOutput : class
{
    /// <summary>The text a person reads on the command line. Null prints the output as JSON.</summary>
    public Func<TOutput, string>? Text { get; init; }

    public override Delegate Handler => handler;

    internal override string? TextOf(object output) => Text?.Invoke((TOutput)output);

    internal override object ReadInput(JsonObject input) =>
        input.Deserialize<TInput>(OperationJson.Options) ?? throw new OperationInputException($"The input of '{Name}' is empty.");

    internal override async Task<object> RunAsync(OperationCaller caller, object input, CancellationToken cancellation) =>
        await handler(caller, (TInput)input, cancellation).ConfigureAwait(false);
}

/// <summary>An input the schema let through and the input type still could not take (a value out of range of its type): the caller is told, as for an input that breaks the schema.</summary>
public sealed class OperationInputException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Thrown by a handler when it ran and the answer is no, or it could not do what was asked (the note is not there, the server did not answer): the caller is told the message and the call counts as failed, as a
/// command that exits with 1. Any other exception is a fault and goes on to the adapter's host.
/// A failure may carry data beside its message, which every adapter passes on (<see cref="OperationError.Answer"/>, <see cref="OperationError.Text"/>): a short word (<see cref="Code"/>), the problems
/// found in what the input gave, each with its line (<see cref="Diagnostics"/>), and data of the operation's own shape that a screen reads (<see cref="Details"/>).
/// </summary>
public sealed class OperationFailedException(string message, Exception? inner = null) : Exception(message, inner)
{
    /// <summary>Why it failed, when a web caller is answered with a status of its own: <see cref="OperationFailures.NotFound"/>, <see cref="OperationFailures.Conflict"/> or <see cref="OperationFailures.Forbidden"/>; null for any other failure.</summary>
    public string? Reason { get; init; }

    /// <summary>
    /// A short word for the failure that a screen or a test tells failures apart by (<c>stale</c>, <c>unknown_channel</c>), when the API the operation replaced answered with one: the adapters give it
    /// beside the message as <c>code</c>. Null for a failure the message alone describes.
    /// </summary>
    public string? Code { get; init; }

    /// <summary>
    /// The problems found in what the input gave (a file that does not read), each with its file and line, so a screen shows each on its line and an agent reads where to fix it. A web call is answered
    /// 422 with them unless <see cref="Reason"/> says otherwise. Empty for a failure the message alone describes.
    /// </summary>
    public IReadOnlyList<OperationDiagnostic> Diagnostics { get; init; } = [];

    /// <summary>
    /// Data of the operation's own shape that the caller reads beside the sentence, such as the steps a deploy made before it was refused. Each operation that gives it documents its shape where it is
    /// described. A web answer has it as <c>details</c> beside <c>error</c>; a reader of text gets it as JSON on the line after the sentence and the diagnostics. The audit never records it, because it may
    /// quote the input. Null for a failure that carries none.
    /// </summary>
    public JsonObject? Details { get; init; }

    /// <summary>
    /// The failure another server answered, as the JSON body of its web answer (<see cref="OperationError.Answer"/>): its <c>error</c> sentence prefixed with <paramref name="prefix"/>, its <c>code</c>,
    /// its <c>diagnostics</c> and its <c>details</c>; <paramref name="fallback"/> when the body gives no sentence.
    /// </summary>
    public static OperationFailedException FromAnswer(JsonNode? body, string fallback, string? prefix = null, string? reason = null)
    {
        string? Text(JsonNode? node, string name) => node?[name] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
        int? Number(JsonNode node, string name) => node[name] is JsonValue value && value.TryGetValue<int>(out var number) ? number : null;
        var message = Text(body, "error") is { } error ? prefix + error : fallback;
        return new OperationFailedException(message)
        {
            Reason = reason,
            Code = Text(body, "code"),
            Diagnostics = [.. (body?["diagnostics"] as JsonArray ?? []).OfType<JsonObject>().Where(d => Text(d, "message") is not null)
                .Select(d => new OperationDiagnostic(Text(d, "message")!, Text(d, "code"), Text(d, "severity"), Text(d, "file"), Number(d, "line"), Number(d, "column"), Text(d, "fix")))],
            Details = body?["details"]?.DeepClone() as JsonObject,
        };
    }
}

/// <summary>
/// One problem a failed operation found in what its input gave: the sentence, and where it is when that is known. It is written as JSON with these names in every answer
/// (<c>{"code":"DBD-CONN-006","severity":"error","file":"connections/crm.yml","line":8,"column":3,"message":"...","fix":"..."}</c>).
/// </summary>
/// <param name="Message">What is wrong.</param>
/// <param name="Code">The diagnostic's code (<c>DBD-CONN-006</c>), when it has one.</param>
/// <param name="Severity"><c>error</c> or <c>warning</c>, when it is said.</param>
/// <param name="File">The file, as the input names it.</param>
/// <param name="Line">The line, from 1.</param>
/// <param name="Column">The column, from 1.</param>
/// <param name="Fix">What to do about it, when the reader of the file knows.</param>
public sealed record OperationDiagnostic(string Message, string? Code = null, string? Severity = null, string? File = null, int? Line = null, int? Column = null, string? Fix = null)
{
    /// <summary>The problem on one line, as a command line and an agent read it: <c>connections/crm.yml:8:3: error DBD-CONN-006: ... Use secret:...</c>.</summary>
    public override string ToString()
    {
        var where = File is null && Line is null ? "" : $"{File ?? "line"}{(Line is { } line ? (File is null ? " " : ":") + line : "")}{(Line is not null && Column is { } column ? ":" + column : "")}: ";
        var what = string.Join(' ', new[] { Severity, Code }.Where(p => !string.IsNullOrWhiteSpace(p)));
        return $"{where}{(what.Length > 0 ? what + ": " : "")}{Message}{(string.IsNullOrWhiteSpace(Fix) ? "" : " " + Fix)}";
    }

    /// <summary>The problem as JSON, every name present (a value not known is null).</summary>
    public JsonObject ToJson() => new()
    {
        ["code"] = Code, ["severity"] = Severity, ["file"] = File, ["line"] = Line, ["column"] = Column, ["message"] = Message, ["fix"] = Fix,
    };
}

/// <summary>The reasons a handler may give a failure (<see cref="OperationFailedException.Reason"/>), so a web endpoint answers 404, 409, 403, 413, 400 or 502 as an API of the same thing did before it was an operation.</summary>
public static class OperationFailures
{
    /// <summary>What the input names is not there (the note, the person): a web call is answered 404.</summary>
    public const string NotFound = "not-found";

    /// <summary>What the input asks for clashes with what is there (an address another account holds): a web call is answered 409.</summary>
    public const string Conflict = "conflict";

    /// <summary>What the input names is someone else's to change (a draft is its owner's), or a place the operation never writes: a web call is answered 403. It compares the person, never a role.</summary>
    public const string Forbidden = "forbidden";

    /// <summary>What the input carries is larger than the operation takes (a file over a draft's limit): a web call is answered 413.</summary>
    public const string TooLarge = "too-large";

    /// <summary>
    /// The input fits the operation's schema but asks for what the operation never does (a run input named as the Runner's own, a recorded run in
    /// production): a web call is answered 400, as the route of the same request is.
    /// </summary>
    public const string BadRequest = "bad-request";

    /// <summary>
    /// Another server the operation passes the call to did not answer (it is stopped, or the network between them is down): a web call is answered 502. Example: <c>run list</c> on a Runner that is
    /// stopped fails with "runner-1 did not answer".
    /// </summary>
    public const string Upstream = "upstream";
}
