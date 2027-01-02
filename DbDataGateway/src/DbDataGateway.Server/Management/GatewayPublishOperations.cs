using System.ComponentModel;
using System.Text.Json.Nodes;
using DbDataKit.Cli;
using DbDataKit.Lineage;
using DbDataKit.Operations;
using DbDataKit.Web.Trust;

namespace DbDataGateway.Server.Management;

/// <summary>
/// One call of the Gateway's management API (a method and a path under <c>/api/v1</c>, such as <c>apps/sales</c>, with its body) as the person an operation runs for.
/// </summary>
public delegate Task<ManagementResult> GatewayManagementRequest(string method, string path, string? body, OperationCaller caller, CancellationToken cancellationToken);

/// <summary>The input of an operation on one published thing, by its name.</summary>
public sealed record GatewayNameInput([property: Description("The name, as the list gives it.")] string Name);

/// <summary>The input of <c>semantic-model publish</c>.</summary>
public sealed record GatewaySemanticModelPublishInput(
    [property: Description("The model's name: a letter followed by letters, digits, '.', '_' or '-' (up to 64).")] string Name,
    [property: Description("The model's catalog, in YAML.")] string Catalog,
    [property: Description("Each source of the catalog and the data source of this Gateway it reads, such as {\"sales\": \"warehouse\"}.")] IReadOnlyDictionary<string, string> Sources,
    [property: Description("The version semantic-model definition gave, so a change made since is refused; leave out to create the model.")] int? ExpectedVersion = null,
    [property: Description("For an Analysis Services source: the source and the secret reference of its connection.")] IReadOnlyDictionary<string, string>? Ssas = null,
    [property: Description("Go ahead although the change removes or retypes a member that a published definition or something a person saved uses (the compatibility warning, 409 code compatibility); the Gateway keeps the confirmation in its audit.")] bool ConfirmCompatibility = false);

/// <summary>A semantic model published on this Gateway: its current version, how many it has, who manages it, and what this instance serves of it.</summary>
public sealed record GatewaySemanticModelLine(string Name, int? CurrentVersion, int Versions, string? ManagedBy, bool Served, int? ServedVersion, int? FailedVersion, string? Failure);

/// <summary>The semantic models published on this Gateway.</summary>
public sealed record GatewaySemanticModelLines(IReadOnlyList<GatewaySemanticModelLine> Models);

/// <summary>A source of a published model and the data source it reads.</summary>
public sealed record GatewaySemanticModelSource(string Source, string DataSource);

/// <summary>A version of a published model: who published it and when.</summary>
public sealed record GatewaySemanticModelVersion(int Version, string? PublishedBy, string? ManagedBy, string? PublishedAt);

/// <summary>A published model's definition: its catalog, the data source each source reads, and its versions.</summary>
public sealed record GatewaySemanticModelDefinition(string Name, int? CurrentVersion, string Catalog, IReadOnlyList<GatewaySemanticModelSource> Sources, IReadOnlyList<GatewaySemanticModelVersion> Versions);

/// <summary>A model published: its version, whether it is new or unchanged, the data sources it adopted, and warnings about its access rules.</summary>
public sealed record GatewaySemanticModelPublished(string Name, int Version, bool Created, bool Unchanged, IReadOnlyList<string> Adopted, IReadOnlyList<string> Warnings);

/// <summary>The input of <c>semantic-model rollback</c>.</summary>
public sealed record GatewaySemanticModelRollbackInput(
    [property: Description("The name.")] string Name,
    [property: Description("The version to serve again; the one before the current when left out.")] int? To = null,
    [property: Description("Go ahead although the change removes or retypes a member that a published definition or something a person saved uses (the compatibility warning, 409 code compatibility); the Gateway keeps the confirmation in its audit.")] bool ConfirmCompatibility = false);

/// <summary>The input of <c>semantic-model remove</c>.</summary>
public sealed record GatewaySemanticModelRemoveInput(
    [property: Description("The name, as the list gives it.")] string Name,
    [property: Description("Go ahead although the change removes or retypes a member that a published definition or something a person saved uses (the compatibility warning, 409 code compatibility); the Gateway keeps the confirmation in its audit.")] bool ConfirmCompatibility = false);

/// <summary>The input of <c>app rollback</c>.</summary>
public sealed record GatewayRollbackInput(
    [property: Description("The name.")] string Name,
    [property: Description("The version to serve again; the one before the current when left out.")] int? To = null);

/// <summary>A switch of the version served: from which to which.</summary>
public sealed record GatewayRolledBack(string Name, int? Version, int? FromVersion);

/// <summary>Something that stopped being served.</summary>
public sealed record GatewayRemoved(string Name, bool Removed);

/// <summary>An app published on this Gateway: the version it serves, its title, kind and trust, who published it, and the instances that run it.</summary>
public sealed record GatewayAppLine(string Name, int Version, IReadOnlyList<int> Versions, string? Title, string? Kind, string? Trust, string? PublishedBy, string? PublishedAt, IReadOnlyList<string> Instances);

/// <summary>The apps published on this Gateway.</summary>
public sealed record GatewayAppLines(IReadOnlyList<GatewayAppLine> Apps);

/// <summary>A version of an app: who published it and when, whether it serves, its content hash and the approval standing for those bytes.</summary>
public sealed record GatewayAppVersion(int Version, string? Trust, string? PublishedBy, string? PublishedAt, string? Note, bool Serving, string? Hash, string? ApprovalId, int Files);

/// <summary>An app with every version.</summary>
public sealed record GatewayAppShown(string Name, int? Serving, IReadOnlyList<GatewayAppVersion> Versions);

/// <summary>The input of <c>app publish</c>.</summary>
public sealed record GatewayAppPublishInput(
    [property: Description("The app's name.")] string Name,
    [property: Description("The app's manifest, app.yaml, as text.")] string Manifest,
    [property: Description("Each file of the app by its path, with its content in base64.")] IReadOnlyDictionary<string, string> Files,
    [property: Description("What this version changes, kept with it.")] string? Note = null);

/// <summary>An app version published.</summary>
public sealed record GatewayAppPublished(string Name, int Version, int Files, string? PublishedBy, string? Channel);

/// <summary>An instance of an app: the app and version it runs (pinned, or following what the app serves), its title, address and settings and bindings by name, and what stops it.</summary>
public sealed record GatewayAppInstanceLine(string Name, string App, string? Title, int? Pin, bool Follows, int? AppVersion, string? Path, string? Address, bool? RunsAsAsked, string? Problem,
    IReadOnlyList<string> Settings, IReadOnlyList<string> Bindings, string? Channel = null, string? Previews = null);

/// <summary>The instances of apps on this Gateway.</summary>
public sealed record GatewayAppInstanceLines(IReadOnlyList<GatewayAppInstanceLine> Instances, string? AppsAddress);

/// <summary>The input of <c>app-instance save</c>.</summary>
public sealed record GatewayAppInstanceSaveInput(
    [property: Description("The instance's name, unique in the Gateway group; it is served at /-/apps/<name>/.")] string Name,
    [property: Description("The app it runs.")] string App,
    [property: Description("The version of the app it runs; it follows the version the app serves when left out.")] int? Pin = null,
    [property: Description("Its title.")] string? Title = null,
    [property: Description("Its settings, by name.")] IReadOnlyDictionary<string, string>? Settings = null,
    [property: Description("What each of the app's bindings names on this Gateway, such as a semantic model, by binding.")] IReadOnlyDictionary<string, string>? Bindings = null,
    [property: Description("The channel whose app versions it runs; production when left out.")] string? Channel = null,
    [property: Description("The instance this one previews: who may open it, its settings and bindings are that instance's, and it writes only to its own draft layer, while its setting preview.writes is on.")] string? Previews = null,
    [property: Description("Whether this makes a new instance: a name that is taken is then refused instead of changed.")] bool Create = false,
    [property: Description("The models of bindings that are preview bindings: what the instance writes to them is kept in its own draft layer and the bound data is not changed.")] IReadOnlyList<string>? PreviewBindings = null);

/// <summary>An instance saved: the app and version it runs, its channel, and its address.</summary>
public sealed record GatewayAppInstanceSaved(string Name, string App, int? Version, string? Path, string? Address, string? Channel = null, IReadOnlyList<string>? Warnings = null);

/// <summary>The input of <c>data-source schema</c>.</summary>
public sealed record GatewayDataSourceSchemaInput([property: Description("The data source.")] string Name);

/// <summary>A column of a table or view: its type as text, whether it may be null, and whether it is part of the primary key.</summary>
public sealed record GatewaySchemaColumn(string Name, string? Type, bool Nullable, bool Key);

/// <summary>A table or a view of a data source with its columns.</summary>
public sealed record GatewaySchemaTable(string? Schema, string Name, string Kind, IReadOnlyList<GatewaySchemaColumn> Columns);

/// <summary>What a data source's catalog holds: its tables and views with their columns; never a row, the login or the address.</summary>
public sealed record GatewayDataSourceSchema(string DataSource, string? Engine, string? GeneratedAt, IReadOnlyList<GatewaySchemaTable> Tables, bool Truncated);

/// <summary>The input of <c>data-source adopt</c>.</summary>
public sealed record GatewayDataSourceAdoptInput(
    [property: Description("The data source, made by hand on this Gateway.")] string Name,
    [property: Description("The client that takes it over, by its id (a Workspace server's publisher key, for example).")] string Client);

/// <summary>A data source taken over by a client: who manages it now and its version.</summary>
public sealed record GatewayDataSourceAdopted(string Name, string? ManagedBy, bool Adopted, string? Version);

/// <summary>The input of <c>lineage show</c>: it takes nothing.</summary>
public sealed record GatewayLineageInput;

/// <summary>
/// The Gateway's operations for what is published on it and what it knows about it: its semantic models' definitions (<c>semantic-model definitions|definition|publish|rollback|remove</c>),
/// its apps and their instances (<c>app list|show|publish|rollback|remove</c>, <c>app-instance list|save|remove</c>), a data source's
/// schema and its hand-over to a client (<c>data-source schema|adopt</c>), and its lineage (<c>lineage show</c>). A person does these on the Gateway's screens and an agent does them for them
/// on the console's MCP endpoint. Each runs the management API's code for its route as the person, so a publish is checked, stored and audited as the screen's is. The pipeline checks each
/// operation's role: reading the apps and the lineage needs <c>viewer</c>, everything else <c>admin</c>.
/// Design: docs/agent-tools.md#the-gateways-tools
/// </summary>
/// <param name="management">The management API as the person calls it.</param>
public sealed class GatewayPublishOperations(GatewayManagementRequest management)
{
    /// <summary>The operations over a Gateway's management API, the caller made from the management token of the call being run.</summary>
    public static GatewayPublishOperations FromToken(GatewayManagement management, Func<ValidatedToken?> token)
    {
        ArgumentNullException.ThrowIfNull(management);
        ArgumentNullException.ThrowIfNull(token);
        return new((method, path, body, caller, cancellation) => token() is { } held
            ? management.HandleAsync(method, GatewayManagement.Prefix + "/" + path, body, new ManagementCaller(held), cancellation)
            : throw new OperationFailedException($"The call of {caller.Person} carries no token of this Gateway."));
    }

    private static IReadOnlyList<OperationNeed> Admin => [Need.OnServer(OperationRoles.Admin)];

    private static IReadOnlyList<OperationNeed> Viewer => [Need.OnServer(OperationRoles.Viewer)];

    private static Traits Changes => TraitTable.For(EffectClass.RepoFilesOnly);

    private static string Escaped(string name) => Uri.EscapeDataString(name);

    private async Task<JsonObject> CallAsync(string method, string path, JsonObject? body, OperationCaller caller, CancellationToken cancellation) =>
        Answered(await management(method, path, body?.ToJsonString(), caller, cancellation).ConfigureAwait(false));

    // ---- semantic models ----

    public Operation<GatewayAdminNoInput, GatewaySemanticModelLines> SemanticModelDefinitions => new("semantic-model", "definitions",
        "Lists the semantic models published on this Gateway: the version each serves, how many it has, who manages it, and a version this instance could not load", EffectClass.OfflineOnly,
        async (caller, _, ct) =>
        {
            var body = await CallAsync("GET", "semantic-models", null, caller, ct);
            return new GatewaySemanticModelLines([.. Objects(body, "models").Select(m => new GatewaySemanticModelLine(Text(m, "name") ?? "", Number(m, "current_version"), Number(m, "versions") ?? 0,
                Text(m, "managed_by"), Flag(m, "served"), Number(m, "served_version"), Number(m, "failed_version"), Text(m, "failure")))]);
        })
    { Needs = Admin };

    public Operation<GatewayNameInput, GatewaySemanticModelDefinition> SemanticModelDefinition => new("semantic-model", "definition",
        "Shows a published semantic model's definition: its catalog, the data source each source reads, and its versions", EffectClass.OfflineOnly,
        async (caller, input, ct) =>
        {
            var body = await CallAsync("GET", $"semantic-models/{Escaped(input.Name)}", null, caller, ct);
            return new GatewaySemanticModelDefinition(Text(body, "name") ?? input.Name, Number(body, "current_version"), Text(body, "catalog") ?? "",
                [.. (body["sources"] as JsonObject ?? []).Select(s => new GatewaySemanticModelSource(s.Key, s.Value?.ToString() ?? ""))],
                [.. Objects(body, "versions").Select(v => new GatewaySemanticModelVersion(Number(v, "version") ?? 0, Text(v, "published_by"), Text(v, "managed_by"), v["published_at"]?.ToString()))]);
        })
    { Needs = Admin, TargetInput = ["name"] };

    public Operation<GatewaySemanticModelPublishInput, GatewaySemanticModelPublished> SemanticModelPublish => new("semantic-model", "publish",
        "Publishes a semantic model's catalog and maps each of its sources to a data source; it is checked first, and served here and by the group's other instances", EffectClass.RepoFilesOnly,
        async (caller, input, ct) =>
        {
            var request = new JsonObject { ["catalog"] = input.Catalog, ["sources"] = Map(input.Sources), ["expected_version"] = input.ExpectedVersion };
            if (input.Ssas is { Count: > 0 } ssas) request["ssas"] = Map(ssas);
            if (input.ConfirmCompatibility) request[GatewayModelMoves.Confirm] = true;
            var body = await CallAsync("PUT", $"semantic-models/{Escaped(input.Name)}", request, caller, ct);
            return new GatewaySemanticModelPublished(Text(body, "name") ?? input.Name, Number(body, "version") ?? 0, Flag(body, "created"), Flag(body, "unchanged"), Texts(body, "adopted"), Texts(body, "warnings"));
        })
    { Needs = Admin, TargetInput = ["name"], Traits = Changes, Text = p => p.Unchanged ? $"{p.Name} is unchanged at version {p.Version}." : $"{p.Name} is published as version {p.Version}." };

    public Operation<GatewaySemanticModelRollbackInput, GatewayRolledBack> SemanticModelRollback => new("semantic-model", "rollback", "Serves an earlier version of a published semantic model again", EffectClass.RepoFilesOnly,
        async (caller, input, ct) =>
        {
            var request = input.To is { } to ? new JsonObject { ["to_version"] = to } : new JsonObject();
            if (input.ConfirmCompatibility) request[GatewayModelMoves.Confirm] = true;
            var body = await CallAsync("POST", $"semantic-models/{Escaped(input.Name)}/rollback", request, caller, ct);
            return new GatewayRolledBack(Text(body, "name") ?? input.Name, Number(body, "version"), Number(body, "from_version"));
        })
    { Needs = Admin, TargetInput = ["name"], Traits = Changes };

    public Operation<GatewaySemanticModelRemoveInput, GatewayRemoved> SemanticModelRemove => new("semantic-model", "remove", "Stops serving a published semantic model", EffectClass.RepoFilesOnly,
        async (caller, input, ct) => Removed(input.Name, await CallAsync("DELETE", $"semantic-models/{Escaped(input.Name)}{(input.ConfirmCompatibility ? "?" + GatewayModelMoves.Confirm + "=true" : "")}", null, caller, ct)))
    { Needs = Admin, TargetInput = ["name"], Traits = Changes | Traits.Deletes };

    // ---- apps ----

    public Operation<GatewayAdminNoInput, GatewayAppLines> AppList => new("app", "list", "Lists the apps published on this Gateway: the version each serves, its title, kind and trust, and its instances", EffectClass.OfflineOnly,
        async (caller, _, ct) =>
        {
            var body = await CallAsync("GET", "apps", null, caller, ct);
            return new GatewayAppLines([.. Objects(body, "apps").Select(a => new GatewayAppLine(Text(a, "name") ?? "", Number(a, "version") ?? 0, [.. Numbers(a, "versions")], Text(a, "title"), Text(a, "kind"),
                Text(a, "trust"), Text(a, "published_by"), a["published_at"]?.ToString(), Texts(a, "instances")))]);
        })
    { Needs = Viewer };

    public Operation<GatewayNameInput, GatewayAppShown> AppShow => new("app", "show", "Shows an app's versions: who published each and when, which serves, and the approval standing for its exact files", EffectClass.OfflineOnly,
        async (caller, input, ct) =>
        {
            var body = await CallAsync("GET", $"apps/{Escaped(input.Name)}", null, caller, ct);
            return new GatewayAppShown(Text(body, "name") ?? input.Name, Number(body, "serving"),
                [.. Objects(body, "versions").Select(v => new GatewayAppVersion(Number(v, "version") ?? 0, Text(v, "trust"), Text(v, "published_by"), v["published_at"]?.ToString(), Text(v, "note"), Flag(v, "serving"),
                    Text(v, "hash"), Text(v, "approval_id"), Number(v, "files") ?? 0))]);
        })
    { Needs = Viewer, TargetInput = ["name"] };

    public Operation<GatewayAppPublishInput, GatewayAppPublished> AppPublish => new("app", "publish", "Publishes a version of an app from its manifest and files; a trusted app is served only with an approval for its exact files", EffectClass.RepoFilesOnly,
        async (caller, input, ct) =>
        {
            var request = new JsonObject { ["manifest"] = input.Manifest, ["files"] = Map(input.Files), ["note"] = input.Note };
            var body = await CallAsync("PUT", $"apps/{Escaped(input.Name)}", request, caller, ct);
            return new GatewayAppPublished(Text(body, "name") ?? input.Name, Number(body, "version") ?? 0, Number(body, "files") ?? 0, Text(body, "published_by"), Text(body, "channel"));
        })
    { Needs = Admin, TargetInput = ["name"], Traits = Changes, Text = p => $"{p.Name} is published as version {p.Version}." };

    public Operation<GatewayRollbackInput, GatewayRolledBack> AppRollback => new("app", "rollback", "Serves an earlier version of an app again", EffectClass.RepoFilesOnly,
        async (caller, input, ct) =>
        {
            var body = await CallAsync("POST", $"apps/{Escaped(input.Name)}/rollback", input.To is { } to ? new JsonObject { ["to"] = to } : new JsonObject(), caller, ct);
            return new GatewayRolledBack(Text(body, "name") ?? input.Name, Number(body, "version"), null);
        })
    { Needs = Admin, TargetInput = ["name"], Traits = Changes };

    public Operation<GatewayNameInput, GatewayRemoved> AppRemove => new("app", "remove", "Stops serving an app, when no instance runs it", EffectClass.RepoFilesOnly,
        async (caller, input, ct) => Removed(input.Name, await CallAsync("DELETE", $"apps/{Escaped(input.Name)}", null, caller, ct)))
    { Needs = Admin, TargetInput = ["name"], Traits = Changes | Traits.Deletes };

    public Operation<GatewayAdminNoInput, GatewayAppInstanceLines> AppInstanceList => new("app-instance", "list", "Lists the instances of apps: the app and version each runs, its address, and what stops one from running", EffectClass.OfflineOnly,
        async (caller, _, ct) =>
        {
            var body = await CallAsync("GET", "app-instances", null, caller, ct);
            return new GatewayAppInstanceLines([.. Objects(body, "instances").Select(i => new GatewayAppInstanceLine(Text(i, "name") ?? "", Text(i, "app") ?? "", Text(i, "title"), Number(i, "pin"), Flag(i, "follows"),
                Number(i, "app_version"), Text(i, "path"), Text(i, "address"), i["runs_as_asked"] is JsonValue r && r.TryGetValue<bool>(out var runs) ? runs : null, Text(i, "problem"),
                [.. (i["settings"] as JsonObject ?? []).Select(s => s.Key)], [.. (i["bindings"] as JsonObject ?? []).Select(b => b.Key)], Text(i, "channel"), Text(i, "previews")))], Text(body, "apps_address"));
        })
    { Needs = Viewer };

    public Operation<GatewayAppInstanceSaveInput, GatewayAppInstanceSaved> AppInstanceSave => new("app-instance", "save", "Makes or changes an instance of an app: the app and version it runs, its title, settings and bindings", EffectClass.RepoFilesOnly,
        async (caller, input, ct) =>
        {
            var request = new JsonObject { ["app"] = input.App, ["pin"] = input.Pin, ["title"] = input.Title, ["channel"] = input.Channel, ["previews"] = input.Previews, ["create"] = input.Create };
            if (input.Settings is { } settings) request["settings"] = Map(settings);
            if (input.Bindings is { } bindings)
            {
                if (input.PreviewBindings?.FirstOrDefault(m => !bindings.ContainsKey(m)) is { } unbound)
                    throw new ArgumentException($"'{unbound}' is listed in previewBindings and has no binding.");
                request["bindings"] = DbDataKit.Apps.AppBindingsJson.Write(bindings, input.PreviewBindings ?? []);
            }
            else if (input.PreviewBindings is { Count: > 0 }) throw new ArgumentException("previewBindings names models of bindings, and no bindings were given.");
            var body = await CallAsync("PUT", $"app-instances/{Escaped(input.Name)}", request, caller, ct);
            return new GatewayAppInstanceSaved(Text(body, "name") ?? input.Name, Text(body, "app") ?? input.App, Number(body, "version"), Text(body, "path"), Text(body, "address"), Text(body, "channel"),
                body["warnings"] is JsonArray { Count: > 0 } warnings ? [.. warnings.Select(w => (string)w!)] : null);
        })
    { Needs = Admin, TargetInput = ["name"], Traits = Changes, Text = p => string.Join(" ", new[] { $"{p.Name} is saved." }.Concat(p.Warnings ?? [])) };

    public Operation<GatewayNameInput, GatewayRemoved> AppInstanceRemove => new("app-instance", "remove", "Stops serving an instance of an app", EffectClass.RepoFilesOnly,
        async (caller, input, ct) => Removed(input.Name, await CallAsync("DELETE", $"app-instances/{Escaped(input.Name)}", null, caller, ct)))
    { Needs = Admin, TargetInput = ["name"], Traits = Changes | Traits.Deletes };

    // ---- a data source's schema and adoption, the lineage ----

    public Operation<GatewayDataSourceSchemaInput, GatewayDataSourceSchema> DataSourceSchema => new("data-source", "schema",
        "Reads what a data source's catalog holds, with the Gateway's own login: its tables and views with their columns; never a row", EffectClass.TargetReadOnly,
        async (caller, input, ct) =>
        {
            var body = await CallAsync("POST", $"data-sources/{Escaped(input.Name)}/schema", new JsonObject(), caller, ct);
            return new GatewayDataSourceSchema(Text(body, "data_source") ?? input.Name, Text(body, "engine"), body["generated_at"]?.ToString(),
                [.. Objects(body, "tables").Select(t => new GatewaySchemaTable(Text(t, "schema"), Text(t, "name") ?? "", Text(t, "kind") ?? "table",
                    [.. Objects(t, "columns").Select(c => new GatewaySchemaColumn(Text(c, "name") ?? "", Text(c, "type"), Flag(c, "nullable"), Flag(c, "key")))]))],
                Flag(body, "truncated"));
        })
    {
        Needs = Admin,
        TargetInput = ["name"],
        // the catalog's shapes and no row: an agent data rule on reading data leaves it alone
        Traits = Traits.ReadsDefinitions,
    };

    public Operation<GatewayDataSourceAdoptInput, GatewayDataSourceAdopted> DataSourceAdopt => new("data-source", "adopt",
        "Hands a data source made by hand over to a client, which manages it from then on", EffectClass.RepoFilesOnly,
        async (caller, input, ct) =>
        {
            var body = await CallAsync("POST", $"data-sources/{Escaped(input.Name)}/adopt", new JsonObject { ["client"] = input.Client }, caller, ct);
            return new GatewayDataSourceAdopted(Text(body, "name") ?? input.Name, Text(body, "managed_by"), body["adopted"] is not JsonValue a || !a.TryGetValue<bool>(out var adopted) || adopted, Text(body, "version"));
        })
    { Needs = Admin, TargetInput = ["name"], Traits = Changes };

    public Operation<GatewayLineageInput, LineageView> LineageShow => new("lineage", "show",
        "Shows this Gateway's lineage: the data sources, the models and views served from them, who reads them, and the newest run along each edge", EffectClass.OfflineOnly,
        async (caller, _, ct) =>
        {
            var body = await CallAsync("GET", "lineage", null, caller, ct);
            LineageGraph graph;
            try { graph = LineageJson.Read(body); }
            catch (LineageGraphException ex) { throw new OperationFailedException($"The Gateway's lineage cannot be read: {ex.Message}", ex); }
            return LineageView.Of(graph, LineageJson.ReadRuns(body), Texts(body, "problems"));
        })
    { Needs = Viewer };

    /// <summary>Every operation of this set, in the order of the Gateway's golden list.</summary>
    public IReadOnlyList<Operation> All =>
    [
        SemanticModelDefinitions, SemanticModelDefinition, SemanticModelPublish, SemanticModelRollback, SemanticModelRemove,
        AppList, AppShow, AppPublish, AppRollback, AppRemove, AppInstanceList, AppInstanceSave, AppInstanceRemove,
        DataSourceSchema, DataSourceAdopt,
        LineageShow,
    ];

    private static GatewayRemoved Removed(string name, JsonObject body) => new(Text(body, "name") ?? name, Flag(body, "removed"));

    private static JsonObject Map(IReadOnlyDictionary<string, string> map) => new([.. map.Select(p => KeyValuePair.Create(p.Key, (JsonNode?)JsonValue.Create(p.Value)))]);

    // the answer's body when it succeeded; else a failure with its sentence and, when the file was refused for them, the validator's reasons as its diagnostics, each with its line
    private static JsonObject Answered(ManagementResult answer)
    {
        if (answer.Status is >= 200 and < 300 && answer.Body is JsonObject body) return body;
        throw OperationFailedException.FromAnswer(answer.Body, $"The answer was {answer.Status}.",
            reason: answer.Status switch { 403 => OperationFailures.Forbidden, 404 => OperationFailures.NotFound, 409 => OperationFailures.Conflict, _ => null });
    }

    private static string? Text(JsonObject node, string name) => node[name] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static int? Number(JsonObject node, string name) => node[name] is JsonValue value && value.TryGetValue<int>(out var number) ? number : null;

    private static bool Flag(JsonObject node, string name) => node[name] is JsonValue value && value.TryGetValue<bool>(out var flag) && flag;

    private static IEnumerable<JsonObject> Objects(JsonObject node, string name) => (node[name] as JsonArray ?? []).OfType<JsonObject>();

    private static IReadOnlyList<string> Texts(JsonObject node, string name) => [.. (node[name] as JsonArray ?? []).OfType<JsonValue>().Select(v => v.TryGetValue<string>(out var t) ? t : v.ToString())];

    private static IEnumerable<int> Numbers(JsonObject node, string name) => (node[name] as JsonArray ?? []).OfType<JsonValue>().Select(v => v.TryGetValue<int>(out var n) ? n : 0);
}
