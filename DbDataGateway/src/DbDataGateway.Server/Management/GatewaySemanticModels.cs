using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using DbDataKit.Secrets;
using DbDataKit.Semantic;
using DbDataKit.Serving.Semantic;
using DbDataKit.State;
using DbDataKit.Web.Trust;
using DbDataGateway.Server.Auth;
using DbDataGateway.Server.Configuration;
using DbDataGateway.Server.Data;
using DbDataGateway.Server.Serving;

namespace DbDataGateway.Server.Management;

/// <summary>
/// Semantic models through the management API (plan 19, J13): publish a model (its catalog, the data source each of its sources maps to, the connection of an Analysis Services source), list and read them, roll back, remove.
/// A publish is checked before anything is written: the catalog loads and carries the name of the call, every source maps to a data source that exists (and, for a publishing client, one that client made, so a model never
/// reaches data its publisher could not), every data source answers, and an Analysis Services connection (Windows only) is a secret reference for a publishing client. The version is a published definition of the group
/// (plan 20 O03): stored and switched to in one step, served here at once and by every other instance of the group when it next looks; a publish that fails at any step leaves the version that was serving. Every version is
/// kept, so a rollback is a switch of which one is served. A model named in <c>server.yaml</c> is not replaced by a publish.
/// </summary>
public sealed partial class GatewaySemanticModels(
    PublishedSemanticModels store, SemanticModels models, Func<GatewayOptions> options, string configDirectory, Func<DataSourceCatalog> catalog, IAuditLog audit, TimeProvider? clock = null, DataSourceAdoptions? adoptions = null, Func<RuledTables>? ruled = null,
    Func<string?, string?>? ownerNow = null) : IDisposable
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly SemaphoreSlim _publishing = new(1, 1);

    public void Dispose() => _publishing.Dispose();

    private sealed record PublishRequest(string? Catalog, Dictionary<string, string>? Sources, Dictionary<string, string>? Ssas, [property: JsonPropertyName("expected_version")] int? ExpectedVersion, JsonNode? Adopt = null);

    /// <summary>What a publish asked to adopt (plan 33 SC21f: the data sources made by hand it puts the model on, named in <c>adopt</c> as a name or a list of names), what the Gateway let through and, when it refused for want of one, the hint a screen asks the person about.</summary>
    internal sealed class Adoption(JsonNode? asked)
    {
        public HashSet<string> Names { get; } = asked switch
        {
            JsonValue v when v.TryGetValue<string>(out var one) => [one],
            JsonArray list => [.. list.OfType<JsonValue>().Select(x => x.TryGetValue<string>(out var s) ? s : "").Where(s => s.Length > 0)],
            _ => [],
        };
        public List<string> Adopted { get; } = [];
        public JsonObject? Hint { get; set; }

        /// <summary>The data sources the version names as slots, and whether the channel binds one (plan 33 SW01): a data source made by hand that is bound needs no <c>adopt</c>; one declared and not bound is left to the registry, which refuses the version naming the slot.</summary>
        public IReadOnlyList<string>? Slots { get; init; }
        public Func<string, bool> IsBound { get; init; } = _ => false;
        public List<string> BoundUsed { get; } = [];
    }

    private sealed record RollbackRequest([property: JsonPropertyName("to_version")] int? ToVersion);

    public async Task<ManagementResult> HandleAsync(string method, string[] rest, string? body, ManagementCaller caller, CancellationToken cancellationToken)
    {
        if (rest.Length == 0) return method == "GET" ? ManagementResult.Ok(List(caller)) : ManagementResult.Problem(405, "Semantic models are listed with GET.");
        var name = Uri.UnescapeDataString(rest[0]);
        if (!PublishedSemanticModels.ValidName(name)) return ManagementResult.Problem(400, "A model name is a letter followed by letters, digits, '.', '_' or '-' (up to 64).");

        if (rest.Length == 2 && rest[1] == "catalog") return method == "GET" ? Catalog(name) : ManagementResult.Problem(405, "A catalog is read with GET.");
        if (rest.Length == 2 && rest[1] == "rollback") return method == "POST" ? await RollbackAsync(name, body, caller) : ManagementResult.Problem(405, "A model is rolled back with POST.");
        if (rest.Length != 1) return ManagementResult.Problem(404, "There is no such call.");
        return method switch
        {
            "GET" => Read(name, caller),
            "PUT" => await PublishAsync(name, body, caller, cancellationToken),
            "DELETE" => await DeleteAsync(name, caller),
            _ => ManagementResult.Problem(405, "A model is read with GET, published with PUT, removed with DELETE."),
        };
    }

    /// <summary>What the catalog of a model says (plan 14a SL12), for anyone who may query it: a published model or one set up in <c>server.yaml</c>; no data source mapping, no connection.</summary>
    public ManagementResult Catalog(string name)
    {
        if (!PublishedSemanticModels.ValidName(name)) return ManagementResult.Problem(400, "A model name is a letter followed by letters, digits, '.', '_' or '-' (up to 64).");
        if (store.Current(name) is { } current && store.CatalogText(name, current) is { } text)
        {
            try { return ManagementResult.Ok(SemanticCatalogView.Build(CatalogLoader.LoadText(text), name, current, published: true)); }
            catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException) { return ManagementResult.Problem(409, $"The catalog of '{name}' does not load: {ex.Message}"); }
        }
        if (models.Find(name) is { } handSet) return ManagementResult.Ok(SemanticCatalogView.Build(handSet.Catalog, handSet.Name, null, published: false));
        return ManagementResult.Problem(404, $"There is no model '{name}'.");
    }

    private static bool IsAdministrator(ManagementCaller caller) => caller.Holds(ServerRole.Admin);

    internal static string? Client(ManagementCaller caller) => IsAdministrator(caller) ? null : OwnerScope.Stamp(caller.Token!);

    /// <summary>Who owns a model now: the client its current version names, or the client an administrator handed that one to (the group's hand-overs).</summary>
    private string? OwnerOf(string name) => OwnerNow(store.Current(name) is { } n ? store.Version(name, n)?.ManagedBy : null);

    /// <summary>Who owns what <paramref name="managedBy"/> names now, after the group's hand-overs.</summary>
    internal string? OwnerNow(string? managedBy) => ownerNow is null ? managedBy : ownerNow(managedBy);

    internal ManagementResult? Scope(ManagementCaller caller, ObjectAction action, string name)
    {
        if (IsAdministrator(caller)) return null;
        var decision = OwnerScope.Authorize(caller.Token!, action, action == ObjectAction.Create ? null : new ManagedObject(OwnerOf(name)));
        return decision.Allowed ? null : ManagementResult.Problem(403, decision.Reason ?? "This client may not do this to that model.");
    }

    private JsonObject List(ManagementCaller caller)
    {
        var owner = Client(caller);
        var items = new JsonArray();
        foreach (var name in store.Names())
        {
            var current = store.Current(name);
            var meta = current is { } n ? store.Version(name, n) : null;
            if (owner is not null && OwnerNow(meta?.ManagedBy) != owner) continue;
            items.Add(new JsonObject
            {
                ["name"] = name, ["current_version"] = current, ["versions"] = store.Versions(name).Count, ["managed_by"] = OwnerNow(meta?.ManagedBy), ["served"] = models.Find(name) is not null,
                // what this instance serves of it, which lags the group's by a poll at most, and a version it could not load
                ["served_version"] = store.Served(name), ["failed_version"] = store.Failed(name)?.Version, ["failure"] = store.Failed(name)?.Reason,
            });
        }
        return new JsonObject { ["models"] = items };
    }

    private ManagementResult Read(string name, ManagementCaller caller)
    {
        if (store.Current(name) is not { } current) return ManagementResult.Problem(404, $"There is no published model '{name}'.");
        if (Scope(caller, ObjectAction.Change, name) is { } refused) return refused;
        var versions = new JsonArray([.. store.Versions(name).Select(v => (JsonNode)new JsonObject
        {
            ["version"] = v.Number, ["published_by"] = v.PublishedBy, ["managed_by"] = v.ManagedBy, ["published_at"] = v.PublishedAt,
        })]);
        var meta = store.Version(name, current)!;
        return ManagementResult.Ok(new JsonObject
        {
            ["name"] = name, ["current_version"] = current, ["catalog"] = store.CatalogText(name, current),
            ["sources"] = JsonSerializer.SerializeToNode(meta.Sources, Json), ["ssas"] = new JsonArray([.. meta.Ssas.Keys.Select(k => (JsonNode)k)]), ["versions"] = versions,
        });
    }

    private async Task<ManagementResult> PublishAsync(string name, string? body, ManagementCaller caller, CancellationToken cancellationToken)
    {
        PublishRequest? request;
        try { request = string.IsNullOrWhiteSpace(body) ? null : JsonSerializer.Deserialize<PublishRequest>(body, Json); }
        catch (JsonException) { request = null; }
        if (request?.Catalog is not { Length: > 0 } text)
            return ManagementResult.Problem(400, "The body is a JSON object: {\"catalog\": \"<the catalog's yaml>\", \"sources\": {\"<catalog source>\": \"<data source>\"}, \"ssas\": {\"<catalog source>\": \"secret:...\"}, \"expected_version\": <number, or absent to create>}.");

        var created = store.Current(name) is null;
        if (Scope(caller, created ? ObjectAction.Create : ObjectAction.Change, name) is { } refused) { Record(caller, "semantic-model publish", name, "refused"); return refused; }
        if (created && models.Find(name) is not null)
            return ManagementResult.Problem(409, $"A model named '{name}' is set up in server.yaml; a published model needs a name of its own.");

        await _publishing.WaitAsync(cancellationToken);
        try
        {
            if (store.Current(name) != request.ExpectedVersion)
            {
                Record(caller, "semantic-model publish", name, "stale");
                return new ManagementResult(409, new JsonObject { ["error"] = "The model changed since it was read; read it again and publish on that.", ["current_version"] = store.Current(name) });
            }

            var sources = request.Sources ?? [];
            var ssas = request.Ssas ?? [];
            Catalog parsed;
            try { parsed = CatalogLoader.LoadText(text); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // the catalog readers throw what the YAML and JSON readers do for a text that is not a catalog at all
                return Refused(caller, name, "The catalog does not load, so nothing was published.", ex.Message);
            }
            if (!string.Equals(parsed.Name, name, StringComparison.OrdinalIgnoreCase))
                return Refused(caller, name, "The catalog is named '" + parsed.Name + "', and the call names '" + name + "'; they are the same name.");

            var adoption = new Adoption(request.Adopt);
            var problem = await CheckSourcesAsync(parsed, sources, ssas, caller, adoption, cancellationToken);
            if (problem is not null) return Refused(caller, name, problem, extra: adoption.Hint);

            var was = store.Current(name);
            PublishedVersion version;
            try { version = store.Publish(name, text, Client(caller), Who(caller), new(sources), new(ssas), _clock.GetUtcNow(), parsed.Format); }
            catch (PublishRefusedException groupRefused)
            {
                // the group cannot take this format (24a UC01): a live instance of it does not read it; the message names the instance
                Record(caller, "semantic-model publish", name, "refused");
                return new ManagementResult(409, new JsonObject { ["error"] = groupRefused.Message, ["valid"] = true });
            }
            // the same catalog and mapping as the version served is no new version (the store's rule, so a retried publish is safe)
            var unchanged = was == version.Number;
            // served here at once; the other instances of the group serve it when they next look
            Serve(name);
            Record(caller, "semantic-model publish", name, created ? "created" : unchanged ? "unchanged" : "changed");
            foreach (var dataSource in adoption.Adopted)
            {
                adoptions?.Record(dataSource, Client(caller)!, Who(caller), name, DefinitionKindNames.SemanticModel, _clock.GetUtcNow());
                Record(caller, "data-source adopt", dataSource, $"adopted by {Client(caller)} ({Who(caller)}) for the model {name}");
            }
            return ManagementResult.Ok(new JsonObject { ["name"] = name, ["version"] = version.Number, ["created"] = created, ["unchanged"] = unchanged, ["adopted"] = adoption.Adopted.Count == 0 ? null : new JsonArray([.. adoption.Adopted.Select(a => (JsonNode?)a)]), ["warnings"] = AccessPublishNotes.ForSemantic(parsed, sources, ruled?.Invoke()) });
        }
        finally { _publishing.Release(); }
    }

    /// <summary>The first reason the mapping cannot be served, or null.</summary>
    internal async Task<string?> CheckSourcesAsync(Catalog parsed, Dictionary<string, string> sources, Dictionary<string, string> ssas, ManagementCaller caller, Adoption adopt, CancellationToken cancellationToken)
    {
        var current = options();
        var owner = Client(caller);
        foreach (var (source, definition) in parsed.Doc.Sources.Where(s => !s.Key.Contains('.')))
        {
            if (definition.Kind == "ssas")
            {
                // a source with no connection is allowed: a query that needs it is refused with a message, as for a model set up in server.yaml
                if (!ssas.TryGetValue(source, out var connection)) continue;
                if (string.IsNullOrWhiteSpace(connection)) return $"The connection of '{source}' is empty.";
                if (!OperatingSystem.IsWindows()) return "Analysis Services sources run only on Windows, and this server does not.";
                // a publishing client may not put a password into a request: it keeps it as a secret of its own (PUT /api/v1/secrets) and sends the reference
                if (owner is not null && !ConnectionStringReferences.IsWholeReference(connection, out _)) return $"The connection of '{source}' must be a secret reference ('secret:...') for a publishing client.";
                continue;
            }
            var dataSource = sources.TryGetValue(source, out var mapped) ? mapped : source;
            if (!current.DataSources.ContainsKey(dataSource)) return $"Source '{source}' maps to '{dataSource}', which is not a data source of this server.";
            if (owner is not null && ConnectionOwner(dataSource) != owner)
            {
                var madeBy = ConnectionOwner(dataSource);
                // plan 33 SW01: a data source made by hand that the version names as a slot is the group's to allow, by binding the slot (an administrator's act, recorded); the registry refuses the version naming the slot while it is unbound
                if (string.IsNullOrEmpty(madeBy) && ServingSlots.Declared(adopt.Slots, dataSource))
                {
                    if (adopt.IsBound(dataSource) && !adopt.BoundUsed.Contains(dataSource)) adopt.BoundUsed.Add(dataSource);
                }
                // plan 33 SC21f: a data source made by hand may be read by this client's model when the request names it in `adopt`; it is recorded after the publish. One another client made, never.
                else if (string.IsNullOrEmpty(madeBy) && adopt.Names.Contains(dataSource) && OwnerScope.AuthorizePublishingOver(caller.Token!, new ManagedObject(null)).Allowed)
                {
                    if (!adopt.Adopted.Contains(dataSource)) adopt.Adopted.Add(dataSource);
                }
                else
                {
                    if (string.IsNullOrEmpty(madeBy)) adopt.Hint = new JsonObject { ["data_source"] = dataSource, ["made_by"] = "hand", ["publish_adopt"] = true, ["field"] = "adopt" };
                    return $"Source '{source}' maps to '{dataSource}', which this client did not make; a publishing client's models read only its own data sources."
                        + (string.IsNullOrEmpty(madeBy) ? $" It was made by hand or by an administrator: publish again with \"adopt\": \"{dataSource}\" to read it; the Gateway records who adopted it and when, in its audit and in the data source's metadata." : " Another server client made it; ask an administrator to hand it over.");
                }
            }
            try
            {
                var resolved = catalog().Resolve(new GatewayPrincipal("management", "management", ["*"]), dataSource);
                await using var result = await resolved.Executor.ExecuteQueryAsync(new DbDataGateway.Data.QueryRequest("SELECT 1", 1, 15), cancellationToken);
                await foreach (var _ in result.ReadBatchesAsync(cancellationToken)) break;
            }
            catch (Exception ex) when (ex is Grpc.Core.RpcException or DbDataKit.Connections.ConnectionFailureException)
            {
                return $"Data source '{dataSource}' (for source '{source}') did not answer a test query.";
            }
            // every table the source's facts and joins name, and every column its bindings and measures name, so a mapping to the wrong database
            // is refused here and not at the first query (plan 14a SL06): one empty SELECT per table, and the column named when one is missing
            async Task<bool> ReadsAsync(string sql)
            {
                try
                {
                    var resolved = catalog().Resolve(new GatewayPrincipal("management", "management", ["*"]), dataSource);
                    await using var result = await resolved.Executor.ExecuteQueryAsync(new DbDataGateway.Data.QueryRequest(sql, 1, 15), cancellationToken);
                    await foreach (var _ in result.ReadBatchesAsync(cancellationToken)) break;
                    return true;
                }
                catch (Exception ex) when (ex is Grpc.Core.RpcException or DbDataKit.Connections.ConnectionFailureException) { return false; }
            }

            foreach (var (table, columns) in MappedColumns.Of(parsed, source))
            {
                if (table.Contains(';')) return $"The table '{table}' of source '{source}' is not a table name.";
                if (!await ReadsAsync("SELECT 1 FROM " + table + " WHERE 1 = 0")) return $"The table '{table}' of source '{source}' could not be read on data source '{dataSource}'.";
                if (columns.Count == 0 || await ReadsAsync($"SELECT {string.Join(", ", columns)} FROM {table} WHERE 1 = 0")) continue;
                // one of them is missing: say which, so the refusal names table.column
                foreach (var column in columns)
                    if (!await ReadsAsync($"SELECT {column} FROM {table} WHERE 1 = 0"))
                        return $"The column '{table}.{column}' of source '{source}' could not be read on data source '{dataSource}'.";
                return $"The columns of table '{table}' of source '{source}' could not be read together on data source '{dataSource}'.";
            }
        }
        foreach (var extra in sources.Keys.Concat(ssas.Keys).Where(k => !parsed.Doc.Sources.ContainsKey(k) && !parsed.Doc.Sources.Keys.Any(id => SemanticModel.BaseSource(id) == k)).Distinct())
            return $"The catalog has no source '{extra}'.";
        return null;
    }

    private string? ConnectionOwner(string dataSource)
    {
        var file = Path.Combine(configDirectory, "connections", dataSource + ".yaml");
        // the group's published data sources (plan 20 O04b) are beside the configuration folder, as each instance serves them
        if (!File.Exists(file)) file = Path.Combine(PublishedDataSources.FolderIn(Path.GetDirectoryName(Path.GetFullPath(configDirectory))!), dataSource + ".yaml");
        return File.Exists(file) ? OwnerNow(DbDataKit.Connections.ConnectionDefinitionLoader.LoadDatabaseConnection(File.ReadAllText(file), file).Definition?.ManagedBy) : null;
    }

    private async Task<ManagementResult> RollbackAsync(string name, string? body, ManagementCaller caller)
    {
        if (store.Current(name) is not { } current) return ManagementResult.Problem(404, $"There is no published model '{name}'.");
        if (Scope(caller, ObjectAction.Change, name) is { } refused) { Record(caller, "semantic-model rollback", name, "refused"); return refused; }
        RollbackRequest? request = null;
        try { if (!string.IsNullOrWhiteSpace(body)) request = JsonSerializer.Deserialize<RollbackRequest>(body, Json); }
        catch (JsonException) { return ManagementResult.Problem(400, "The body is {\"to_version\": <number>} or empty for the version before the current one."); }

        await _publishing.WaitAsync();
        try
        {
            var target = request?.ToVersion ?? store.Versions(name).Where(v => v.Number < current).Select(v => v.Number).DefaultIfEmpty(0).Max();
            if (target <= 0 || store.Version(name, target) is null) return ManagementResult.Problem(404, request?.ToVersion is null ? "There is no earlier version to go back to." : $"Model '{name}' has no version {target}.");
            SemanticModel loaded;
            try { loaded = store.Load(name, target); }
            catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException) { return Refused(caller, name, $"Version {target} does not load, so the current one still serves.", ex.Message); }
            store.Point(name, target, Who(caller));
            Serve(name);
            Record(caller, "semantic-model rollback", name, $"to version {target}");
            return ManagementResult.Ok(new JsonObject { ["name"] = name, ["version"] = target, ["from_version"] = current });
        }
        finally { _publishing.Release(); }
    }

    private async Task<ManagementResult> DeleteAsync(string name, ManagementCaller caller)
    {
        if (store.Current(name) is null) return ManagementResult.Problem(404, $"There is no published model '{name}'.");
        if (Scope(caller, ObjectAction.Delete, name) is { } refused) { Record(caller, "semantic-model remove", name, "refused"); return refused; }
        await _publishing.WaitAsync();
        try
        {
            store.Delete(name, Who(caller));
            Serve(name);
        }
        finally { _publishing.Release(); }
        Record(caller, "semantic-model remove", name, "removed");
        return ManagementResult.Ok(new JsonObject { ["name"] = name, ["removed"] = true });
    }

    /// <summary>What the group serves under the name, served on this instance now rather than at the next poll.</summary>
    private void Serve(string name) => store.ServeNow(name);

    internal string Who(ManagementCaller caller) { var entry = caller.Audit("", null, "", _clock.GetUtcNow()); return entry.UserName ?? entry.UserId; }

    private ManagementResult Refused(ManagementCaller caller, string name, string error, string? detail = null, JsonObject? extra = null)
    {
        Record(caller, "semantic-model publish", name, "invalid");
        var body = new JsonObject { ["error"] = error, ["valid"] = false };
        if (detail is not null) body["detail"] = detail;
        if (extra is not null) body["adopt"] = extra;
        return new ManagementResult(400, body);
    }

    internal void Record(ManagementCaller caller, string command, string target, string outcome) => audit.Append(caller.Audit(command, target, outcome, _clock.GetUtcNow()));
}
