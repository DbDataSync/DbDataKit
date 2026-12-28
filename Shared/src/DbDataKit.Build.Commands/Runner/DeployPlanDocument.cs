using System.Text.Json;
using System.Text.Json.Nodes;

namespace DbDataKit.Build.Commands.Runner;

/// <summary>
/// The two forms of the document of <see cref="BuildOperations.DeployPlan"/>: what the person who started the run is answered, and what the run may keep.
/// </summary>
public static class DeployPlanDocument
{
    /// <summary>The command's document for the answer: the plan cut down to its id and its steps without their texts, since the plan's text is answered beside it.</summary>
    public static JsonObject Answered(JsonDocument document)
    {
        var copy = (JsonObject)JsonNode.Parse(document.RootElement.GetRawText())!;
        if (copy["data"] is not JsonObject data) return copy;
        data.Remove("inputs");
        if (data["plan"] is JsonObject plan)
            data["plan"] = new JsonObject
            {
                ["id"] = plan["id"]?.DeepClone(),
                ["steps"] = new JsonArray([.. ((plan["steps"] as JsonArray)?.OfType<JsonObject>() ?? []).Select(s => (JsonNode?)new JsonObject
                {
                    ["id"] = s["id"]?.DeepClone(), ["type"] = s["type"]?.DeepClone(), ["object"] = s["object"]?.DeepClone(), ["description"] = s["description"]?.DeepClone(), ["risk"] = s["risk"]?.DeepClone(),
                })]),
            };
        return copy;
    }

    /// <summary>What a run records: the connection, the plan's id, the ids of the open questions, what was blocked or skipped and the codes of the findings. No value of an input or of a question's evidence.</summary>
    public static JsonDocument Kept(JsonDocument document)
    {
        var root = (JsonObject)JsonNode.Parse(document.RootElement.GetRawText())!;
        var data = root["data"] as JsonObject ?? [];
        var kept = new JsonObject();
        foreach (var name in new[] { "connection", "blocked", "skipped" })
            if (data[name] is { } value) kept[name] = value.DeepClone();
        if (data["plan"] is JsonObject plan) kept["plan"] = new JsonObject { ["id"] = plan["id"]?.DeepClone() };
        if (data["open_questions"] is JsonArray open)
            kept["open_questions"] = new JsonArray([.. open.OfType<JsonObject>().Select(q => (JsonNode?)new JsonObject { ["id"] = q["id"]?.DeepClone() })]);
        var found = (root["diagnostics"] as JsonArray)?.OfType<JsonObject>().Select(d => d["code"]?.DeepClone()) ?? [];
        return JsonDocument.Parse(new JsonObject { ["data"] = kept, ["diagnostics"] = new JsonArray([.. found]) }.ToJsonString());
    }
}
