using System.Data.Common;
using System.Text.Json;
using System.Text.Json.Nodes;
using DbDataKit.Access;
using DbDataKit.Secrets;
using DbDataKit.Store;
using DbDataKit.Web.Trust;
using DbDataGateway.Server.Configuration;
using DbDataGateway.Server.Secrets;
using EngineNames = DbDataKit.Dialect.EngineNames;

namespace DbDataGateway.Server.Serving;

/// <summary>An answer of the group's store: the status and the JSON body.</summary>
public sealed record StoreAnswer(int Status, JsonNode Body)
{
    public static StoreAnswer Ok(JsonNode body) => new(200, body);

    public static StoreAnswer Error(int status, string message) => new(status, new JsonObject { ["error"] = message });
}

/// <summary>
/// The group's master data, read and written through the entity models published to it (plan 20 O08a), with no transport of its own: the <c>store</c> module answers it over its listener (<see cref="Hosting.GatewayStoreModule"/>),
/// and the apps host answers an app's data calls with it in the same process (O08c), so both follow the same rules. Every call names who makes it (<see cref="StoreCaller"/>): viewer reads, author writes, a change request
/// when the model asks for approval of the caller's writes, and its decision as the model says. The data source the model was published with (O04b) is opened for each call.
/// </summary>
public sealed class GroupStoreApi(Func<GatewayOptions> options, SecretsRuntime secrets, PublishedEntityModels models, GroupChangeRequests requests, StoreEntityAccess? access = null,
    Action<ServedEntityModel, IReadOnlyList<string>>? written = null)
{
    /// <summary>
    /// Rows of <paramref name="entities"/> of <paramref name="served"/> were written to the data (not to a draft): the Gateway's own result cache hears it (plan 24a UC13, the Store's share: a write through the Gateway clears what reads the
    /// entity, where the Store's server used to send a <c>data.changed</c> message). Never fails the write it follows.
    /// </summary>
    private void Written(ServedEntityModel served, IEnumerable<string> entities)
    {
        if (written is null) return;
        try { written(served, [.. entities.Distinct(StringComparer.Ordinal)]); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { /* the cache's time-to-live still bounds what it serves */ }
    }

    /// <summary>The model's default copy is the one the group serves; models with copies of their own (instances) are not served by the group yet.</summary>
    public const string DefaultCopy = DbDataKit.Apps.AppInstance.DefaultCopy;

    /// <summary>What <c>decision_needs</c> says of a model whose owner decides its change requests: only an administrator may.</summary>
    public const string AdministratorDecides = "an administrator";

    /// <summary>What <c>decision_needs</c> says of every other model: an author or an administrator may decide.</summary>
    public const string AuthorDecides = "an author or an administrator";

    private static StoreAnswer? Needs(StoreCaller caller, ServerRole role) =>
        caller.Holds(role) || caller.Holds(ServerRole.Admin) ? null : StoreAnswer.Error(403, $"This needs the {ServerRoles.Name(role)} role on this group.");

    private (ServedEntityModel? Model, StoreAnswer? Problem) Served(string name, string? entity = null)
    {
        if (models.Find(name) is not { } served) return (null, StoreAnswer.Error(404, $"No entity model '{name}' is published to this group."));
        if (entity is not null && served.Model.Entity(entity) is null) return (null, StoreAnswer.Error(404, $"The model '{name}' has no entity '{entity}'."));
        return (served, null);
    }

    /// <summary>
    /// An entity with row rules (plan 22a GP11, QG2) is read through the filter of the caller's rules (<see cref="StoreEntityAccess"/>): the reads of the Store apply it (a row the caller may not read is not there: not in a list, and a get, an as-of read or a
    /// history of it answers not found, so existence is never revealed). A server that has no resolver refuses such an entity (D2): it is never served unfiltered. Writes keep the Store's roles and approval (QR6).
    /// </summary>
    private StoreAnswer? RowRulesRefusal(ServedEntityModel served, string entity) =>
        !StoreEntityAccess.Limits(served, entity) || access is not null ? null
            : StoreAnswer.Error(403, $"`{entity}` of the model '{served.Model.Name}' has row rules, and this server cannot apply them to a read of an entity, so the rows are not served (plan 22a GP11).");

    /// <summary>A row as the caller's column rules leave it (plan 22a GP13): the same on every read, so no module that reads an entity shows an attribute the rules hide or mask.</summary>
    private JsonObject Shaped(JsonObject row, ServedEntityModel served, string entity, ColumnTreatments treatments) => StoreColumnRules.Row(row, entity, treatments, access?.MaskKey);

    /// <summary>The key attributes of an entity of a published model, or the problem (an action's single `key` value needs a one-field key).</summary>
    public (IReadOnlyList<string>? Key, StoreAnswer? Problem) KeyOf(string name, string entity)
    {
        var (served, missing) = Served(name, entity);
        return missing is not null ? (null, missing) : (served!.Model.Entity(entity)!.Key, null);
    }

    /// <summary>
    /// Whether a change by this caller to the model would wait for approval, and who decides (plan 32 DBR53: the confirmation popup says so before the person confirms): an agent's write when the model asks agents to request,
    /// anyone's when the model's <c>approval</c> asks for a person. Null when the model is not published here.
    /// </summary>
    public (bool Waits, string Who)? Forecast(StoreCaller caller, string name)
    {
        if (models.Find(name) is not { } served) return null;
        var waits = ChangeApproval.Needs(served.Model, caller.IsAgent);
        return (waits, ChangeApproval.AdministratorDecides(served.Model) ? "an administrator" : "an author or an administrator");
    }

    public StoreAnswer List(StoreCaller caller) => Needs(caller, ServerRole.Viewer) ?? Models();

    /// <summary>
    /// The models published to this group, with their entities, for a caller whose role was already checked: an operation's pipeline checks the role the operation names before its handler calls
    /// this (<see cref="GatewayOperations"/>), and <see cref="List"/> checks it for the routes.
    /// </summary>
    public StoreAnswer Models()
    {
        return StoreAnswer.Ok(new JsonObject
        {
            ["models"] = new JsonArray([.. models.All.OrderBy(m => m.Model.Name, StringComparer.Ordinal).Select(m => (JsonNode)new JsonObject
            {
                ["name"] = m.Model.Name, ["title"] = m.Model.Title, ["version"] = m.Version, ["entities"] = new JsonArray([.. m.Model.Entities.Select(e => (JsonNode)e.Name)]),
            })]),
        });
    }

    /// <summary>
    /// The model's schema (<see cref="ModelSchemaJson"/>), for a viewer. <paramref name="mayRead"/>, when given (an app's scope), keeps only the entities it says yes to; a model with none of them is refused, so an app never learns
    /// the shape of an entity its manifest does not list.
    /// </summary>
    public StoreAnswer Schema(StoreCaller caller, string name, Func<string, bool>? mayRead = null) => Needs(caller, ServerRole.Viewer) ?? SchemaFor(caller, name, mayRead);

    /// <summary>The model's schema as the caller's column rules leave it, as <see cref="Schema"/> gives it, for a caller whose role was already checked (an operation's pipeline did).</summary>
    public StoreAnswer SchemaFor(StoreCaller caller, string name, Func<string, bool>? mayRead = null)
    {
        var (served, missing) = Served(name);
        if (missing is not null) return missing;
        var treatments = access?.TreatmentsFor(served!, caller) ?? ColumnTreatments.None;
        var schema = StoreColumnRules.Schema(ModelSchemaJson.Of(served!.Model), _ => treatments);
        if (mayRead is not null)
        {
            var kept = ((JsonArray)schema["entities"]!).OfType<JsonObject>().Where(e => mayRead((string)e["name"]!)).Select(e => (JsonNode)JsonNode.Parse(e.ToJsonString())!).ToArray();
            if (kept.Length == 0) return StoreAnswer.Error(403, $"This app may not read any entity of '{name}': its manifest does not list one.");
            schema["entities"] = new JsonArray(kept);
        }
        return StoreAnswer.Ok(schema);
    }

    /// <summary>One row by its key (<c>key.&lt;attribute&gt;</c>); <c>as_of</c> the version that held then; <c>history=true</c> every version.</summary>
    /// <param name="forWrite">The read is the first half of a write (an action that asks for the version it will change): the Store's own rules decide who may write (QR6), so the row rules of the caller do not apply to it.</param>
    public async Task<StoreAnswer> RowAsync(StoreCaller caller, string name, string entity, IReadOnlyDictionary<string, string> query, CancellationToken cancellationToken, string? draft = null, bool forWrite = false) =>
        Needs(caller, ServerRole.Viewer) ?? await ReadRowAsync(caller, name, entity, query, cancellationToken, draft, forWrite);

    /// <summary>One row, its history or the version that held at a time, as <see cref="RowAsync"/> gives it, for a caller whose role was already checked (an operation's pipeline did).</summary>
    public async Task<StoreAnswer> ReadRowAsync(StoreCaller caller, string name, string entity, IReadOnlyDictionary<string, string> query, CancellationToken cancellationToken, string? draft = null, bool forWrite = false)
    {
        var (served, missing) = Served(name, entity);
        if (missing is not null) return missing;
        if (RowRulesRefusal(served!, entity) is { } ruled) return ruled;
        var key = query.Where(q => q.Key.StartsWith("key.", StringComparison.Ordinal)).ToDictionary(q => q.Key[4..], q => (object?)q.Value);
        var treatments = forWrite ? ColumnTreatments.None : access?.TreatmentsFor(served!, caller) ?? ColumnTreatments.None;
        return await WithWriter(served!, async writer =>
        {
            if (query.GetValueOrDefault("history") == "true")
            {
                var versions = await writer.HistoryAsync(entity, key, cancellationToken);
                // a row the caller may not read has no history for them either: not found, as for a row that was never there
                if (versions.Count == 0 && StoreEntityAccess.Limits(served!, entity)) return StoreAnswer.Error(404, $"`{entity}` has no such row.");
                return StoreAnswer.Ok(new JsonObject { ["versions"] = new JsonArray([.. versions.Select(r => (JsonNode)Shaped(RowJson.Row(r), served!, entity, treatments))]) });
            }
            StoredRow? row;
            if (query.GetValueOrDefault("as_of") is { Length: > 0 } asOf)
            {
                if (!DateTimeOffset.TryParse(asOf, null, System.Globalization.DateTimeStyles.AssumeUniversal, out var moment)) return StoreAnswer.Error(400, $"'{asOf}' is not a time.");
                row = await writer.GetAsOfAsync(entity, key, moment, cancellationToken);
            }
            else row = await writer.GetAsync(entity, key, cancellationToken);
            return row is null ? StoreAnswer.Error(404, $"`{entity}` has no such row.") : StoreAnswer.Ok(Shaped(RowJson.Row(row), served!, entity, treatments));
        }, cancellationToken, draft, readAs: forWrite ? null : caller);
    }

    /// <summary>A page of rows in key order: <c>limit</c> (100) and <c>offset</c> (0).</summary>
    public async Task<StoreAnswer> RowsAsync(StoreCaller caller, string name, string entity, IReadOnlyDictionary<string, string> query, CancellationToken cancellationToken, string? draft = null) =>
        Needs(caller, ServerRole.Viewer) ?? await ReadRowsAsync(caller, name, entity, query, cancellationToken, draft);

    /// <summary>A page of rows, as <see cref="RowsAsync"/> gives it, through the caller's row and column rules, for a caller whose role was already checked (an operation's pipeline did).</summary>
    public async Task<StoreAnswer> ReadRowsAsync(StoreCaller caller, string name, string entity, IReadOnlyDictionary<string, string> query, CancellationToken cancellationToken, string? draft = null)
    {
        var (served, missing) = Served(name, entity);
        if (missing is not null) return missing;
        if (RowRulesRefusal(served!, entity) is { } ruled) return ruled;
        if (!int.TryParse(query.GetValueOrDefault("limit") is { Length: > 0 } l ? l : "100", out var limit) || !int.TryParse(query.GetValueOrDefault("offset") is { Length: > 0 } o ? o : "0", out var offset))
            return StoreAnswer.Error(400, "limit and offset are whole numbers.");
        var limited = StoreEntityAccess.Limits(served!, entity);
        return await WithWriter(served!, async writer =>
        {
            var treatments = access?.TreatmentsFor(served!, caller) ?? ColumnTreatments.None;
            var answer = new JsonObject { ["rows"] = new JsonArray([.. (await writer.ListAsync(entity, limit, offset, cancellationToken)).Select(r => (JsonNode)Shaped(RowJson.Row(r), served!, entity, treatments))]), ["limit"] = limit, ["offset"] = offset };
            // an entity with row rules also says how many rows the caller may read in all (the count is over the filter, never the table's)
            if (limited) answer["total"] = await writer.CountAsync(entity, cancellationToken);
            return StoreAnswer.Ok(answer);
        }, cancellationToken, draft, readAs: caller);
    }

    /// <summary>
    /// <c>{"changes": [...], "description": "..."}</c>: written at once, or kept as a change request (202) when the model asks for approval of this caller's writes. <paramref name="mayWrite"/>, when given, is asked about each
    /// change's entity first (an app's scope); a change outside it refuses the whole batch.
    /// </summary>
    public async Task<StoreAnswer> ChangesAsync(StoreCaller caller, string name, byte[] body, Func<string, bool>? mayWrite, CancellationToken cancellationToken, Func<string, bool>? mayApply = null, string? draft = null) =>
        Needs(caller, ServerRole.Author) ?? await WriteChangesAsync(caller, name, body, mayWrite, cancellationToken, mayApply, draft);

    /// <summary>A batch of changes, as <see cref="ChangesAsync"/> takes it, for a caller whose role was already checked (an operation's pipeline did); the model's own approval still applies.</summary>
    public async Task<StoreAnswer> WriteChangesAsync(StoreCaller caller, string name, byte[] body, Func<string, bool>? mayWrite, CancellationToken cancellationToken, Func<string, bool>? mayApply = null, string? draft = null)
    {
        var (served, missing) = Served(name);
        if (missing is not null) return missing;
        if (Parse(body) is not { Ok: true, Node: var node }) return StoreAnswer.Error(400, "The body is not JSON.");
        if (node?["changes"] is not JsonArray list || list.Count == 0) return StoreAnswer.Error(400, "The body needs a non-empty \"changes\" array.");
        var (changes, bad) = RowJson.Changes(list);
        if (bad is not null) return StoreAnswer.Error(400, bad);
        if (mayWrite is not null && changes!.Select(c => c.Entity).FirstOrDefault(e => !mayWrite(e)) is { } outside)
            return StoreAnswer.Error(403, $"This app may not write `{outside}`: its manifest does not give it that entity to write.");
        // a draft keeps the writes of a preview or channel apart from the data (plan 21 CH01): checked by every rule on top of the draft and kept in it, never a change request until it is submitted
        if (draft is not null)
            return await WithWriter(served!, async writer =>
            {
                await writer.ApplyAsync(changes!, new WriteActor(caller.UserId, caller.AuditName), cancellationToken);
                return StoreAnswer.Ok(new JsonObject { ["applied"] = changes!.Count, ["draft"] = draft });
            }, cancellationToken, draft);
        // an app that may only propose (the manifest's `change request`) never applies: its batch waits for approval whatever the model says, even if the model would apply a write at once
        if (Waits(ChangeApproval.Needs(served!.Model, caller.IsAgent), changes!.Select(c => c.Entity), mayApply))
        {
            var request = requests.Propose(name, caller, (string?)node["description"], (JsonArray)JsonNode.Parse(list.ToJsonString())!);
            return new StoreAnswer(202, request.ToJson(withChanges: false));
        }
        return await WithWriter(served, async writer =>
        {
            await writer.ApplyAsync(changes!, new WriteActor(caller.UserId, caller.AuditName), cancellationToken);
            Written(served, changes!.Select(c => c.Entity));
            return StoreAnswer.Ok(new JsonObject { ["applied"] = changes!.Count });
        }, cancellationToken);
    }

    /// <summary>
    /// One pass of the expiry of idle previews over every published model's drafts (plan 21 CH07): the drafts of the store module and of the apps host's previews are the same rows, so one pass covers both. A model whose database cannot be
    /// reached is left for the next pass.
    /// </summary>
    public async Task<DraftSweepResult> SweepDraftsAsync(DbDataKit.Monitoring.INotificationFeed feed, int idleDays, int noticeDays, DateTimeOffset now, TimeSpan sincePrevious, CancellationToken cancellationToken)
    {
        int removed = 0, warned = 0;
        foreach (var served in models.All)
            await WithWriter(served, async writer =>
            {
                var one = await DraftSweep.RunOnceAsync(writer, served.Model.Name, feed, idleDays, noticeDays, now, sincePrevious, cancellationToken: cancellationToken);
                removed += one.Removed;
                warned += one.Warned;
                return StoreAnswer.Ok(new JsonObject());
            }, cancellationToken);
        return new DraftSweepResult(removed, warned);
    }

    /// <summary>The drafts the model has in this group: a viewer lists them.</summary>
    public async Task<StoreAnswer> DraftsAsync(StoreCaller caller, string name, CancellationToken cancellationToken) =>
        Needs(caller, ServerRole.Viewer) ?? await ReadDraftsAsync(name, cancellationToken);

    /// <summary>The model's drafts, as <see cref="DraftsAsync"/> lists them, for a caller whose role was already checked.</summary>
    public async Task<StoreAnswer> ReadDraftsAsync(string name, CancellationToken cancellationToken)
    {
        var (served, missing) = Served(name);
        if (missing is not null) return missing;
        return await WithWriter(served!, async writer =>
            StoreAnswer.Ok(new JsonObject { ["drafts"] = new JsonArray([.. (await writer.DraftsAsync(cancellationToken)).Select(d => (JsonNode)new JsonObject { ["id"] = d.Id, ["writes"] = d.Writes, ["first_at"] = d.FirstAt.ToString("O"), ["last_at"] = d.LastAt.ToString("O") })]) }),
            cancellationToken);
    }

    /// <summary>One draft with each write and whether it still applies on top of the data.</summary>
    public async Task<StoreAnswer> DraftAsync(StoreCaller caller, string name, string id, CancellationToken cancellationToken) =>
        Needs(caller, ServerRole.Viewer) ?? await ReadDraftAsync(name, id, cancellationToken);

    /// <summary>One draft, as <see cref="DraftAsync"/> gives it, for a caller whose role was already checked.</summary>
    public async Task<StoreAnswer> ReadDraftAsync(string name, string id, CancellationToken cancellationToken)
    {
        var (served, missing) = Served(name);
        if (missing is not null) return missing;
        return await WithWriter(served!, async writer =>
        {
            var entries = await writer.DraftEntriesAsync(cancellationToken);
            return entries.Count == 0 ? StoreAnswer.Error(404, $"There is no draft '{id}'.") : StoreAnswer.Ok(DraftJson(id, entries));
        }, cancellationToken, id);
    }

    /// <summary>Removes a draft (an author): the data and the other drafts are not touched.</summary>
    public async Task<StoreAnswer> DiscardDraftAsync(StoreCaller caller, string name, string id, CancellationToken cancellationToken) =>
        Needs(caller, ServerRole.Author) ?? await RemoveDraftAsync(name, id, cancellationToken);

    /// <summary>Removes a draft, as <see cref="DiscardDraftAsync"/> does, for a caller whose role was already checked.</summary>
    public async Task<StoreAnswer> RemoveDraftAsync(string name, string id, CancellationToken cancellationToken)
    {
        var (served, missing) = Served(name);
        if (missing is not null) return missing;
        return await WithWriter(served!, async writer =>
        {
            var removed = await writer.DiscardDraftAsync(cancellationToken);
            return removed == 0 ? StoreAnswer.Error(404, $"There is no draft '{id}'.") : StoreAnswer.Ok(new JsonObject { ["discarded"] = removed });
        }, cancellationToken, id);
    }

    /// <summary>
    /// Submits a draft as a change request (an author): every write of the draft is proposed as one request in the usual way (the rules run now, as at approval; the row ids the draft gave are kept) and the draft is removed.
    /// A draft the data moved away from is refused with the answer a direct write would get, and stays.
    /// </summary>
    public async Task<StoreAnswer> SubmitDraftAsync(StoreCaller caller, string name, string id, byte[] body, CancellationToken cancellationToken) =>
        Needs(caller, ServerRole.Author) ?? await ProposeDraftAsync(caller, name, id, body, cancellationToken);

    /// <summary>Submits a draft as a change request, as <see cref="SubmitDraftAsync"/> does, for a caller whose role was already checked.</summary>
    public async Task<StoreAnswer> ProposeDraftAsync(StoreCaller caller, string name, string id, byte[] body, CancellationToken cancellationToken)
    {
        var (served, missing) = Served(name);
        if (missing is not null) return missing;
        if (Parse(body) is not { Ok: true, Node: var node }) return StoreAnswer.Error(400, "The body is not JSON.");
        return await WithWriter(served!, async draft =>
        {
            var changes = await draft.DraftChangesAsync(cancellationToken);
            if (changes.Count == 0) return StoreAnswer.Error(404, $"There is no draft '{id}'.");
            var actor = new WriteActor(caller.UserId, caller.AuditName);
            await Plain(draft).ValidateAsync(changes, actor, cancellationToken);
            var request = requests.Propose(name, caller, (string?)node?["description"] ?? $"Submitted from the draft '{id}'", new JsonArray([.. changes.Select(c => (JsonNode)RowJson.Change(c))]));
            await draft.DiscardDraftAsync(cancellationToken);
            return new StoreAnswer(202, request.ToJson(withChanges: false));
        }, cancellationToken, id);
    }

    private ModelWriter Plain(ModelWriter draftWriter) => draftWriter.WithoutDraft();

    private static JsonObject DraftJson(string id, IReadOnlyList<DraftEntry> entries) => new()
    {
        ["id"] = id,
        ["writes"] = new JsonArray([.. entries.Select(e => (JsonNode)new JsonObject
        {
            ["seq"] = e.Seq, ["at"] = e.At.ToString("O"), ["actor"] = e.Actor.Id, ["actor_name"] = e.Actor.Name, ["applies"] = e.Applies, ["problem"] = e.Problem,
            ["changes"] = new JsonArray([.. e.Changes.Select(c => (JsonNode)RowJson.Change(c))]),
        })]),
    };

    /// <summary>Whether a batch waits for approval: the model asks for it, or the caller may apply only some of its entities (an app whose manifest gives `change request` and not `write` for one of them).</summary>
    internal static bool Waits(bool modelNeedsApproval, IEnumerable<string> entities, Func<string, bool>? mayApply) =>
        modelNeedsApproval || (mayApply is not null && entities.Any(e => !mayApply(e)));

    public StoreAnswer Requests(StoreCaller caller, string name, string? state)
    {
        if (Needs(caller, ServerRole.Viewer) is { } denied) return denied;
        var answer = ListRequests(name, state);
        if (answer.Status != 200 || answer.Body is not JsonObject body) return answer;
        // whether this caller may decide them, by the rule DecideAsync applies: what the console's Approvals page shows beside each row
        var (served, _) = Served(name);
        var needs = served is not null && ChangeApproval.AdministratorDecides(served.Model) ? ServerRole.Admin : ServerRole.Author;
        body["can_decide"] = served is not null && !caller.IsAgent && Needs(caller, needs) is null;
        return answer;
    }

    /// <summary>The model's change requests and who may decide them, as <see cref="Requests"/> lists them without saying whether the caller may: for a caller whose role was already checked.</summary>
    public StoreAnswer ListRequests(string name, string? state)
    {
        if (state is { Length: > 0 } && state is not (GroupChangeRequest.Pending or GroupChangeRequest.Approved or GroupChangeRequest.Rejected)) return StoreAnswer.Error(400, "state is pending, approved or rejected.");
        var (served, _) = Served(name);
        return StoreAnswer.Ok(new JsonObject
        {
            ["requests"] = new JsonArray([.. requests.List(name, state is { Length: > 0 } ? state : null).Select(r => (JsonNode)r.ToJson(withChanges: false))]),
            ["decision_needs"] = served is not null && ChangeApproval.AdministratorDecides(served.Model) ? AdministratorDecides : AuthorDecides,
        });
    }

    public StoreAnswer Request(StoreCaller caller, string name, string id) => Needs(caller, ServerRole.Viewer) ?? ReadRequest(name, id);

    /// <summary>One change request with its changes, for a caller whose role was already checked.</summary>
    public StoreAnswer ReadRequest(string name, string id)
    {
        return requests.Find(name, id) is { } request ? StoreAnswer.Ok(request.ToJson()) : StoreAnswer.Error(404, "There is no such change request.");
    }

    /// <summary>
    /// One change request as <paramref name="caller"/>'s row and column rules leave it: the values of each change through the column rules of its entity, and a change of an entity with row rules only when the caller
    /// can read the row it changes now (an insert has no row yet, so it is left out). <c>withheld</c> says how many changes were left out, so a reader knows the request holds more than they see.
    /// </summary>
    public async Task<StoreAnswer> ReadRequestAsync(StoreCaller caller, string name, string id, CancellationToken cancellationToken)
    {
        var (served, missing) = Served(name);
        if (missing is not null) return missing;
        if (requests.Find(name, id) is not { } request) return StoreAnswer.Error(404, "There is no such change request.");
        var json = request.ToJson();
        if (json["changes"] is not JsonArray proposed) return StoreAnswer.Ok(json);
        var (changes, bad) = RowJson.Changes(proposed);
        if (bad is not null) return StoreAnswer.Error(500, $"The change request {id} holds a change that cannot be read: {bad}");
        return await WithWriter(served!, async writer =>
        {
            var (kept, withheld) = await AsReaderAsync(served!, caller, writer, changes!, cancellationToken);
            json["changes"] = kept;
            json["withheld"] = withheld;
            return StoreAnswer.Ok(json);
        }, cancellationToken, readAs: caller);
    }

    /// <summary>One draft as <see cref="ReadDraftAsync"/> gives it, with the changes of each write as <paramref name="caller"/>'s row and column rules leave them (<see cref="ReadRequestAsync"/>).</summary>
    public async Task<StoreAnswer> ReadDraftAsync(StoreCaller caller, string name, string id, CancellationToken cancellationToken)
    {
        var draft = await ReadDraftAsync(name, id, cancellationToken);
        if (draft.Status != 200 || draft.Body["writes"] is not JsonArray writes) return draft;
        var (served, _) = Served(name);
        return await WithWriter(served!, async writer =>
        {
            foreach (var write in writes.OfType<JsonObject>())
            {
                if (write["changes"] is not JsonArray written || RowJson.Changes(written) is not ({ } changes, null)) continue;
                var (kept, withheld) = await AsReaderAsync(served!, caller, writer, changes, cancellationToken);
                write["changes"] = kept;
                write["withheld"] = withheld;
            }
            return draft;
        }, cancellationToken, readAs: caller);
    }

    /// <summary>The changes a reader may see, each shaped by their column rules, and how many were left out by their row rules. <paramref name="writer"/> reads the data (not a draft) as the reader.</summary>
    private async Task<(JsonArray Kept, int Withheld)> AsReaderAsync(ServedEntityModel served, StoreCaller caller, ModelWriter writer, IEnumerable<RowChange> changes, CancellationToken cancellationToken)
    {
        var treatments = access?.TreatmentsFor(served, caller) ?? ColumnTreatments.None;
        var kept = new JsonArray();
        var withheld = 0;
        foreach (var change in changes)
        {
            if (StoreEntityAccess.Limits(served, change.Entity) && (change.Action == RowAction.Insert || await writer.GetAsync(change.Entity, change.Key, cancellationToken) is null))
            {
                withheld++;
                continue;
            }
            kept.Add(Shaped(RowJson.Change(change), served, change.Entity, treatments));
        }
        return (kept, withheld);
    }

    /// <summary>Approves (the proposed changes are applied unchanged) or rejects a pending change request, with an optional <c>{"note": "..."}</c>; who may decide is the model's approval.</summary>
    public async Task<StoreAnswer> DecideAsync(StoreCaller caller, string name, string id, byte[] body, bool approve, CancellationToken cancellationToken)
    {
        var (served, missing) = Served(name);
        if (missing is not null) return missing;
        if (Needs(caller, ChangeApproval.AdministratorDecides(served!.Model) ? ServerRole.Admin : ServerRole.Author) is { } denied) return denied;
        if (caller.IsAgent) return StoreAnswer.Error(403, "An agent cannot decide a change request.");
        if (requests.Find(name, id) is not { } request) return StoreAnswer.Error(404, "There is no such change request.");
        if (request.State != GroupChangeRequest.Pending) return StoreAnswer.Error(409, $"This change request was already {request.State}.");
        if (Parse(body) is not { Ok: true, Node: var node }) return StoreAnswer.Error(400, "The body is not JSON.");
        var note = (string?)node?["note"];
        if (!approve)
            return requests.Decide(request, GroupChangeRequest.Rejected, caller, note) ? StoreAnswer.Ok(requests.Find(name, id)!.ToJson(withChanges: false))
                : StoreAnswer.Error(409, "This change request was decided meanwhile.");
        var (changes, bad) = RowJson.Changes(request.Changes);
        if (bad is not null) return StoreAnswer.Error(400, bad);
        return await WithWriter(served, async writer =>
        {
            await writer.ApplyAsync(changes!, new WriteActor(caller.UserId, $"{caller.Name ?? caller.UserId}, approving {request.ProposedByName ?? request.ProposedBy}'s change request {request.Id}"), cancellationToken);
            requests.Decide(request, GroupChangeRequest.Approved, caller, note);
            Written(served, changes!.Select(c => c.Entity));
            return StoreAnswer.Ok(requests.Find(name, id)!.ToJson(withChanges: false));
        }, cancellationToken);
    }

    /// <summary>An empty body is no JSON at all (<c>Node</c> null, still <c>Ok</c>); anything else must parse.</summary>
    private static (bool Ok, JsonNode? Node) Parse(byte[] body)
    {
        if (body.Length == 0) return (true, null);
        try { return (true, JsonNode.Parse(body)); }
        catch (JsonException) { return (false, null); }
    }

    /// <summary>Opens the model's data source (published with it, O04b) and runs <paramref name="work"/> with a writer on the model's tables; the writer's refusals become the store's answers.</summary>
    private async Task<StoreAnswer> WithWriter(ServedEntityModel served, Func<ModelWriter, Task<StoreAnswer>> work, CancellationToken cancellationToken, string? draft = null, StoreCaller? readAs = null)
    {
        var (text, engine, problem) = ConnectionOf(served);
        if (problem is not null) return StoreAnswer.Error(502, problem);
        try
        {
            await using var connection = await OpenAsync(text!, engine!, cancellationToken);
            var writer = new ModelWriter(served.Model, connection, engine!, schema: served.Model.Name, draft: draft) { OtherModels = OtherModelRowAsync };
            // a read is made as the caller: their row rules are resolved now, before the writer opens a transaction of its own (a write is never filtered, QR6)
            if (readAs is not null && access is not null && served.Model.Access is { Row.Count: > 0 }) writer.ReadAccess = access.For(served, readAs, writer);
            return await work(writer);
        }
        catch (StoreReadRefusedException refused) { return StoreAnswer.Error(403, refused.Message); }
        catch (WriteRefusedException refused) { return new StoreAnswer(422, RowJson.Refusal(refused)); }
        catch (VersionConflictException conflict) { return new StoreAnswer(409, new JsonObject { ["error"] = conflict.Message, ["expected_version"] = conflict.Expected, ["current_version"] = conflict.Current }); }
        catch (RowNotFoundException ex) { return StoreAnswer.Error(404, ex.Message); }
        catch (Exception ex) when (ex is StoreNotSupportedException or DbDataKit.DataModel.Storage.StorageException) { return StoreAnswer.Error(422, ex.Message); }
        catch (DbException) { return StoreAnswer.Error(502, $"The database of the data source '{served.DataSource}' could not be reached."); }
    }

    /// <summary>The connection text and engine of the data source a served model's tables are on, or the words of why it cannot be opened here.</summary>
    private (string? Text, string? Engine, string? Problem) ConnectionOf(ServedEntityModel served)
    {
        var current = options();
        if (!current.DataSources.TryGetValue(served.DataSource, out var source))
            return (null, null, $"The data source '{served.DataSource}' the model's tables are on is not served here.");
        var engine = source.Provider.ToLowerInvariant() switch { EngineNames.SqlServer => EngineNames.SqlServer, EngineNames.Postgres => EngineNames.Postgres, _ => null };
        if (engine is null) return (null, null, $"The data source '{served.DataSource}' is {source.Provider}; a model's tables are on SQL Server or PostgreSQL.");
        try { return (secrets.ResolveConnectionString($"Gateway:DataSources:{served.DataSource}:ConnectionString", source.ConnectionString, source.Provider) ?? source.ConnectionString, engine, null); }
        catch (Exception ex) when (ex is SecretNotFoundException or InvalidOperationException)
        {
            // recovery: the words say which login is missing; the secret's own message could name where secrets are kept
            return (null, null, $"The login of the data source '{served.DataSource}' cannot be found here.");
        }
    }

    private static async Task<DbConnection> OpenAsync(string text, string engine, CancellationToken cancellationToken)
    {
        DbConnection connection = engine == EngineNames.SqlServer ? new Microsoft.Data.SqlClient.SqlConnection(text) : new Npgsql.NpgsqlConnection(text);
        try { await connection.OpenAsync(cancellationToken); }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
        return connection;
    }

    /// <summary>
    /// A write's lookup of the row a value points at in another entity model this group serves, read on that model's own data source (no foreign key spans two models). A model the group does not serve, or whose database cannot be
    /// reached, is the words of the refusal: the reference cannot be said to hold. Design: DbDataStore/README.md#the-model-model1
    /// </summary>
    private async Task<string?> OtherModelRowAsync(string model, string entity, string? attribute, object value, CancellationToken cancellationToken)
    {
        if (models.Find(model) is not { } other) return $"it points at `{model}.{entity}`, and `{model}` is not an entity model this group serves, so the row it points at cannot be found.";
        var (text, engine, problem) = ConnectionOf(other);
        if (problem is not null) return $"it points at `{model}.{entity}`, which cannot be read here: {problem}";
        try
        {
            await using var connection = await OpenAsync(text!, engine!, cancellationToken);
            var reader = new ModelWriter(other.Model, connection, engine!, schema: other.Model.Name);
            return await reader.HoldsAsync(entity, attribute, value, cancellationToken) ? null : $"`{model}.{entity}` has no row with that `{attribute ?? "key"}`.";
        }
        // recovery (each catch below): the row cannot be found, so the reference does not hold and the write is refused with these words
        catch (WriteRefusedException ex) { return $"it points at `{model}.{entity}`: {string.Join(" ", ex.Violations.Select(v => v.Message))}"; }
        // recovery: as above
        catch (StoreNotSupportedException ex) { return $"it points at `{model}.{entity}`: {ex.Message}"; }
        // recovery: as above
        catch (DbException) { return $"it points at `{model}.{entity}`, and the database of the data source '{other.DataSource}' could not be reached to find the row."; }
    }
}
