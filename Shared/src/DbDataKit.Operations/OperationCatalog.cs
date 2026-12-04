using System.Text.RegularExpressions;
using DbDataKit.Cli;

namespace DbDataKit.Operations;

/// <summary>
/// The operations a service offers. It refuses to be made, naming the operation, when one breaks the rules every adapter relies on: a noun and a verb of lower-case words, a summary, a role, the traits
/// its effect class implies, a server named in lower-case words, rule kinds that are not the generic ones, a channel input the input has, target inputs that are text or number properties of the input,
/// needs that each name a role and, for an object, a kind and a text or number property of the input (a need written over another type than the input's is refused too), an output that is a JSON
/// object, and a name no other operation has.
/// </summary>
public sealed partial class OperationCatalog
{
    private readonly Operation[] _operations;

    public OperationCatalog(IEnumerable<Operation> operations)
    {
        _operations = [.. operations];
        var names = new HashSet<string>(StringComparer.Ordinal);
        var tools = new HashSet<string>(StringComparer.Ordinal);
        foreach (var operation in _operations)
        {
            if (Problem(operation) is { } problem) throw new ArgumentException(problem);
            if (!names.Add(operation.Name)) throw new ArgumentException($"Two operations are named '{operation.Name}'.");
            if (!tools.Add(operation.ToolName)) throw new ArgumentException($"Two operations have the tool name '{operation.ToolName}'.");
        }
    }

    public IReadOnlyList<Operation> Operations => _operations;

    /// <summary>The operation of this name (<c>note add</c>) or tool name (<c>note_add</c>), or null.</summary>
    public Operation? Find(string name) => _operations.FirstOrDefault(o => o.Name == name || o.ToolName == name);

    /// <summary>What breaks the rules in one operation, as one sentence naming it; null when nothing does.</summary>
    public static string? Problem(Operation operation)
    {
        ArgumentNullException.ThrowIfNull(operation);
        if (!Word().IsMatch(operation.Noun) || !Word().IsMatch(operation.Verb))
            return $"The operation '{operation.Name}' needs a noun and a verb of lower-case letters, digits and hyphens.";
        if (operation.Server is { } server && !Word().IsMatch(server))
            return $"The operation '{operation.Name}' names its server in other than lower-case letters, digits and hyphens.";
        if (string.IsNullOrWhiteSpace(operation.Summary)) return $"The operation '{operation.Name}' has no summary (the help line and the tool's description).";
        if (operation.Needs.Count == 0 || operation.Needs.Any(n => string.IsNullOrWhiteSpace(n.Role))) return $"The operation '{operation.Name}' names no role, so nothing would allow it.";
        var implied = TraitTable.For(operation.Effect) & TraitTable.Changing;
        if ((operation.Traits & implied) != implied)
            return $"The operation '{operation.Name}' declares traits ({string.Join(", ", operation.Traits.Names())}) that leave out what its effect class implies ({string.Join(", ", implied.Names())}); an operation may add traits, never drop one.";
        if (operation.RuleKinds.FirstOrDefault(k => OperationRules.Generic.Contains(k) || !Word().IsMatch(k)) is { } kind)
            return $"The operation '{operation.Name}' lists the rule kind '{kind}': a kind it accepts is a lower-case word that is not one of the generic kinds ({string.Join(", ", OperationRules.Generic)}).";
        if (operation.RuleKinds.Distinct(StringComparer.Ordinal).Count() != operation.RuleKinds.Count) return $"The operation '{operation.Name}' lists a rule kind twice.";
        System.Text.Json.Nodes.JsonObject output;
        try { output = operation.OutputSchema; }
        catch (ArgumentException ex) { return ex.Message; }
        if (output["type"]?.ToString() != "object") return $"The output of the operation '{operation.Name}' is not a JSON object; an output is an object so a later stage can shape its fields.";
        System.Text.Json.Nodes.JsonObject input;
        try { input = operation.InputSchema; }
        catch (ArgumentException ex) { return $"The input of the operation '{operation.Name}': {ex.Message}"; }
        if (operation.ChannelInput is { } channel && !IsText(input["properties"]?[channel]))
            return $"The operation '{operation.Name}' says its input names the channel in '{channel}', and its input has no text property of that name.";
        if (operation.TargetInput.FirstOrDefault(target => !IsScalar(input["properties"]?[target])) is { } notScalar)
            return $"The operation '{operation.Name}' says its input names its target in '{notScalar}', and its input has no text or number property of that name.";
        if (operation.TargetInput.Distinct(StringComparer.Ordinal).Count() != operation.TargetInput.Count) return $"The operation '{operation.Name}' names a target input twice.";
        if (operation.DetailInput.FirstOrDefault(detail => !IsScalar(input["properties"]?[detail])) is { } notScalarDetail)
            return $"The operation '{operation.Name}' says its audit details name '{notScalarDetail}', and its input has no text or number property of that name.";
        if (operation.DetailInput.Distinct(StringComparer.Ordinal).Count() != operation.DetailInput.Count || operation.DetailInput.Intersect(operation.TargetInput, StringComparer.Ordinal).Any())
            return $"The operation '{operation.Name}' names a detail input twice, or as a target input too.";
        foreach (var need in operation.Needs)
        {
            if (need.InputType is { } type && type != operation.InputType)
                return $"The operation '{operation.Name}' has the need {need}, written over the type {type.Name}; its input is {operation.InputType.Name}.";
            if ((need.Kind is null) != (need.Input is null) || (need.Kind is { } needKind && !Word().IsMatch(needKind)))
                return $"The operation '{operation.Name}' has the need {need}: a need on an object names the object's kind, a lower-case word, and the input property that names it.";
            foreach (var property in new[] { need.Input, need.ServerInput })
                if (property is not null && !IsScalar(input["properties"]?[property]))
                    return $"The operation '{operation.Name}' has the need {need}, and its input has no text or number property '{property}'.";
        }
        if (operation.Needs.Distinct().Count() != operation.Needs.Count) return $"The operation '{operation.Name}' lists a need twice.";
        return null;
    }

    private static bool IsText(System.Text.Json.Nodes.JsonNode? schema) => schema?["type"] switch
    {
        System.Text.Json.Nodes.JsonValue one => one.ToString() == "string",
        System.Text.Json.Nodes.JsonArray many => many.Any(t => t?.ToString() == "string"),
        _ => false,
    };

    private static bool IsScalar(System.Text.Json.Nodes.JsonNode? schema) => schema?["type"] switch
    {
        System.Text.Json.Nodes.JsonValue one => one.ToString() is "string" or "integer" or "number",
        System.Text.Json.Nodes.JsonArray many => many.Any(t => t?.ToString() is "string" or "integer" or "number"),
        _ => false,
    };

    [GeneratedRegex("^[a-z][a-z0-9]*(-[a-z0-9]+)*$")]
    private static partial Regex Word();
}
