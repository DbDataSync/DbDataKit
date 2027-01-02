using System.Text.Json;
using System.Text.Json.Nodes;
using DbDataKit.DataModel;
using DbDataKit.Lineage;
using DbDataKit.Semantic;
using DbDataKit.State;

namespace DbDataKit.Views;

/// <summary>
/// The members of a model a Gateway serves, by name with their types: a semantic model's attributes and measures, an entity model's <c>entity.column</c>. They are read from a published version's content (the JSON whose <c>catalog</c>
/// or <c>model</c> is the file's text) or from that text; null when either does not read, which whoever stores or loads it says in its own words.
/// </summary>
public static class ModelMembers
{
    public static IReadOnlyDictionary<string, string>? Of(string kind, string? content)
    {
        if (content is null) return null;
        try
        {
            var root = JsonNode.Parse(content) as JsonObject;
            var key = kind == DefinitionKindNames.SemanticModel ? "catalog" : "model";
            return (root?[key] ?? root?[char.ToUpperInvariant(key[0]) + key[1..]])?.GetValue<string>() is { } text ? OfText(kind, text) : null;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            // recovery: a manifest that does not read is refused by the call that stores it
            return null;
        }
    }

    public static IReadOnlyDictionary<string, string>? OfText(string kind, string text)
    {
        if (kind == DefinitionKindNames.EntityModel)
            return DataModelLoader.Load(text, "model.yaml").Model is { } model
                ? model.Entities.SelectMany(e => e.Attributes.Select(a => (Name: $"{e.Name}.{a.Name}", a.Type))).ToDictionary(m => m.Name, m => m.Type, StringComparer.Ordinal)
                : null;
        try
        {
            var doc = CatalogLoader.LoadText(text).Doc;
            return doc.Attributes.Select(a => (Name: a.Key, a.Value.Type)).Concat(doc.Measures.Select(m => (Name: m.Key, m.Value.Type))).ToDictionary(m => m.Name, m => m.Type, StringComparer.Ordinal);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // recovery: the catalog readers throw what the YAML and JSON readers do; a publish refuses such a text in its own words
            return null;
        }
    }

    /// <summary>
    /// What a document uses that the models served in <paramref name="channel"/> no longer have: "'revenue' of the semantic model 'finance' is gone.", one sentence per member; null when it lacks nothing it names. A model
    /// that is not served at all, or a use that does not name its members, is left to the checks and the query that run.
    /// </summary>
    public static string? Gone(ViewDocument document, DefinitionStore store, string channel = DefinitionStore.Production)
    {
        var gone = new List<string>();
        foreach (var use in ViewDefinitions.Uses(document))
        {
            if (use.Members is null || store.Current(use.Kind, use.Model.ToLowerInvariant(), channel) is not { } served || Of(use.Kind, served.Content) is not { } members) continue;
            gone.AddRange(use.Members.Where(m => !members.ContainsKey(m)).Select(m => $"'{m}' of the {MemberCompatibility.ModelWords(use.Kind)} '{use.Model}' is gone."));
        }
        return gone.Count == 0 ? null : string.Join(" ", gone);
    }
}
