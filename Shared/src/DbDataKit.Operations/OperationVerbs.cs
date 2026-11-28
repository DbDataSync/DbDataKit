using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using DbDataKit.Cli;

namespace DbDataKit.Operations;

/// <summary>
/// Operations as command-line verbs: the verb has the operation's name, summary, effect class, traits and output schema, and its options are the input's properties (<c>--title</c> for <c>title</c>, a
/// flag for a boolean, the option again for each item of a list, JSON text for an object). The arguments are read into the typed input and the call goes through <see cref="OperationPipeline"/> like any
/// other, so a refusal reads the same as on the web or over MCP. With <c>--format json</c> the document's <c>data</c> is the operation's output.
/// </summary>
public static class OperationVerbs
{
    /// <summary>A noun whose verbs are these operations (all of the same noun).</summary>
    public static Noun Noun(string summary, IReadOnlyList<Operation> operations, OperationPipeline pipeline, Func<CliContext, OperationCaller> caller, Func<CliContext, IOperationApprover?>? approver = null)
    {
        if (operations.Count == 0 || operations.Any(o => o.Noun != operations[0].Noun)) throw new ArgumentException("A noun's operations share its noun.", nameof(operations));
        return new Noun(operations[0].Noun, summary, [.. operations.Select(o => Verb(o, pipeline, caller, approver))]);
    }

    /// <summary>The verb of one operation.</summary>
    /// <param name="operation">The operation.</param>
    /// <param name="pipeline">The path the call goes through.</param>
    /// <param name="caller">Who runs the command, as the product knows it on this machine.</param>
    /// <param name="approver">Asks the person when the caller is an agent; null: such a step is refused.</param>
    public static Verb Verb(Operation operation, OperationPipeline pipeline, Func<CliContext, OperationCaller> caller, Func<CliContext, IOperationApprover?>? approver = null)
    {
        var options = Options(operation);
        return new Verb(operation.Verb, operation.Summary, operation.Effect, Usage(options), async (args, context) =>
        {
            if (!TryRead(operation, options, args, out var input, out var problem))
            {
                await context.Error.WriteLineAsync(problem);
                await context.Error.WriteLineAsync($"Usage: {operation.Name}{(Usage(options) is { Length: > 0 } usage ? " " + usage : "")}");
                return CliExit.Usage;
            }
            var result = await pipeline.InvokeAsync(operation, caller(context), input, approver?.Invoke(context), null, context.Cancellation);
            if (result.Error is { } error)
            {
                await context.Error.WriteLineAsync(error.Message);
                return error.Kind == OperationErrorKinds.Input ? CliExit.Usage : CliExit.Failure;
            }
            foreach (var (name, node) in result.Output!) context.Data[name] = node?.DeepClone();
            await context.Out.WriteLineAsync(operation.TextOf(result.Value!) ?? result.Output!.ToJsonString(Indented));
            return CliExit.Ok;
        }, operation.OutputSchema.ToJsonString(), operation.Traits);
    }

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private enum Shape { Text, Integer, Number, Flag, List, Json }

    private sealed record Option(string Property, string Name, Shape Shape, Shape ItemShape, bool Required);

    private static List<Option> Options(Operation operation)
    {
        var schema = operation.InputSchema;
        var required = (schema["required"] as JsonArray)?.Select(r => (string?)r).ToHashSet(StringComparer.Ordinal) ?? [];
        var list = new List<Option>();
        foreach (var (property, node) in schema["properties"] as JsonObject ?? [])
        {
            var shape = ShapeOf(node);
            var item = shape == Shape.List ? ShapeOf(node?["items"]) : Shape.Text;
            list.Add(new Option(property, property.Replace('_', '-'), shape, item, required.Contains(property)));
        }
        return [.. list.OrderBy(o => o.Required ? 0 : 1)];
    }

    private static Shape ShapeOf(JsonNode? schema)
    {
        var types = schema?["type"] switch
        {
            JsonValue one when one.TryGetValue<string>(out var t) => [t],
            JsonArray many => many.Select(t => (string?)t).Where(t => t != "null").ToArray(),
            _ => Array.Empty<string?>(),
        };
        if (schema?["enum"] is not null && types.Length == 0) return Shape.Text;
        return types switch
        {
            ["string"] => Shape.Text,
            ["integer"] => Shape.Integer,
            ["number"] => Shape.Number,
            ["boolean"] => Shape.Flag,
            ["array"] => Shape.List,
            _ => Shape.Json,
        };
    }

    private static string Usage(List<Option> options) => string.Join(' ', options.Select(o => o.Shape switch
    {
        Shape.Flag => $"[--{o.Name}]",
        Shape.List => $"[--{o.Name} <{o.Name}>]...",
        _ when o.Required => $"--{o.Name} <{o.Name}>",
        _ => $"[--{o.Name} <{o.Name}>]",
    }));

    private static bool TryRead(Operation operation, List<Option> options, string[] args, out JsonObject input, out string problem)
    {
        input = new JsonObject();
        problem = "";
        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (!arg.StartsWith("--", StringComparison.Ordinal) || arg.Length == 2) { problem = $"'{operation.Name}' takes options only, not '{arg}'."; return false; }
            var name = arg[2..];
            string? inline = null;
            if (name.IndexOf('=') is var eq and >= 0) { inline = name[(eq + 1)..]; name = name[..eq]; }
            var option = options.FirstOrDefault(o => o.Name == name);
            if (option is null) { problem = $"'{operation.Name}' has no option --{name}."; return false; }
            if (option.Shape == Shape.Flag)
            {
                if (inline is not null && !bool.TryParse(inline, out _)) { problem = $"--{name} is a flag: give it alone, or as --{name}=true or --{name}=false."; return false; }
                input[option.Property] = inline is null || bool.Parse(inline);
                continue;
            }
            var text = inline ?? (i + 1 < args.Length ? args[++i] : null);
            if (text is null) { problem = $"--{name} needs a value."; return false; }
            if (option.Shape == Shape.List)
            {
                if (!TryValue(option.ItemShape, text, out var item, out problem)) { problem = $"--{name}: {problem}"; return false; }
                if (input[option.Property] is not JsonArray items) input[option.Property] = items = [];
                items.Add(item);
                continue;
            }
            if (input.ContainsKey(option.Property)) { problem = $"--{name} is given twice."; return false; }
            if (!TryValue(option.Shape, text, out var value, out problem)) { problem = $"--{name}: {problem}"; return false; }
            input[option.Property] = value;
        }
        return true;
    }

    private static bool TryValue(Shape shape, string text, out JsonNode? value, out string problem)
    {
        problem = "";
        value = null;
        switch (shape)
        {
            case Shape.Integer when long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var whole):
                value = whole;
                return true;
            case Shape.Number when double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number):
                value = number;
                return true;
            case Shape.Integer or Shape.Number:
                problem = $"'{text}' is not a number.";
                return false;
            case Shape.Json:
                try { value = JsonNode.Parse(text); return true; }
                catch (JsonException ex) { problem = $"'{text}' is not JSON ({ex.Message})."; return false; }
            default:
                value = text;
                return true;
        }
    }
}
