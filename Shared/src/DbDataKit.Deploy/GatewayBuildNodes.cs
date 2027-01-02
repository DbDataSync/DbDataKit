using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DbDataKit.Apps;
using DbDataKit.Lineage;
using DbDataKit.State;
using DbDataKit.State.Api;
using DbDataKit.Views;

namespace DbDataKit.Deploy;

/// <summary>
/// The node of each definition a build sends to a Gateway (<see cref="GatewayNodes"/>), written by the build and sent with the version as its file <see cref="PackageLineage.Path"/>. A Build project's models folder
/// (<c>artifact/gateway/</c>) holds one file per semantic model and per page under <c>lineage/&lt;kind&gt;/&lt;name&gt;.json</c>; a built app holds its own as <c>lineage/design.json</c> among the files of its package.
/// Design: docs/lineage.md#nodes-of-what-a-gateway-serves
/// </summary>
public static class GatewayBuildNodes
{
    /// <summary>The folder of the node files in a Build project's models folder.</summary>
    public const string Folder = "lineage";

    private static readonly UTF8Encoding Utf8 = new(false);

    /// <summary>Where a build keeps the node of the definition <paramref name="kind"/>/<paramref name="name"/> under the models folder.</summary>
    public static string FileOf(string kind, string name) => $"{Folder}/{kind}/{name}.json";

    /// <summary>
    /// Writes the node of each semantic model <c>gateway.json</c> of <paramref name="folder"/> lists, in the project <paramref name="project"/>: its tables are named by the data sources the model is published over, each with the engine
    /// <c>gateway.json</c> gives it. Returns the definition names written; a catalog that does not read is left without a node and said in <paramref name="notes"/>.
    /// </summary>
    public static IReadOnlyList<string> WriteModels(string folder, string project, List<string> notes)
    {
        var manifestPath = Path.Combine(folder, "gateway.json");
        if (!File.Exists(manifestPath)) return [];
        JsonObject manifest;
        try { manifest = JsonNode.Parse(File.ReadAllText(manifestPath)) as JsonObject ?? throw new JsonException("not an object"); }
        catch (JsonException ex)
        {
            // recovery: the publish refuses this gateway.json in its own words; the build says why the models have no node
            notes.Add($"gateway.json is not a document ({ex.Message}), so its models have no node.");
            return [];
        }
        var engines = ((manifest["data_sources"] as JsonArray)?.OfType<JsonObject>() ?? [])
            .Where(d => Text(d["name"]) is not null && Text(d["engine"]) is not null).ToDictionary(d => Text(d["name"])!, d => Text(d["engine"])!, StringComparer.Ordinal);
        var written = new List<string>();
        foreach (var entry in (manifest["models"] as JsonArray)?.OfType<JsonObject>() ?? [])
        {
            if (Text(entry["name"]) is not { } name || Text(entry["file"]) is not { } file) continue;
            var definition = name.ToLowerInvariant();
            JsonObject catalog;
            try { catalog = JsonNode.Parse(File.ReadAllText(Path.Combine(folder, file))) as JsonObject ?? throw new JsonException("not an object"); }
            catch (Exception ex) when (ex is JsonException or IOException)
            {
                // recovery: the model is published as the build made it, without a node, and the build says why
                notes.Add($"The catalog of {name} ({file}) cannot be read ({ex.Message}), so the model has no node.");
                continue;
            }
            var sources = ((entry["sources"] as JsonObject) ?? []).Where(s => Text(s.Value) is not null).ToDictionary(s => s.Key, s => Text(s.Value)!, StringComparer.Ordinal);
            var node = GatewayNodes.SemanticModel(project, definition, catalog, sources, engines.GetValueOrDefault, notes);
            Write(folder, DefinitionKindNames.SemanticModel, definition, node);
            written.Add(definition);
        }
        return written;
    }

    /// <summary>
    /// Writes the node of the page <paramref name="name"/> (<paramref name="text"/>, a <c>page/1</c> document of either kind) in <paramref name="project"/>: it reads the semantic models its widgets query and the Store models its
    /// <c>store</c> queries read, with the members they use (<see cref="ViewDefinitions.Uses"/>), each typed as the catalog of the models folder gives it when the project builds the model. A document that does not load gets no
    /// node (the Gateway refuses it in its own words); returns whether one was written.
    /// </summary>
    public static bool WritePage(string folder, string project, string name, string text)
    {
        var definition = name.ToLowerInvariant();
        if (ViewsLoader.Load(text, ViewDefinitions.FileName(ViewDefinitions.Page, definition, text)).Document is not { } document) return false;
        var types = CatalogTypes(folder);
        Write(folder, DefinitionKindNames.Page, definition, GatewayNodes.Page(project, definition,
            ViewDefinitions.Uses(document).Select(u => new DefinitionRead(u.Kind, u.Model, u.Members, u.Kind == DefinitionKindNames.SemanticModel ? types.GetValueOrDefault(u.Model) : null))));
        return true;
    }

    /// <summary>
    /// Writes the node of the app a build made in <paramref name="appFolder"/> as <see cref="PackageLineage.Path"/>, a file of its package, in <paramref name="project"/>: it reads the semantic models and the entity models its manifest lists, and
    /// writes each entity model with an entity it may write or propose a change to. An app of views alone (no <c>entry</c>) reads of each semantic model the members its dashboards and reports use; an app with code may ask a listed
    /// model for any member, so its reads list none, and so do the entity models, whose entities the manifest grants whole.
    /// </summary>
    public static void WriteApp(string appFolder, string project, AppManifest manifest)
    {
        var written = manifest.Models.Where(m => m.Entities.Values.Any(o => o.HasFlag(DataOperations.Write) || o.HasFlag(DataOperations.ChangeRequest))).Select(m => m.Model);
        var uses = new List<DefinitionRead>();
        if (manifest.Entry is null)
            foreach (var view in manifest.Views)
            {
                var path = Path.Combine(appFolder, view.Replace('/', Path.DirectorySeparatorChar));
                if (!File.Exists(path)) continue;
                var text = File.ReadAllText(path);
                if (!ViewSpecLoader.IsDocument(text) || ViewsLoader.Load(text, view).Document is not { } document) continue;
                uses.AddRange(ViewDefinitions.Uses(document).Where(u => u.Kind == DefinitionKindNames.SemanticModel).Select(u => new DefinitionRead(u.Kind, u.Model, u.Members)));
            }
        var used = uses.Select(u => u.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var reads = uses.Where(u => manifest.SemanticModels.Contains(u.Name, StringComparer.OrdinalIgnoreCase))
            .Concat(manifest.SemanticModels.Where(m => !used.Contains(m)).Select(m => new DefinitionRead(DefinitionKindNames.SemanticModel, m, null)))
            .Concat(manifest.Models.Select(m => new DefinitionRead(DefinitionKindNames.EntityModel, m.Model, null)));
        var node = GatewayNodes.App(project, manifest.Name, reads, written);
        var file = Path.Combine(appFolder, PackageLineage.Path.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, GatewayNodes.Write(node), Utf8);
    }

    // the member types of each semantic model the models folder holds, by the model's definition name; a catalog that does not read gives none (WriteModels says why)
    private static Dictionary<string, IReadOnlyDictionary<string, string>> CatalogTypes(string folder)
    {
        var types = new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.Ordinal);
        var manifestPath = Path.Combine(folder, "gateway.json");
        if (!File.Exists(manifestPath)) return types;
        try
        {
            if (JsonNode.Parse(File.ReadAllText(manifestPath)) is not JsonObject manifest) return types;
            foreach (var entry in (manifest["models"] as JsonArray)?.OfType<JsonObject>() ?? [])
            {
                if (Text(entry["name"]) is not { } name || Text(entry["file"]) is not { } file) continue;
                try
                {
                    if (JsonNode.Parse(File.ReadAllText(Path.Combine(folder, file))) is JsonObject catalog) types[name.ToLowerInvariant()] = GatewayNodes.MemberTypes(catalog);
                }
                catch (Exception ex) when (ex is JsonException or IOException)
                {
                    // recovery: the page's reads of this model carry no types; WriteModels says why the catalog does not read
                }
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            // recovery: no types; WriteModels says why gateway.json does not read
        }
        return types;
    }

    /// <summary>The file a version of <paramref name="kind"/>/<paramref name="name"/> carries, from the models folder <paramref name="folder"/>; null when the build wrote none.</summary>
    public static DefinitionFile? FileFor(string folder, string kind, string name)
    {
        var path = Path.Combine(folder, FileOf(kind, name).Replace('/', Path.DirectorySeparatorChar));
        return File.Exists(path) ? new DefinitionFile(PackageLineage.Path, File.ReadAllBytes(path), "application/json") : null;
    }

    private static void Write(string folder, string kind, string name, PackageNode node)
    {
        var path = Path.Combine(folder, FileOf(kind, name).Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, GatewayNodes.Write(node), Utf8);
    }

    private static string? Text(JsonNode? node) => node is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
}
