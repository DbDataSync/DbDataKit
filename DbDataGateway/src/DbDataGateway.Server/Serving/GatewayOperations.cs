using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using DbDataKit.Cli;
using DbDataKit.Operations;
using DbDataKit.Serving;
using DbDataKit.Store;
using DbDataKit.Serving.Semantic;
using DbDataKit.Views;

namespace DbDataGateway.Server.Serving;

/// <summary>The input of an operation that takes nothing (a list).</summary>
public sealed record GatewayNoInput;

/// <summary>The input of an operation on one model.</summary>
public sealed record GatewayModelInput([property: Description("The model's name.")] string Model);

/// <summary>The input of <c>semantic-model query</c>.</summary>
public sealed record SemanticQueryInput(
    [property: Description("The semantic model's name.")] string Model,
    [property: Description("The semantic request, e.g. {\"spec_version\":\"0.3\",\"kind\":\"query\",\"query\":{\"measures\":[\"orders.net_revenue\"],\"attributes\":[\"customers.region\"],\"limit\":20}}.")] JsonObject Request);

/// <summary>A semantic model the caller may query.</summary>
public sealed record SemanticModelLine(string Name, string? Title, int? Version);

/// <summary>The semantic models the caller may query.</summary>
public sealed record SemanticModelList(IReadOnlyList<SemanticModelLine> Models);

/// <summary>A measure or an attribute of a semantic model, as the caller may see it.</summary>
public sealed record SemanticMember(string Name, string? Title, string? Description, string? Type);

/// <summary>What a semantic model offers the caller: its measures and attributes.</summary>
public sealed record SemanticCatalog(string Model, IReadOnlyList<SemanticMember> Measures, IReadOnlyList<SemanticMember> Attributes);

/// <summary>A dashboard or a report published to this group, with the version served.</summary>
public sealed record ViewLine(string Kind, string Name, int? Version);

/// <summary>The dashboards and reports published to this group.</summary>
public sealed record ViewList(IReadOnlyList<ViewLine> Views);

/// <summary>A master data model published to this group.</summary>
public sealed record EntityModelLine(string Name, string? Title, int? Version, IReadOnlyList<string> Entities);

/// <summary>The master data models published to this group.</summary>
public sealed record EntityModelList(IReadOnlyList<EntityModelLine> Models);

/// <summary>The input of <c>entity-row list</c>.</summary>
public sealed record EntityRowsInput(
    [property: Description("The model's name.")] string Model,
    [property: Description("The entity's name.")] string Entity,
    [property: Description("How many rows at most (100 when left out).")] int? Limit = null);

/// <summary>The input of <c>entity-row write</c>.</summary>
public sealed record EntityChangesInput(
    [property: Description("The model's name.")] string Model,
    [property: Description("The changes, as the store module's changes route takes them: {action: insert|update|delete, entity, key, values, expected_version, effective_from}.")] JsonArray Changes,
    [property: Description("Why, in a sentence.")] string? Description = null);

/// <summary>What a batch of changes did: written at once, or kept as a change request when the model asks for approval of the caller's writes.</summary>
/// <param name="Applied">How many changes were written; 0 when the batch waits as a change request.</param>
/// <param name="ChangeRequest">The change request's id, when the batch waits for the model's approver.</param>
/// <param name="State">The change request's state, when there is one.</param>
public sealed record EntityRowsWritten(int Applied, string? ChangeRequest, string? State);

/// <summary>The input of <c>entity-row show</c>.</summary>
public sealed record EntityRowInput(
    [property: Description("The model's name.")] string Model,
    [property: Description("The entity's name.")] string Entity,
    [property: Description("The row's key: each attribute of the entity's key and its value, e.g. {\"customer_id\": 42}.")] JsonObject Key,
    [property: Description("A time (ISO 8601, e.g. 2026-06-30T00:00:00Z): the version of the row that held then; leave out for the row as it is now.")] string? AsOf = null);

/// <summary>The input of <c>entity-row history</c>.</summary>
public sealed record EntityRowHistoryInput(
    [property: Description("The model's name.")] string Model,
    [property: Description("The entity's name.")] string Entity,
    [property: Description("The row's key: each attribute of the entity's key and its value, e.g. {\"customer_id\": 42}.")] JsonObject Key);

/// <summary>The input of an operation on one draft of a model.</summary>
public sealed record EntityDraftInput(
    [property: Description("The model's name.")] string Model,
    [property: Description("The draft's id, as entity-draft list gives it.")] string Draft);

/// <summary>The input of <c>entity-draft submit</c>.</summary>
public sealed record EntityDraftSubmitInput(
    [property: Description("The model's name.")] string Model,
    [property: Description("The draft's id, as entity-draft list gives it.")] string Draft,
    [property: Description("Why, in a sentence; the change request carries it.")] string? Description = null);

/// <summary>The input of <c>change-request list</c>.</summary>
public sealed record ChangeRequestListInput(
    [property: Description("The model's name.")] string Model,
    [property: Description("pending, approved or rejected; leave out for every state.")] string? State = null);

/// <summary>The input of <c>change-request show</c>.</summary>
public sealed record ChangeRequestInput(
    [property: Description("The model's name.")] string Model,
    [property: Description("The change request's id, as change-request list gives it.")] string Id);

/// <summary>The input of <c>semantic-model explain</c>.</summary>
public sealed record SemanticExplainInput(
    [property: Description("The semantic model's name.")] string Model,
    [property: Description("The query to plan without running it, as a semantic query's \"query\" part, e.g. {\"measures\":[\"orders.net_revenue\"],\"attributes\":[\"customers.region\"],\"limit\":20}.")] JsonObject Query);

/// <summary>The input of <c>semantic-model members</c>.</summary>
public sealed record SemanticMembersInput(
    [property: Description("The semantic model's name.")] string Model,
    [property: Description("The attribute whose values are listed, e.g. customers.region.")] string Attribute,
    [property: Description("Only the values that contain these letters.")] string? Search = null,
    [property: Description("How many values at most (100 when left out).")] int? Limit = null);

/// <summary>The input of <c>view validate</c>.</summary>
public sealed record ViewValidateInput(
    [property: Description("The document as JSON (dashboard/1 or report/1).")] JsonObject Document,
    [property: Description("The kind you mean it to be, dashboard or report; leave out to accept either.")] string? Kind = null);

/// <summary>The input of <c>dashboard draft</c> and <c>report draft</c>.</summary>
public sealed record ViewDraftInput(
    [property: Description("The document's name: lower case letters, digits, '_' and '-'.")] string Name,
    [property: Description("The document as JSON: widgets whose encodings name the fields of a model, and their layouts; no URLs, no code, no raw HTML, no sql.")] JsonObject Document);

/// <summary>The input of <c>layout add</c>.</summary>
public sealed record LayoutAddInput(
    [property: Description("The document's kind: dashboard or report.")] string Kind,
    [property: Description("The document's name.")] string Name,
    [property: Description("The layout as JSON.")] JsonObject Layout);

/// <summary>The input of <c>view pin</c>.</summary>
public sealed record ViewPinInput(
    [property: Description("The dashboard's name.")] string Dashboard,
    [property: Description("The id the widget gets.")] string WidgetId,
    [property: Description("The widget as JSON, as a dashboard writes it.")] JsonObject Widget);

/// <summary>What a check or a save of a dashboard or report gave.</summary>
public sealed record ViewChecked(bool Valid, string Message);

/// <summary>
/// Who a call of the Gateway's operations is, as the serving and store code knows them, made by the host that received the call: the <c>mcp</c> module makes them from the identity home's user the
/// token signed in, the management API from the person the console's token names. Null when the caller is not one the Gateway can serve (a person who is not of the identity home has no data
/// source to read).
/// </summary>
/// <param name="Store">The caller of the group's store.</param>
/// <param name="Serving">The caller of the serving services, whose home groups decide the data sources, the row rules and the column masks.</param>
public sealed record GatewayOperationCallers(Func<OperationCaller, StoreCaller?> Store, Func<OperationCaller, GatewayCaller?> Serving);

/// <summary>
/// The Gateway's own operations: what an agent reads and drafts as the person, written once and offered by the <c>mcp</c> module to the Gateway's end users' agents (under the module's tool names) and
/// by the console to agents on its MCP endpoint (mapped with <c>MapServerOperations</c>). Every read goes through the serving services or the group's store as the person, so their home groups decide
/// the data sources, the row rules and the column masks; the pipeline checks each operation's role, and nothing here does. A dashboard or report draft is saved as a user document of the caller.
/// Design: docs/serving-layer.md#the-mcp-module
/// </summary>
/// <param name="serving">The serving services the other modules use.</param>
/// <param name="semantic">The semantic models this group serves.</param>
/// <param name="store">The group's master data.</param>
/// <param name="views">The dashboards and reports published to the group, when the host has them.</param>
/// <param name="userViews">The person's own documents, where drafts are saved.</param>
/// <param name="callers">Who a call is, as the serving and store code knows them.</param>
public sealed class GatewayOperations(IServingServices serving, SemanticModels semantic, GroupStoreApi store, Func<GatewayViewsPublishing?> views, UserViewStore userViews, GatewayOperationCallers callers)
{

    private const string QuerySchema = """
        {"type":"object","additionalProperties":false,"required":["status","columns","rows"],"properties":{
          "status":{"type":"string","description":"ok, explained or unsupported."},
          "reason":{"type":["string","null"],"description":"Why the request was not run, when it was not."},
          "columns":{"type":"array","items":{"type":"object","additionalProperties":false,"required":["name","type"],"properties":{"name":{"type":"string"},"type":{"type":"string"},"binding":{"type":"string"}}}},
          "rows":{"type":"array","items":{"type":"array","items":{"type":["string","number","integer","boolean","null"]}},"description":"The rows, each an array in the order of the columns."},
          "warnings":{"type":"array","items":{"type":["string","null"]}},
          "request_hash":{"type":["string","null"]},
          "remaining":{"type":["string","null"],"description":"What the engine left out, as JSON text, when it did not run every step."}}}
        """;

    private const string RowsSchema = """
        {"type":"object","additionalProperties":false,"required":["rows","limit","offset"],"properties":{
          "rows":{"type":"array","items":{"type":"object","additionalProperties":false,"required":["values"],"properties":{
            "values":{"type":"object","additionalProperties":{"type":["string","number","integer","boolean","null"]},"description":"The row's attributes as the caller's column rules leave them."},
            "version":{"type":["string","number","integer","boolean","null"]},"valid_from":{"type":["string","null"]},"valid_to":{"type":["string","null"]}}}},
          "limit":{"type":"integer"},"offset":{"type":"integer"},
          "total":{"type":["integer","null"],"description":"How many rows the caller may read in all, for an entity with row rules."}}}
        """;

    private const string RowProperties = """
        "values":{"type":"object","additionalProperties":{"type":["string","number","integer","boolean","null"]},"description":"The row's attributes as the caller's column rules leave them."},
        "version":{"type":["string","number","integer","boolean","null"]},"valid_from":{"type":["string","null"]},"valid_to":{"type":["string","null"]}
        """;

    private const string RowSchema = """{"type":"object","additionalProperties":false,"required":["values"],"properties":{""" + RowProperties + "}}";

    private const string HistorySchema = """{"type":"object","additionalProperties":false,"required":["versions"],"properties":{"versions":{"type":"array","description":"Every version of the row, oldest first.","items":{"type":"object","additionalProperties":false,"required":["values"],"properties":{""" + RowProperties + "}}}}}";

    private const string ChangeSchema = """
        {"type":"object","additionalProperties":false,"required":["action","entity"],"properties":{
          "action":{"type":"string","description":"insert, update or delete."},"entity":{"type":"string"},
          "key":{"type":"object","additionalProperties":{"type":["string","number","integer","boolean","null"]}},
          "expected_version":{"type":["string","number","integer","boolean","null"]},
          "values":{"type":"object","additionalProperties":{"type":["string","number","integer","boolean","null"]}},
          "effective_from":{"type":["string","null"]}}}
        """;

    private const string DraftsSchema = """
        {"type":"object","additionalProperties":false,"required":["drafts"],"properties":{"drafts":{"type":"array","items":{"type":"object","additionalProperties":false,"required":["id","writes"],"properties":{
          "id":{"type":"string"},"writes":{"type":"integer"},"first_at":{"type":["string","null"]},"last_at":{"type":["string","null"]}}}}}}
        """;

    private const string DraftSchema = """
        {"type":"object","additionalProperties":false,"required":["id","writes"],"properties":{"id":{"type":"string"},"writes":{"type":"array","items":{"type":"object","additionalProperties":false,"required":["seq","changes"],"properties":{
          "seq":{"type":["integer","number"]},"at":{"type":["string","null"]},"actor":{"type":["string","null"]},"actor_name":{"type":["string","null"]},"applies":{"type":"boolean"},"problem":{"type":["string","null"]},
          "changes":{"type":"array","items":
        """ + ChangeSchema + "}," + Withheld + "}}}}}";

    private const string RequestProperties = """
        "id":{"type":"string"},"model":{"type":"string"},"instance":{"type":["string","null"]},"state":{"type":"string","description":"pending, approved or rejected."},
        "proposed_by":{"type":["string","null"]},"proposed_by_name":{"type":["string","null"]},"by_agent":{"type":"boolean"},"proposed_at":{"type":["string","null"]},"description":{"type":["string","null"]},
        "change_count":{"type":"integer"},"decided_by":{"type":["string","null"]},"decided_at":{"type":["string","null"]},"note":{"type":["string","null"]}
        """;

    private const string RequestsSchema =
        """{"type":"object","additionalProperties":false,"required":["requests"],"properties":{"requests":{"type":"array","items":{"type":"object","additionalProperties":false,"required":["id","state"],"properties":{"""
        + RequestProperties
        + """}}},"decision_needs":{"type":"string","description":"Who may approve or reject them: an administrator, or an author or an administrator. An agent never may."},"""
        + """ "can_decide":{"type":"boolean","description":"Whether you, the person the call is made as, may approve or reject them, on the console's Approvals page. An agent never decides one."}}}""";

    private const string RequestSchema = """{"type":"object","additionalProperties":false,"required":["id","state"],"properties":{""" + RequestProperties + ""","changes":{"type":"array","items":""" + ChangeSchema + "}," + Withheld + "}}";

    /// <summary>The version of the semantic request a call is sent as: the one the requests in the inputs' examples state.</summary>
    private const string SemanticSpecVersion = "0.3";

    private const string Withheld = "\"withheld\":{\"type\":\"integer\",\"description\":\"How many changes your row rules leave out: a change of a row you cannot read, or an insert into an entity with row rules.\"}";

    private const string ModelSchema = """
        {"type":"object","additionalProperties":false,"required":["name","entities"],"properties":{
          "name":{"type":"string"},"title":{"type":["string","null"]},"approval":{"type":"string"},"instances":{"type":"string"},
          "entities":{"type":"array","items":{"type":"object","additionalProperties":false,"required":["name","key","attributes"],"properties":{
            "name":{"type":"string"},"title":{"type":["string","null"]},"key":{"type":"array","items":{"type":"string"}},"history":{"type":"string"},"role":{"type":"string"},
            "attributes":{"type":"array","items":{"type":"object","additionalProperties":false,"required":["name","type"],"properties":{
              "name":{"type":"string"},"title":{"type":["string","null"]},"type":{"type":"string"},"kind":{"type":"string"},
              "length":{"type":["integer","null"]},"precision":{"type":["integer","null"]},"scale":{"type":["integer","null"]},
              "required":{"type":"boolean"},"unique":{"type":"boolean"},"default":{"type":["string","number","integer","boolean","null"]},"pattern":{"type":["string","null"]},"min":{"type":["string","number","integer","boolean","null"]},"max":{"type":["string","number","integer","boolean","null"]},
              "allowed":{"type":["array","null"],"items":{"type":["string","number","integer","boolean","null"]}},
              "references":{"type":["object","null"],"additionalProperties":false,"properties":{"model":{"type":["string","null"]},"entity":{"type":["string","null"]},"attribute":{"type":["string","null"]}}},
              "access":{"type":"string","description":"How the caller's column rules treat the attribute, when they do."}}}},
            "rules":{"type":"array","items":{"type":"object","additionalProperties":false,"properties":{"kind":{"type":"string"},"attribute":{"type":["string","null"]},"group_by":{"type":"array","items":{"type":"string"}}}}}}}}}}
        """;

    public Operation<GatewayNoInput, SemanticModelList> SemanticModelListing => new("semantic-model", "list", "Lists the semantic models you may query: those whose data sources your home groups reach",
        EffectClass.OfflineOnly, (caller, _, _) =>
        {
            var reader = ServingOf(caller);
            return Task.FromResult(new SemanticModelList([.. semantic.All.Where(m => MayRead(reader, m)).Select(m => m.Name).Distinct(StringComparer.OrdinalIgnoreCase)
                .Order(StringComparer.OrdinalIgnoreCase).Select(name => new SemanticModelLine(name, null, null))]));
        })
    {
        Text = list => list.Models.Count == 0 ? "There is no semantic model you may query." : string.Join('\n', list.Models.Select(m => m.Name)),
    };

    public Operation<GatewayModelInput, SemanticCatalog> SemanticModelDescribe => new("semantic-model", "describe", "Shows the measures and attributes of a semantic model, as you may see them",
        EffectClass.OfflineOnly, async (caller, input, cancellation) =>
        {
            var reader = MustRead(caller, input.Model);
            var catalog = await Serve(() => SemanticRest.CatalogAsync(serving, new ServingContext(reader), input.Model, cancellation)).ConfigureAwait(false);
            return catalog.Deserialize<SemanticCatalog>(OperationJson.Options) ?? throw new InvalidOperationException($"The catalog of '{input.Model}' read as nothing.");
        })
    {
        TargetInput = ["model"],
    };

    public Operation<SemanticQueryInput, JsonObject> SemanticModelQuery => new("semantic-model", "query", "Runs a read-only semantic query (measures, attributes, filters, limit) with your own access rules",
        EffectClass.TargetReadOnly, async (caller, input, cancellation) =>
        {
            var reader = MustRead(caller, input.Model);
            return Remaining(await Serve(() => SemanticRest.QueryAsync(serving, new ServingContext(reader), input.Model, input.Request.ToJsonString(), cancellation)).ConfigureAwait(false));
        })
    {
        Needs = [Need.OnServer(OperationRoles.Viewer)],
        TargetInput = ["model"],
        DataSchema = QuerySchema,
    };

    public Operation<GatewayNoInput, ViewList> ViewListing => new("view", "list", "Lists the dashboards and reports published to this group, with the version served", EffectClass.OfflineOnly,
        (_, _, _) => Task.FromResult(new ViewList([.. (views()?.List() ?? []).OrderBy(h => h.Name, StringComparer.Ordinal).Select(h => new ViewLine(h.Kind, h.Name, h.Active))])))
    {
        Text = list => list.Views.Count == 0 ? "No dashboard or report is published to this group." : string.Join('\n', list.Views.Select(v => $"{v.Kind} {v.Name} v{v.Version}")),
    };

    public Operation<GatewayNoInput, EntityModelList> EntityModelListing => new("entity-model", "list", "Lists the master data models published to this group, with their entities",
        EffectClass.OfflineOnly, (_, _, _) => Task.FromResult(Read<EntityModelList>(store.Models())))
    {
        Text = list => list.Models.Count == 0 ? "No master data model is published to this group." : string.Join('\n', list.Models.Select(m => $"{m.Name}: {string.Join(", ", m.Entities)}")),
    };

    public Operation<GatewayModelInput, JsonObject> EntityModelDescribe => new("entity-model", "describe", "Shows the entities of a published master data model (attributes, keys, rules), as your column rules leave them",
        EffectClass.OfflineOnly, (caller, input, _) => Task.FromResult(Body(store.SchemaFor(StoreOf(caller), input.Model))))
    {
        TargetInput = ["model"],
        DataSchema = ModelSchema,
    };

    public Operation<EntityRowsInput, JsonObject> EntityRowListing => new("entity-row", "list", "Reads a page of rows of an entity of a published master data model, through your row and column rules",
        EffectClass.TargetReadOnly, async (caller, input, cancellation) =>
        {
            var query = input.Limit is { } limit ? new Dictionary<string, string> { ["limit"] = limit.ToString(System.Globalization.CultureInfo.InvariantCulture) } : new Dictionary<string, string>();
            return Body(await store.ReadRowsAsync(StoreOf(caller), input.Model, input.Entity, query, cancellation).ConfigureAwait(false));
        })
    {
        Needs = [Need.OnServer(OperationRoles.Viewer)],
        TargetInput = ["model"],
        DataSchema = RowsSchema,
    };

    public Operation<EntityChangesInput, EntityRowsWritten> EntityRowWrite => new("entity-row", "write", "Writes a batch of inserts, updates and deletes to a published master data model; the model's own approval still applies",
        EffectClass.TargetDataWrites, async (caller, input, cancellation) =>
        {
            var body = JsonSerializer.SerializeToUtf8Bytes(new JsonObject { ["changes"] = input.Changes.DeepClone(), ["description"] = input.Description });
            var answer = await store.WriteChangesAsync(StoreOf(caller), input.Model, body, mayWrite: null, cancellation).ConfigureAwait(false);
            var written = Body(answer);
            return answer.Status == 202
                ? new EntityRowsWritten(0, Text(written, "id"), Text(written, "state"))
                : new EntityRowsWritten(written["applied"] is JsonValue applied && applied.TryGetValue<int>(out var count) ? count : 0, null, null);
        })
    {
        // writing master data is an author's, as on the store module's route
        Needs = [Need.OnServer(OperationRoles.Author)],
        TargetInput = ["model"],
        Text = done => done.ChangeRequest is { } id ? $"The batch waits for the model's approver as the change request {id}." : $"Wrote {done.Applied} change(s).",
    };

    public Operation<EntityRowInput, JsonObject> EntityRowShow => new("entity-row", "show", "Reads one row of an entity by its key, as it is now or as it was at a time, through your row and column rules",
        EffectClass.TargetReadOnly, async (caller, input, cancellation) =>
        {
            var query = KeyQuery(input.Key);
            if (input.AsOf is { Length: > 0 } asOf) query["as_of"] = asOf;
            return Body(await store.ReadRowAsync(StoreOf(caller), input.Model, input.Entity, query, cancellation).ConfigureAwait(false));
        })
    {
        Needs = [Need.OnServer(OperationRoles.Viewer)],
        TargetInput = ["model"],
        DataSchema = RowSchema,
    };

    public Operation<EntityRowHistoryInput, JsonObject> EntityRowHistory => new("entity-row", "history", "Reads every version of one row of an entity, oldest first, through your row and column rules",
        EffectClass.TargetReadOnly, async (caller, input, cancellation) =>
        {
            var query = KeyQuery(input.Key);
            query["history"] = "true";
            return Body(await store.ReadRowAsync(StoreOf(caller), input.Model, input.Entity, query, cancellation).ConfigureAwait(false));
        })
    {
        Needs = [Need.OnServer(OperationRoles.Viewer)],
        TargetInput = ["model"],
        DataSchema = HistorySchema,
    };

    public Operation<GatewayModelInput, JsonObject> EntityDraftListing => new("entity-draft", "list", "Lists the drafts of a master data model in this group: writes kept apart from the data until they are submitted",
        EffectClass.OfflineOnly, async (_, input, cancellation) => Body(await store.ReadDraftsAsync(input.Model, cancellation).ConfigureAwait(false)))
    {
        TargetInput = ["model"],
        DataSchema = DraftsSchema,
    };

    public Operation<EntityDraftInput, JsonObject> EntityDraftShow => new("entity-draft", "show", "Shows one draft of a master data model: each write with its changes through your row and column rules, and whether it still applies on top of the data",
        EffectClass.TargetReadOnly, async (caller, input, cancellation) => Body(await store.ReadDraftAsync(StoreOf(caller), input.Model, input.Draft, cancellation).ConfigureAwait(false)))
    {
        Needs = [Need.OnServer(OperationRoles.Viewer)],
        TargetInput = ["model", "draft"],
        DataSchema = DraftSchema,
    };

    public Operation<EntityDraftInput, JsonObject> EntityDraftDiscard => new("entity-draft", "discard", "Removes a draft of a master data model; the data and the other drafts are not touched",
        EffectClass.TargetDataWrites, async (_, input, cancellation) => Body(await store.RemoveDraftAsync(input.Model, input.Draft, cancellation).ConfigureAwait(false)))
    {
        // removing a draft is an author's, as on the store module's route
        Needs = [Need.OnServer(OperationRoles.Author)],
        Traits = TraitTable.For(EffectClass.TargetDataWrites) | Traits.Deletes,
        TargetInput = ["model", "draft"],
        DataSchema = """{"type":"object","additionalProperties":false,"required":["discarded"],"properties":{"discarded":{"type":"integer","description":"How many writes the draft held."}}}""",
    };

    public Operation<EntityDraftSubmitInput, JsonObject> EntityDraftSubmit => new("entity-draft", "submit", "Submits a draft of a master data model as one change request for the model's approver; the draft is removed",
        EffectClass.TargetDataWrites, async (caller, input, cancellation) =>
        {
            var body = JsonSerializer.SerializeToUtf8Bytes(new JsonObject { ["description"] = input.Description });
            return Body(await store.ProposeDraftAsync(StoreOf(caller), input.Model, input.Draft, body, cancellation).ConfigureAwait(false));
        })
    {
        Needs = [Need.OnServer(OperationRoles.Author)],
        TargetInput = ["model", "draft"],
        DataSchema = """{"type":"object","additionalProperties":false,"required":["id","state"],"properties":{""" + RequestProperties + "}}",
    };

    public Operation<ChangeRequestListInput, JsonObject> ChangeRequestListing => new("change-request", "list", "Lists the change requests of a master data model, and who may decide them",
        EffectClass.OfflineOnly, (_, input, _) => Task.FromResult(Body(store.ListRequests(input.Model, input.State))))
    {
        TargetInput = ["model"],
        DataSchema = RequestsSchema,
    };

    public Operation<ChangeRequestInput, JsonObject> ChangeRequestShow => new("change-request", "show", "Shows one change request of a master data model with the changes it proposes, through your row and column rules",
        EffectClass.TargetReadOnly, async (caller, input, cancellation) => Body(await store.ReadRequestAsync(StoreOf(caller), input.Model, input.Id, cancellation).ConfigureAwait(false)))
    {
        Needs = [Need.OnServer(OperationRoles.Viewer)],
        TargetInput = ["model", "id"],
        DataSchema = RequestSchema,
    };

    public Operation<SemanticExplainInput, JsonObject> SemanticModelExplain => new("semantic-model", "explain", "Plans a semantic query without running it, with your own access rules: the scans it would make and why",
        EffectClass.OfflineOnly, async (caller, input, cancellation) =>
        {
            var reader = MustRead(caller, input.Model);
            var request = new JsonObject { ["spec_version"] = SemanticSpecVersion, ["kind"] = "explain", ["query"] = input.Query.DeepClone() };
            return Remaining(await Serve(() => SemanticRest.RunAsync(serving, new ServingContext(reader), input.Model, request.ToJsonString(), SemanticRest.MaxRows, cancellation)).ConfigureAwait(false));
        })
    {
        TargetInput = ["model"],
        DataSchema = QuerySchema,
    };

    public Operation<SemanticMembersInput, JsonObject> SemanticModelMembers => new("semantic-model", "members", "Lists the values of an attribute of a semantic model that you may see, to choose a filter's or a parameter's value from",
        EffectClass.TargetReadOnly, async (caller, input, cancellation) =>
        {
            var reader = MustRead(caller, input.Model);
            var limit = Math.Clamp(input.Limit ?? 100, 1, SemanticRest.MaxRows);
            var request = new JsonObject { ["spec_version"] = SemanticSpecVersion, ["kind"] = "members", ["attribute"] = input.Attribute, ["limit"] = limit };
            if (input.Search is { Length: > 0 } search) request["search"] = search;
            return Remaining(await Serve(() => SemanticRest.RunAsync(serving, new ServingContext(reader), input.Model, request.ToJsonString(), limit, cancellation)).ConfigureAwait(false));
        })
    {
        Needs = [Need.OnServer(OperationRoles.Viewer)],
        TargetInput = ["model"],
        DataSchema = QuerySchema,
    };

    public Operation<ViewValidateInput, ViewChecked> ViewValidate => new("view", "validate", "Checks a dashboard or report document you wrote, without saving it, against the semantic models you may read",
        EffectClass.OfflineOnly, (caller, input, _) => Task.FromResult(Checked(DraftsOf(caller).Validate(input.Kind, input.Document))));

    public Operation<ViewDraftInput, ViewChecked> DashboardDraft => Draft("dashboard");

    public Operation<ViewDraftInput, ViewChecked> ReportDraft => Draft("report");

    public Operation<LayoutAddInput, ViewChecked> LayoutAdd => new("layout", "add", "Adds a layout to a dashboard or report of yours (a print layout for a dashboard, a phone canvas for a report); it is never the default",
        EffectClass.RepoFilesOnly, (caller, input, _) => Task.FromResult(Checked(DraftsOf(caller).AddLayout(input.Kind, input.Name, input.Layout, true))))
    {
        // a person's own documents: a viewer drafts them, as on the views module's screens
        Needs = [Need.OnServer(OperationRoles.Viewer)],
        TargetInput = ["name"],
    };

    public Operation<ViewPinInput, ViewChecked> ViewPin => new("view", "pin", "Pins one widget to a dashboard of yours, placed in the default layout below what is there",
        EffectClass.RepoFilesOnly, (caller, input, _) => Task.FromResult(Checked(DraftsOf(caller).Pin(input.Dashboard, input.WidgetId, input.Widget, true))))
    {
        Needs = [Need.OnServer(OperationRoles.Viewer)],
        TargetInput = ["dashboard"],
    };

    /// <summary>Every operation of the Gateway, in the order of its golden list.</summary>
    public IReadOnlyList<Operation> All =>
    [
        SemanticModelListing, SemanticModelDescribe, SemanticModelQuery, SemanticModelExplain, SemanticModelMembers,
        ViewListing, ViewValidate, DashboardDraft, ReportDraft, LayoutAdd, ViewPin,
        EntityModelListing, EntityModelDescribe, EntityRowListing, EntityRowShow, EntityRowHistory, EntityRowWrite,
        EntityDraftListing, EntityDraftShow, EntityDraftDiscard, EntityDraftSubmit,
        ChangeRequestListing, ChangeRequestShow,
    ];

    /// <summary>
    /// Whether a draft would be refused, checked without saving it: the sentence that refuses it, or null. The <c>mcp</c> module asks before it puts a draft to a person, so nobody is asked to approve
    /// one that could never be saved; other operations have no such check and give null.
    /// </summary>
    public string? Precheck(Operation operation, OperationCaller caller, JsonObject input)
    {
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentNullException.ThrowIfNull(input);
        Func<UserViewDraftService, DraftResult>? check = operation.Name switch
        {
            "dashboard draft" or "report draft" => s => s.Draft(operation.Noun, Argument(input, "name"), Document(input, "document"), false),
            "layout add" => s => s.AddLayout(Argument(input, "kind"), Argument(input, "name"), Document(input, "layout"), false),
            "view pin" => s => s.Pin(Argument(input, "dashboard"), Argument(input, "widget_id"), Document(input, "widget"), false),
            _ => null,
        };
        if (check is null) return null;
        try
        {
            var result = check(DraftsOf(caller));
            return result.Ok ? null : result.Message;
        }
        catch (OperationFailedException ex) { return ex.Message; }
    }

    private Operation<ViewDraftInput, ViewChecked> Draft(string kind) => new(kind, "draft",
        $"Saves a {kind} you wrote as a draft of your own (a {kind}/1 document as data); check it with view validate first", EffectClass.RepoFilesOnly,
        (caller, input, _) => Task.FromResult(Checked(DraftsOf(caller).Draft(kind, input.Name, input.Document, true))))
    {
        // a person's own documents: a viewer drafts them, as on the views module's screens
        Needs = [Need.OnServer(OperationRoles.Viewer)],
        TargetInput = ["name"],
    };

    // a model is the caller's when every data source it reads is one of the data sources their home groups reach (what a query would be refused for otherwise)
    private static bool MayRead(GatewayCaller caller, SemanticModel model) => model.Sources.Values.All(caller.Principal.CanUse);

    private GatewayCaller ServingOf(OperationCaller caller) =>
        callers.Serving(caller) ?? throw new OperationFailedException("Data is for the people and service accounts of the identity home.");

    private StoreCaller StoreOf(OperationCaller caller) =>
        callers.Store(caller) ?? throw new OperationFailedException("Master data is for the people and service accounts of the identity home.");

    private GatewayCaller MustRead(OperationCaller caller, string name)
    {
        var reader = ServingOf(caller);
        if (semantic.Find(SemanticModels.SourcePrefix + name) is not { } model)
            throw new OperationFailedException($"There is no semantic model '{name}' on this server.") { Reason = OperationFailures.NotFound };
        if (!MayRead(reader, model)) throw new OperationFailedException($"Not authorized for the semantic model '{name}': its data sources are not ones your home groups reach.");
        return reader;
    }

    /// <summary>The caller's drafts: the models they may read are the ones a draft may name, so a model that is not theirs is "not bound", as it would be at publish.</summary>
    private UserViewDraftService DraftsOf(OperationCaller caller)
    {
        var reader = callers.Serving(caller) ?? throw new OperationFailedException("Documents are for the people and service accounts of the identity home.");
        var catalogs = semantic.All.Where(m => MayRead(reader, m))
            .ToDictionary(m => m.Name, m => new ModelCatalog(m.Name, m.Version ?? 0, m.Catalog).Binding, StringComparer.Ordinal);
        var name = reader.Name ?? caller.Person;
        return new UserViewDraftService(userViews, reader.Id, name, $"{name} (agent)", new DraftOptions(AllowSql: false, Catalogs: catalogs));
    }

    /// <summary>What the engine left out is a document of its own; the output keeps it as text, so the output's schema stays closed.</summary>
    private static JsonObject Remaining(JsonObject answer)
    {
        if (answer["remaining"] is { } remaining) answer["remaining"] = remaining.ToJsonString();
        return answer;
    }

    /// <summary>A row's key as the store's query takes it: <c>key.&lt;attribute&gt;</c> and the value as text.</summary>
    private static Dictionary<string, string> KeyQuery(JsonObject key)
    {
        if (key.Count == 0) throw new OperationFailedException("The key is needed: each attribute of the entity's key and its value.");
        return key.ToDictionary(p => "key." + p.Key, p => p.Value is JsonValue value && value.TryGetValue<string>(out var text) ? text : p.Value?.ToJsonString() ?? "", StringComparer.Ordinal);
    }

    private static ViewChecked Checked(DraftResult result) => result.Ok ? new ViewChecked(true, result.Message) : throw new OperationFailedException(result.Message);

    /// <summary>A refusal of the serving services as the operation's failure, in their words.</summary>
    private static async Task<JsonObject> Serve(Func<Task<JsonObject>> call)
    {
        try { return await call().ConfigureAwait(false); }
        catch (ServingNotFoundException ex) { throw new OperationFailedException(ex.Message, ex) { Reason = OperationFailures.NotFound }; }
        catch (ServingException ex) { throw new OperationFailedException(ex.Message, ex); }
    }

    /// <summary>The store's answer as the output, or its refusal as the operation's failure, in its words.</summary>
    private static JsonObject Body(StoreAnswer answer)
    {
        if (answer.Status is >= 200 and < 300 && answer.Body is JsonObject body) return body;
        throw new OperationFailedException(answer.Body is JsonObject o && o["error"] is { } e ? e.ToString() : $"The answer was {answer.Status}.")
        {
            Reason = answer.Status switch { 404 => OperationFailures.NotFound, 409 => OperationFailures.Conflict, _ => null },
        };
    }

    private static T Read<T>(StoreAnswer answer) where T : class =>
        Body(answer).Deserialize<T>(OperationJson.Options) ?? throw new InvalidOperationException($"The store's answer read as no {typeof(T).Name}.");

    private static string? Text(JsonObject node, string name) => node[name] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static string Argument(JsonObject input, string name) =>
        Text(input, name) is { Length: > 0 } text ? text : throw new OperationFailedException($"The argument '{name}' is needed.");

    private static JsonObject Document(JsonObject input, string name) =>
        input[name] as JsonObject ?? throw new OperationFailedException($"The argument '{name}' is needed, as a JSON object.");
}

/// <summary>
/// Adds <c>can_decide</c> to the answer of <c>change-request list</c>: whether the person the call is made as may approve or reject the model's change requests, from the roles they hold on this
/// server and who the model lets decide (<c>decision_needs</c>). It runs after the handler, so the handler checks no role; the role check is the one the store's own list of change requests makes.
/// Every other operation's output passes unchanged.
/// Design: docs/serving-layer.md#the-mcp-module
/// </summary>
public sealed class ChangeRequestDecisionStage : IOperationResultStage
{
    public static readonly ChangeRequestDecisionStage Instance = new();

    public ValueTask<JsonObject> ShapeAsync(Operation operation, OperationCaller caller, JsonObject output, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentNullException.ThrowIfNull(output);
        if (operation.Name != "change-request list") return ValueTask.FromResult(output);
        var role = output["decision_needs"] is JsonValue value && value.TryGetValue<string>(out var needs) ? needs switch
        {
            GroupStoreApi.AdministratorDecides => OperationRoles.Admin,
            GroupStoreApi.AuthorDecides => OperationRoles.Author,
            _ => null,
        } : null;
        // an answer that does not say who decides is left as it is, rather than guessed
        if (role is not null) output["can_decide"] = OperationRoles.Satisfies(OperationRoles.Held(caller, null, null, null), role);
        return ValueTask.FromResult(output);
    }
}
