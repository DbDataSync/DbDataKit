using DbDataKit.Views;
using System.Text.Json;
using DbDataKit.Connections;
using DbDataKit.DataModel;
using DbDataKit.Semantic;
using DbDataKit.State;

namespace DbDataGateway.Server.Serving;

/// <summary>
/// The serving kinds in plan 30's registry (PB01): <c>semantic-model</c>, <c>data-source</c>, <c>entity-model</c>, the knowledge module's <c>knowledge-project</c> and <c>embedding-model</c>, and the apps' <c>app</c>, <c>app-instance</c> and <c>app-nav</c>, next to the views' <c>dashboard</c> and <c>report</c> (those register
/// themselves in <see cref="GatewayViewsPublishing"/>). Each has the validator the per-kind endpoint runs before it publishes, the formats its program reads (24a UC01) and target type <c>serving</c>, mode <c>serve</c>. Slots: a model names the data sources it needs as slots in its manifest (<c>slots</c>, plan 33 SW01), and a version that names one is refused until the channel binds it; a data source has a slot per secret
/// reference its file names (<see cref="DataSourceSlots"/>, plan 30 PB02), bound to the secret of the same name the Gateway holds; the others declare none. A store from <see cref="StoreOf"/> publishes through this registry.
/// </summary>
public static class ServingKinds
{
    public const string TargetType = "serving";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static DefinitionKinds Register(DefinitionKinds kinds)
    {
        kinds.Register(new DefinitionKind(PublishedSemanticModels.DefinitionKind, [TargetType], PublishMode.Serve) { Formats = DefinitionFormats.Of(2), Validator = ValidateModel, FormatOf = ModelFormat, SlotsOf = manifest => SlotsOfModel(PublishedSemanticModels.ContentOf(manifest)?.Slots, SlotAccess.Read) });
        kinds.Register(new DefinitionKind(PublishedDataSources.DefinitionKind, [TargetType], PublishMode.Serve) { Formats = DefinitionFormats.Of(ConnectionDefinition.CurrentVersion), Validator = ValidateDataSource, FormatOf = text => ConnectionDefinitionLoader.FormatOfText(text),
            SlotsOf = DataSourceSlots.Of, HowToBind = DataSourceSlots.HowToBind });
        kinds.Register(new DefinitionKind(PublishedEntityModels.DefinitionKind, [TargetType], PublishMode.Serve) { Formats = DefinitionFormats.Of(DataModelLoader.Version), Validator = ValidateEntityModel, FormatOf = EntityModelFormat, SlotsOf = manifest => SlotsOfModel(EntityModelSlots(manifest), SlotAccess.Write) });
        // the knowledge module's two kinds: a knowledge project (staged, so it is indexed before the channel moves) and the files of the built-in embedding model it embeds with
        DbDataKit.Knowledge.Cli.KnowledgeDefinitions.Register(kinds);
        DbDataKit.Knowledge.Onnx.ModelFiles.Register(kinds);
        return DbDataKit.Apps.AppDefinitions.Register(kinds);
    }

    /// <summary>The whole registry of a Gateway group's shared publish API: the serving kinds and the views' (<see cref="GatewayDefinitionKinds.All"/>).</summary>
    /// <remarks><paramref name="entityModel"/> gives the text of a Store model the group holds by name, which a declarative action is checked against.</remarks>
    public static DefinitionKinds Group(ViewPublishingSources sources, Func<string, string?> entityModel) => DbDataKit.Actions.ActionDefinitions.Register(Register(ViewDefinitions.Register(new DefinitionKinds(), sources)), entityModel);

    /// <summary>The registry of the serving kinds published through <see cref="DefinitionStore"/> (the views' two have their own publisher, with the validator's sources).</summary>
    public static DefinitionKinds All { get; } = Register(new DefinitionKinds());

    /// <summary>The store over the group's state whose publishes go through <see cref="All"/>.</summary>
    public static DefinitionStore StoreOf(StateDatabase state) => new DefinitionStore(state).WithRegistry(All, TargetType);

    /// <summary>
    /// The slots a model names (plan 33 SW01): one for each data source the manifest lists in <c>slots</c>, named by the data source. A group binds the slot once in a channel, to the data source of the same name; until it does, the version is refused naming the slot.
    /// A semantic model only reads, so its slots are <see cref="SlotAccess.Read"/> (a channel without a binding reads production's); an entity model writes its tables, so its slot is a write slot.
    /// </summary>
    internal static IReadOnlyList<DefinitionSlot> SlotsOfModel(IReadOnlyList<string>? names, SlotAccess access) =>
        [.. (names ?? []).Where(n => !string.IsNullOrWhiteSpace(n)).Distinct(StringComparer.Ordinal).Select(n => new DefinitionSlot(n, $"the data source '{n}' this version reads from{(access == SlotAccess.Write ? " and writes to" : "")}", access))];

    private static IReadOnlyList<string>? EntityModelSlots(string manifest)
    {
        try { return JsonSerializer.Deserialize<PublishedEntityModels.Content>(manifest, Json)?.Slots; }
        catch (JsonException) { return null; }
    }

    // what the format of a manifest is when a publish (the shared API) does not say: what the per-kind routes record, read from the content
    private static int? ModelFormat(string manifest)
    {
        try { return PublishedSemanticModels.ContentOf(manifest) is { } content ? CatalogLoader.LoadText(content.Catalog, "semantic-model").Format : null; }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return null; }
    }

    private static int? EntityModelFormat(string manifest)
    {
        try { return JsonSerializer.Deserialize<PublishedEntityModels.Content>(manifest, Json) is { Model: { Length: > 0 } model } ? DataModelLoader.Load(model, "model.yaml").Model?.SchemaVersion : null; }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return null; }
    }

    private static string? ValidateModel(DefinitionCandidate candidate)
    {
        try
        {
            var content = JsonSerializer.Deserialize<ModelContent>(candidate.Manifest, Json);
            if (content?.Catalog is null) return "The content is not a published model.";
            CatalogLoader.LoadText(content.Catalog, $"{candidate.Kind}/{candidate.Name}");
            return null;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return "The catalog does not load: " + ex.Message; }
    }

    private sealed record ModelContent(string? Catalog);

    private static string? ValidateDataSource(DefinitionCandidate candidate)
    {
        var loaded = ConnectionDefinitionLoader.LoadDatabaseConnection(candidate.Manifest, candidate.Name + ".yaml");
        return loaded.Ok ? null : "The data source is not valid: " + string.Join("; ", loaded.Diagnostics.Select(d => d.Message));
    }

    private static string? ValidateEntityModel(DefinitionCandidate candidate)
    {
        try
        {
            var content = JsonSerializer.Deserialize<PublishedEntityModels.Content>(candidate.Manifest, Json);
            if (content is null || string.IsNullOrEmpty(content.Model)) return "The content is not a published entity model.";
            var loaded = DataModelLoader.Load(content.Model, candidate.Name + ".yaml");
            return loaded.Ok ? null : "The model does not load: " + string.Join("; ", loaded.Diagnostics.Select(d => d.ToString()));
        }
        catch (JsonException ex) { return "The content is not a published entity model: " + ex.Message; }
    }
}
