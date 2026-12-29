using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using DbDataKit.Config.Yaml;

namespace DbDataKit.Agents.Evaluation;

/// <summary>
/// The <c>fixtures</c> of a test of an agent, an evaluation case or a scripted conversation: what each tool returns, by the tool's name, as the text the tool gives back (a mapping or a list is given back as JSON).
/// </summary>
internal static partial class FixtureReader
{
    [GeneratedRegex("^[A-Za-z0-9_.:-]+$")]
    public static partial Regex ToolName();

    public static List<KeyValuePair<string, string>> Read(YamlNode? node, int maximum, Action<YamlNode, string, string?> bad)
    {
        var fixtures = new List<KeyValuePair<string, string>>();
        if (node is null) return fixtures;
        if (node is not YamlMapping fm || fm.Entries.Count > maximum)
        {
            bad(node, $"`fixtures` is a mapping of up to {maximum} tools, each to what it returns when the agent calls it.", "Example: `user_list: { users: [{ name: Ana }] }`.");
            return fixtures;
        }
        foreach (var e in fm.Entries)
        {
            if (!ToolName().IsMatch(e.Key.Value)) bad(e.Key, $"`{e.Key.Value}` is not a tool's name: a fixture is named after the tool it answers, as the agent's tools are named (`user_list`).", null);
            else if (e.Value is YamlScalar { Value.Length: > 0 } v) fixtures.Add(new(e.Key.Value, v.Value));
            else if (e.Value is YamlMapping or YamlSequence) fixtures.Add(new(e.Key.Value, ToJson(e.Value)?.ToJsonString() ?? "null"));
            else bad(e.Value, $"The fixture `{e.Key.Value}` is what the tool returns: a text, or a mapping or a list.", null);
        }
        return fixtures;
    }

    /// <summary>A YAML node as JSON, where a plain scalar is a boolean, a number or null when it reads as one and a quoted one is always text.</summary>
    public static JsonNode? ToJson(YamlNode node) => node switch
    {
        YamlScalar { Quoted: true } s => JsonValue.Create(s.Value),
        YamlScalar s when s.Value is "true" or "false" => JsonValue.Create(s.Value == "true"),
        YamlScalar s when s.Value is "null" or "~" or "" => null,
        YamlScalar s when long.TryParse(s.Value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n) => JsonValue.Create(n),
        YamlScalar s when double.TryParse(s.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && double.IsFinite(d) => JsonValue.Create(d),
        YamlScalar s => JsonValue.Create(s.Value),
        YamlSequence q => new JsonArray([.. q.Items.Select(ToJson)]),
        YamlMapping m => new JsonObject(m.Entries.Select(e => KeyValuePair.Create(e.Key.Value, ToJson(e.Value)))),
        _ => null,
    };
}
