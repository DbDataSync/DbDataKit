using System.Text.Json;
using System.Text.Json.Nodes;
using DbDataKit.Semantic;
using DbDataKit.Semantic.Abstractions;
using DbDataKit.Semantic.Sql;
using DbDataKit.Serving.Semantic;

namespace DbDataGateway.Server.State;

/// <summary>
/// The measures and attributes of its model a saved query asks for: its request's <c>attributes</c>, <c>measures</c>, the names its <c>filters</c> use and the attributes its parameters are <c>for</c>. A query written as
/// semantic SQL is read as the request it translates to.
/// </summary>
internal static class SavedQueryMembers
{
    /// <summary>The members, once each; null when the query cannot be read, so it may use any.</summary>
    public static IReadOnlyList<string>? Of(string model, SavedQueryDef query)
    {
        var request = query.Request;
        if (query.Sql is not null)
        {
            var translation = SemanticSqlTranslator.Translate(query.Sql, model);
            if (!translation.Ok) return null;
            request = translation.Request;
        }
        if (request?["query"] is not JsonObject body) return null;
        var members = new SortedSet<string>(StringComparer.Ordinal);
        try
        {
            foreach (var a in body["attributes"] as JsonArray ?? [])
                if (a?.GetValueKind() == JsonValueKind.String) members.Add(a.GetValue<string>());
            foreach (var m in body["measures"] as JsonArray ?? [])
                if ((m is JsonObject o ? (o["measure"] ?? o["name"] ?? o["id"])?.GetValue<string>() : m?.GetValue<string>()) is { Length: > 0 } measure) members.Add(measure);
            foreach (var f in body["filters"] as JsonArray ?? [])
                if (f is not null) members.UnionWith(Filter.Parse(f).Names());
            foreach (var (_, definition) in query.Parameters)
                if (definition?["for"] is JsonValue v && v.TryGetValue<string>(out var attribute)) members.Add(attribute);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or KeyNotFoundException or JsonException)
        {
            // recovery: a filter that does not read leaves the query counted as using any member, which warns of more, never of less
            return null;
        }
        return [.. members];
    }
}
