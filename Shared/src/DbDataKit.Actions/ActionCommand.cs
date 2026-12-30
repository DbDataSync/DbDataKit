using System.Text.Json.Nodes;
using DbDataKit.Cli;
using DbDataKit.Operations;
using DbDataKit.Scripting.Abstractions;

namespace DbDataKit.Actions;

/// <summary>
/// An action as a command: the description every service lists its operations in (<see cref="OperationDescriptions"/>), so an action is offered as an MCP tool, an agent tool and an endpoint under the same rules as a
/// command. The noun is <c>action</c> and the verb the action's name (<c>action submit-claim</c>, the tool <c>action_submit_claim</c>); the summary is its description; the effect class, the traits and the role are
/// the action's; the input schema is closed and has a property per parameter; the output schema is closed and has a property per field of its output.
/// Design: Shared/src/DbDataKit.Actions/README.md
/// </summary>
public static class ActionCommand
{
    /// <summary>The noun of every action's command.</summary>
    public const string Noun = "action";

    /// <summary>The command's description, which <see cref="RelayedOperation.From"/> reads back into an operation.</summary>
    public static JsonObject Describe(ActionDefinition action)
    {
        ArgumentNullException.ThrowIfNull(action);
        var target = action.Declarative is { Key.Count: > 0 } declarative ? new JsonArray([.. declarative.Key.Select(k => (JsonNode)JsonValue.Create(k.Value)!)]) : [];
        return new JsonObject
        {
            ["noun"] = Noun,
            ["verb"] = action.Name,
            ["summary"] = Summary(action),
            ["effect"] = OperationDescriptions.EffectName(action.Effect),
            ["traits"] = new JsonArray([.. action.Traits.Names().Select(n => (JsonNode)JsonValue.Create(n)!)]),
            ["needs"] = new JsonArray(new JsonObject { ["role"] = action.CallerRole }),
            ["rule_kinds"] = new JsonArray(),
            ["channel_input"] = null,
            ["target_input"] = target,
            ["detail_input"] = new JsonArray(),
            ["asks_every_time"] = false,
            ["input_schema"] = InputSchema(action),
            ["output_schema"] = OutputSchema(action),
        };
    }

    /// <summary>One line for the help and the tool's description: the description, else the title, else the name.</summary>
    public static string Summary(ActionDefinition action) => action.Description?.Split('\n')[0].Trim() is { Length: > 0 } line ? line : action.Title ?? action.Name;

    /// <summary>The closed schema of the input: a property per parameter, the required ones listed.</summary>
    public static JsonObject InputSchema(ActionDefinition action) => Closed(action.Parameters);

    /// <summary>
    /// The closed schema of the output: the fields <c>output</c> lists; for a declarative action that lists none, the parameters it was called with (which name the row and give what it wrote) and the state it set
    /// (as text); for a code action that lists none, an empty object.
    /// </summary>
    public static JsonObject OutputSchema(ActionDefinition action)
    {
        if (action.Output is { } output) return Closed(output);
        if (action.Declarative is not { } declarative) return Closed([]);
        var values = action.Parameters.Select(p => p with { Required = false }).ToList();
        if (declarative is { State: { } state, ToState: not null } && values.All(v => v.Name.Value != state.Value)) values.Add(new ActionValue(state, ParameterType.Text));
        return Closed(values);
    }

    private static JsonObject Closed(IReadOnlyList<ActionValue> values)
    {
        var properties = new JsonObject();
        foreach (var value in values) properties[value.Name.Value] = SchemaOf(value);
        var schema = new JsonObject { ["type"] = "object", ["properties"] = properties, ["additionalProperties"] = false };
        var required = values.Where(v => v.Required).Select(v => (JsonNode)JsonValue.Create(v.Name.Value)!).ToArray();
        if (required.Length > 0) schema["required"] = new JsonArray(required);
        return schema;
    }

    private static JsonObject SchemaOf(ActionValue value)
    {
        var schema = value.Type switch
        {
            ParameterType.Number => new JsonObject { ["type"] = "number" },
            ParameterType.Bool => new JsonObject { ["type"] = "boolean" },
            ParameterType.Date => new JsonObject { ["type"] = "string", ["format"] = "date" },
            ParameterType.DateTime => new JsonObject { ["type"] = "string", ["format"] = "date-time" },
            ParameterType.Dropdown => new JsonObject { ["type"] = "string", ["enum"] = new JsonArray([.. (value.Options ?? []).Select(o => (JsonNode)JsonValue.Create(o)!)]) },
            ParameterType.Text => new JsonObject { ["type"] = "string" },
            _ => throw new ArgumentOutOfRangeException(nameof(value), value.Type, "This value type has no JSON schema; add it to ActionCommand.SchemaOf."),
        };
        if (value.Description is { } description) schema["description"] = description;
        return schema;
    }
}
