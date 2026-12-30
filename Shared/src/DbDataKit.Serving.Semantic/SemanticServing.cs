using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using DbDataKit.Access;
using DbDataKit.Semantic;
using DbDataKit.Semantic.Abstractions;
using DbDataKit.Semantic.Sql;

namespace DbDataKit.Serving.Semantic;

/// <summary>Adds the semantic module to a host's core services.</summary>
public static class SemanticServingExtensions
{
    /// <summary>The same services, with semantic requests answered by the engine and the models described in the catalog; every other request and source goes to <paramref name="inner"/> unchanged.</summary>
    public static IServingServices WithSemantic(this IServingServices inner, SemanticModels models) => new SemanticServices(inner, models);
}

internal sealed class SemanticServices(IServingServices inner, SemanticModels models) : IServingServices
{
    public IServingIdentity Identity => inner.Identity;

    public IServingSessions Sessions => inner.Sessions;

    public IServingQueries Queries { get; } = new SemanticQueries(inner.Queries, inner.Catalog, models);

    public IServingCatalog Catalog { get; } = new SemanticCatalog(inner.Catalog, models);

    public IServingEntities? Entities => inner.Entities;

    public IServingUpdates? Updates => inner.Updates;
}

/// <summary>Runs a semantic request: validate and plan in the engine, send each scan to the host as the caller, combine, answer with an Arrow table.</summary>
internal sealed class SemanticQueries(IServingQueries inner, IServingCatalog catalog, SemanticModels models) : IServingQueries
{
    public async Task<IServingAnswer> RunAsync(ServingContext context, ServingRequest request, CancellationToken cancellationToken = default)
    {
        var (model, text, isSql) = request switch
        {
            ServingRequest.Sql s when SemanticModels.IsModelSource(s.Source) => (Model(s.Source), s.Text, !s.Text.TrimStart().StartsWith('{')),
            ServingRequest.Semantic j => (Model(j.Source), j.Json, false),
            ServingRequest.SemanticSql q => (Model(q.Source), q.Text, true),
            _ => (null, "", false),
        };
        if (model is null) return await inner.RunAsync(context, request, cancellationToken).ConfigureAwait(false);
        // what this caller sees of the model (plan 22a GP13): the catalog without the columns they must not see, the others masked
        var (seen, view) = SemanticColumnAccess.For(model, context.Caller);
        model = seen;
        if (models.Runs is not { } runs) return await RunModelAsync(context, request, model, view, text, isSql, null, cancellationToken).ConfigureAwait(false);

        // a record of every statement on a model (SL23): written when it ends, however it ends; a record that cannot be written never fails the statement
        var note = new RunNote();
        var started = DateTimeOffset.UtcNow;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        void Write(string status, string? code, string? message, IServingAnswer? answer)
        {
            if (note.Kind == "describe") return;   // a read of the catalog, not a statement over data
            try
            {
                var meta = answer?.Schema.Metadata;
                string? Meta(string key) => meta is not null && meta.TryGetValue(SemanticAnswer.MetadataPrefix + key, out var v) ? v : null;
                runs.Record(new SemanticRun(SemanticCallers.KeyOf(context.Caller), model.Name, model.Version, note.Kind ?? "refused", text, note.Document, Meta("request_hash"), note.Kind == "members" ? status : Meta("status") ?? status, code ?? Meta("reason_code"), message,
                    Meta("warnings"), note.Plan, started, clock.ElapsedMilliseconds, answer is SemanticAnswer sa ? sa.RowCount : answer is ExplainAnswer ea ? ea.Rows : 0));
            }
            catch (Exception e) when (e is not OperationCanceledException) { /* the statement's own outcome stands */ }
        }
        try
        {
            var answer = await RunModelAsync(context, request, model, view, text, isSql, note, cancellationToken).ConfigureAwait(false);
            Write("complete", null, null, answer);
            return answer;
        }
        catch (OperationCanceledException) { Write("cancelled", null, null, null); throw; }
        catch (ServingLimitException e) { Write("limit", e.Limit, e.Message, null); throw; }
        catch (ServingInvalidException e) { Write("refused", e.Code, e.Message, null); throw; }
        catch (ServingException e) { Write("failed", null, e.Message, null); throw; }
    }

    /// <summary>What the statement turned into on its way, for its record.</summary>
    private sealed class RunNote
    {
        public string? Kind { get; set; }
        public JsonObject? Document { get; set; }
        public string? Plan { get; set; }
    }

    /// <summary>
    /// The catalog a request of this caller runs on (plan 22a GP11, GP13): the caller's column view of the model (<paramref name="model"/> is already the rewritten one: hidden columns gone, null and mask read through a derived column), else a copy of it that filters every read of a rules-bound table by the caller's row rules. The filter reads the table's real columns (the derived table keeps them), so a rule on a column that is hidden or masked for the caller still filters on the raw value. A model with rules on a host that cannot resolve them is
    /// refused: rules are never ignored (D2).
    /// </summary>
    private Catalog CatalogFor(ServingContext context, SemanticModel model)
    {
        if (model.Catalog.Access is not { Row.Count: > 0 }) return model.Catalog;
        if (models.Access is not { } access) throw new ServingDeniedException($"Model '{model.Name}' has access rules and this server cannot apply them, so it is not served.");
        return model.Catalog.Restricted(access.PlanFor(context, model));
    }

    private Task<IServingAnswer> RunModelAsync(ServingContext context, ServingRequest request, SemanticModel model, CatalogColumnView view, string text, bool isSql, RunNote? note, CancellationToken cancellationToken)
    {
        var explaining = false;
        if (isSql && text.TrimStart().StartsWith("EXPLAIN ", StringComparison.OrdinalIgnoreCase)) { explaining = true; text = text.TrimStart()[8..]; }
        var document = isSql ? TranslateOrCall(text, model, BoundParameters(request, text), UserFinder(context, model)) : Parse(text);
        if (!isSql && document["kind"]?.GetValue<string>() == "explain" && document["query"] is JsonObject explained)
        {
            // {"kind":"explain","query":{...}} is the same request as a query, planned and not run
            explaining = true;
            document = new JsonObject { ["kind"] = "query", ["query"] = explained.DeepClone() };
            foreach (var (key, value) in (JsonObject)Parse(text)) if (key is not ("kind" or "query")) document[key] = value?.DeepClone();
        }
        if (note is not null)
        {
            note.Kind = explaining ? "explain" : document["kind"]?.GetValue<string>();
            note.Document = document.DeepClone() as JsonObject;
        }
        SemanticColumnAccess.RefuseProbing(document, view);
        if (document["kind"]?.GetValue<string>() == "members") return MembersAsync(context, model, view, document, text, cancellationToken);
        if (document["kind"]?.GetValue<string>() == "describe") return DescribeAsync(context, model, text, cancellationToken);
        if (document["kind"]?.GetValue<string>() != "query") throw new ServingInvalidException("This server answers semantic queries ('kind': 'query'); registrations and the other request kinds are not served yet.");
        var limit = request.Asked?.MaxRows;
        var provenance = new ServingProvenance(isSql ? text : Canonical(document, model.Name, text), VersionOf(model), context.Channel, SemanticModels.SourcePrefix + model.Name);

        if (explaining) return Task.Run<IServingAnswer>(() =>
        {
            var scans = new List<ExplainedScan>();
            var engine = new QisEngine(CatalogFor(context, model), new ServingSourceExecutor(inner, catalog, context, model, models, cancellationToken, scans), new Validator(model.Catalog), models.Level, rowCap: 1);
            Result result;
            try { result = engine.Run(document); }
            catch (RowAccessRefusedException refused) { throw new ServingDeniedException(refused.Message, refused); }
            if (result.Status == "failed") throw new ServingInvalidException(Describe(result)) { Code = result.Errors?.FirstOrDefault()?.Code };
            if (note is not null) note.Plan = string.Join("\n", scans.Select(x => $"{x.Source} ({x.Engine}): {x.Text}"));
            return new ExplainAnswer(scans, provenance);
        }, cancellationToken);

        // The engine blocks on the host while it runs the scans, so it runs on a thread of its own
        return Task.Run<IServingAnswer>(() =>
        {
            var engine = new QisEngine(CatalogFor(context, model), new ServingSourceExecutor(inner, catalog, context, model, models, cancellationToken), new Validator(model.Catalog), models.Level, rowCap: (int)Math.Min(limit ?? 1_000_000, 1_000_000));
            Result result;
            try { result = engine.Run(document); }
            catch (SandboxLimitException stopped) { throw new ServingLimitException(stopped.Message, stopped.Limit, stopped); }
            catch (RowAccessRefusedException refused) { throw new ServingDeniedException(refused.Message, refused); }
            if (result.Status == "failed") throw new ServingInvalidException(Describe(result)) { Code = result.Errors?.FirstOrDefault()?.Code };
            return new SemanticAnswer(result, provenance, HashMasking.Of(view, models, model.Name));
        }, cancellationToken);
    }

    /// <summary>
    /// A statement on a model is prepared by reading it: the text must translate or parse, and what it leaves to be bound is reported as the parameter schema (a name, the attribute it is for, a type, whether it takes a list).
    /// Nothing is sent to a source. A client binds the values by those names (or positionally for a <c>?</c> marker) and executes.
    /// </summary>
    /// <summary>
    /// <c>{"kind": "members", "attribute": "customers.region", "search": "ea", "limit": 50}</c>: the distinct values of an attribute to choose a parameter's value from, one column <c>member</c>. They are read through the host as the caller, so the caller sees
    /// only what their access reaches; a catalog that lists its members (<c>members</c>) answers without a read.
    /// </summary>
    private Task<IServingAnswer> MembersAsync(ServingContext context, SemanticModel model, CatalogColumnView view, JsonObject request, string text, CancellationToken cancellationToken)
    {
        var attribute = request["attribute"]?.GetValue<string>() ?? throw new ServingInvalidException("A members request names an attribute: {\"kind\": \"members\", \"attribute\": \"customers.region\"}.");
        var search = request["search"]?.GetValue<string>();
        int? limit = request["limit"] is JsonValue v && v.TryGetValue<int>(out var n) ? n : null;
        var provenance = new ServingProvenance(text, VersionOf(model), context.Channel, SemanticModels.SourcePrefix + model.Name);
        return Task.Run<IServingAnswer>(() =>
        {
            var engine = new QisEngine(CatalogFor(context, model), new ServingSourceExecutor(inner, catalog, context, model, models, cancellationToken), new Validator(model.Catalog), models.Level);
            (List<string> members, bool truncated, List<DbDataKit.Semantic.Abstractions.QisError>? errors) result;
            try { result = engine.Members(attribute, search, limit); }
            catch (SandboxLimitException stopped) { throw new ServingLimitException(stopped.Message, stopped.Limit, stopped); }
            catch (RowAccessRefusedException refused) { throw new ServingDeniedException(refused.Message, refused); }
            if (result.errors is { Count: > 0 } failed) throw new ServingInvalidException(string.Join("; ", failed.Select(e => $"{e.Code}: {e.Message}"))) { Code = failed[0].Code };
            var shown = HashMasking.Of(view, models, model.Name) is { } masking && masking.Covers(attribute) ? result.members.Select(m => masking.Apply(attribute, m)).ToList() : result.members;
            return new MembersAnswer(shown, result.truncated, provenance);
        }, cancellationToken);
    }

    /// <summary><c>{"kind": "describe"}</c>: the model's objects as a table (<see cref="DescribeAnswer"/>), the same the source's description lists, under the caller's own view of the catalog.</summary>
    private async Task<IServingAnswer> DescribeAsync(ServingContext context, SemanticModel model, string text, CancellationToken cancellationToken)
    {
        var objects = new List<ServingObject>();
        await foreach (var o in new SemanticCatalog(catalog, models).DescribeAsync(context, [], source: SemanticModels.SourcePrefix + model.Name, cancellationToken: cancellationToken).ConfigureAwait(false)) objects.Add(o);
        return new DescribeAnswer(objects, new ServingProvenance(text, VersionOf(model), context.Channel, SemanticModels.SourcePrefix + model.Name));
    }

    public Task<ServingStatementInfo> PrepareAsync(ServingContext context, ServingRequest.Sql statement, CancellationToken cancellationToken = default)
    {
        if (!SemanticModels.IsModelSource(statement.Source)) return inner.PrepareAsync(context, statement, cancellationToken);
        var model = SemanticColumnAccess.For(Model(statement.Source), context.Caller).Model;
        var text = statement.Text.TrimStart();
        var isSql = !text.StartsWith('{');
        if (isSql && text.StartsWith("EXPLAIN ", StringComparison.OrdinalIgnoreCase)) text = text[8..];
        if (isSql && SemanticSqlTranslator.TranslateCall(text, model.Catalog, null, describing: true, userQueries: UserFinder(context, model)) is (true, _, var called))
        {
            // a saved query called with markers: what it will be asked for is each marker, with what the saved query says of the parameter it fills
            if (!called.Ok) throw new ServingInvalidException(string.Join("; ", called.Errors.Select(e => $"{e.Code}: {e.Message}"))) { Code = called.Errors[0].Code };
            var fills = called.Request!["parameters"] as JsonObject ?? new JsonObject();
            var definitions = called.Request["parameter_definitions"] as JsonObject ?? new JsonObject();
            var asked = fills.Where(p => p.Value is JsonObject { Count: 1 } m && m["param"] is not null).Select(p =>
            {
                var d = definitions[p.Key] as JsonObject;
                return new ServingParameterInfo(((JsonObject)p.Value!)["param"]!.GetValue<string>(), d?["for"]?.GetValue<string>(), d?["type"]?.GetValue<string>(), d?["many"]?.GetValue<bool>() ?? false);
            }).ToList();
            return Task.FromResult(new ServingStatementInfo(asked.Count, asked));
        }
        var document = isSql ? Translate(text, model, null) : Parse(text);
        if (document["kind"]?.GetValue<string>() == "explain" && document["query"] is JsonObject query) document = new JsonObject { ["kind"] = "query", ["query"] = query.DeepClone(), ["parameter_definitions"] = document["parameter_definitions"]?.DeepClone() };
        var shapes = QueryParameters.Describe(document, model.Catalog);
        return Task.FromResult(new ServingStatementInfo(shapes.Count, [.. shapes.Select(s => new ServingParameterInfo(s.Name, s.For, s.Type, s.Many))]));
    }

    /// <summary>The query as semantic SQL when it can be written so, otherwise the request as it came.</summary>
    private static string Canonical(JsonObject document, string model, string original)
    {
        try { return SemanticSqlRenderer.Render(document, model); }
        catch (Exception e) when (e is not OperationCanceledException) { return original; }
    }

    /// <summary>The published version the request is pinned to (plan 20 O19): the model object was found once, when the request began, and everything the request does reads it, so a publish that lands while it runs changes the next request only.</summary>
    private static string? VersionOf(SemanticModel model) => model.Version?.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private SemanticModel Model(string source) => models.Find(source) ?? throw new ServingNotFoundException($"There is no semantic model '{source}'.");

    private static JsonObject Parse(string json)
    {
        try { return JsonNode.Parse(json) as JsonObject ?? throw new ServingInvalidException("A semantic request is a JSON object."); }
        catch (System.Text.Json.JsonException e) { throw new ServingInvalidException($"The semantic request is not valid JSON: {e.Message}", e); }
    }

    /// <summary>The values bound with a statement (a prepared statement's parameters), as the request's <c>parameters</c>: by name, or "1", "2", ... for the unnamed ones in order.</summary>
    private static JsonObject? BoundParameters(ServingRequest request, string text)
    {
        var bound = request switch { ServingRequest.Sql s => s.Parameters, ServingRequest.SemanticSql q => q.Parameters, _ => null };
        if (bound is not { Count: > 0 }) return null;
        var markers = Markers(text);
        var result = new JsonObject();
        for (int i = 0; i < bound.Count; i++)
        {
            var parameter = bound[i];
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            result[NameOf(parameter, i, markers)] = parameter.Type switch
            {
                "list" => JsonNode.Parse(parameter.Text ?? "[]"),
                "null" => null,
                "bool" => JsonValue.Create(string.Equals(parameter.Text, "true", StringComparison.OrdinalIgnoreCase)),
                "int64" => JsonValue.Create(long.Parse(parameter.Text ?? "0", inv)),
                "double" => JsonValue.Create(double.Parse(parameter.Text ?? "0", inv)),
                "decimal" => JsonValue.Create(decimal.Parse(parameter.Text ?? "0", inv)),
                _ => JsonValue.Create(parameter.Text),
            };
        }
        return result;
    }

    /// <summary>The marker a bound value is for: its own name when the statement has a marker of that name, else the position a client's default name stands for (<c>p0</c>, <c>parameter_0</c>: the first marker), else its place in the list.</summary>
    private static string NameOf(ServingParameter parameter, int index, HashSet<string> markers)
    {
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        if (parameter.Name is { } name)
        {
            if (markers.Contains(name)) return name;
            var digits = name.StartsWith("parameter_", StringComparison.Ordinal) ? name[10..] : name.StartsWith('p') ? name[1..] : "";
            if (int.TryParse(digits, System.Globalization.NumberStyles.None, inv, out var position) && markers.Contains((position + 1).ToString(inv))) return (position + 1).ToString(inv);
            return name;
        }
        return (index + 1).ToString(inv);
    }

    private static HashSet<string> Markers(string text)
    {
        try
        {
            var translation = SemanticSqlTranslator.Translate(text);
            if (translation.Request is null) return [];
            return [.. QueryParameters.Describe(translation.Request, null).Select(s => s.Name)];
        }
        catch (Exception e) when (e is not OperationCanceledException) { return []; }
    }

    /// <summary>The text as a call of a saved query of the model when it is one (J26), else as semantic SQL.</summary>
    private Func<string, SavedQueryDef?>? UserFinder(ServingContext context, SemanticModel model) =>
        models.UserQueries is { } kept ? name => kept.Find(context.Caller, model.Name, name) : null;

    private static JsonObject TranslateOrCall(string sql, SemanticModel model, JsonObject? parameters, Func<string, SavedQueryDef?>? userQueries)
    {
        var (isCall, _, call) = SemanticSqlTranslator.TranslateCall(sql, model.Catalog, parameters, userQueries: userQueries);
        if (!isCall) return Translate(sql, model, parameters);
        return call.Ok ? call.Request! : throw new ServingInvalidException(string.Join("; ", call.Errors.Select(e => $"{e.Code}: {e.Message}"))) { Code = call.Errors[0].Code };
    }

    private static JsonObject Translate(string sql, SemanticModel model, JsonObject? parameters)
    {
        var translation = SemanticSqlTranslator.Translate(sql, model.Name, parameters);
        return translation.Ok ? translation.Request! : throw new ServingInvalidException(string.Join("; ", translation.Errors.Select(e => $"{e.Code}: {e.Message}"))) { Code = translation.Errors[0].Code };
    }

    private static string Describe(Result result) =>
        string.Join("; ", (result.Errors ?? []).Select(e => $"{e.Code} at {e.Path}: {e.Message}").DefaultIfEmpty($"The request failed ({result.ReasonCode ?? "no reason given"})."));
}

/// <summary>Lists a model's dimensions, attributes, measures and hierarchies under its source name; every other source is the host's.</summary>
internal sealed class SemanticCatalog(IServingCatalog inner, SemanticModels models) : IServingCatalog
{
    public Task<ServingSourceFacts> FactsAsync(ServingContext context, string source, CancellationToken cancellationToken = default) =>
        SemanticModels.IsModelSource(source)
            ? Task.FromResult(models.Find(source) is null ? throw new ServingNotFoundException($"There is no semantic model '{source}'.") : new ServingSourceFacts("DbDataKit semantic model", null, ReadOnly: true))
            : inner.FactsAsync(context, source, cancellationToken);

    public async IAsyncEnumerable<ServingObject> DescribeAsync(ServingContext context, IReadOnlyList<string> under, bool withColumns = false, bool withPrimaryKeys = false, string source = "",
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        if (!SemanticModels.IsModelSource(source))
        {
            await foreach (var item in inner.DescribeAsync(context, under, withColumns, withPrimaryKeys, source, cancellationToken).ConfigureAwait(false)) yield return item;
            yield break;
        }

        var found = models.Find(source) ?? throw new ServingNotFoundException($"There is no semantic model '{source}'.");
        var (model, view) = SemanticColumnAccess.For(found, context.Caller);
        var doc = model.Catalog.Doc;
        var name = model.Name;
        yield return new ServingObject(ServingObjectKind.Model, [name]);
        // the saved queries (J26): each is selected as SELECT * FROM <name>(arguments); the properties say how it is called
        foreach (var (queryName, saved) in doc.Queries)
        {
            var properties = new Dictionary<string, string> { ["saved_query"] = "true", ["call"] = $"SELECT * FROM {queryName}({string.Join(", ", saved.Parameters.Select(p => p.Key))})" };
            if (saved.Parameters.Count > 0) properties["parameters"] = saved.Parameters.ToJsonString();
            if (OutputColumns(model.Catalog, saved, name) is { } columns) properties["columns"] = columns;
            yield return new ServingObject(ServingObjectKind.View, [name, queryName], saved.Description, Properties: properties);
        }
        // and the ones this caller keeps or has been given (J27), with who owns each; the model's own names win
        foreach (var kept in models.UserQueries?.List(context.Caller, name) ?? [])
        {
            if (doc.Queries.ContainsKey(kept.Name)) continue;
            var properties = new Dictionary<string, string> { ["saved_query"] = "true", ["owner"] = kept.Owner, ["call"] = $"SELECT * FROM {kept.Name}({string.Join(", ", kept.Query.Parameters.Select(p => p.Key))})" };
            if (kept.Query.Parameters.Count > 0) properties["parameters"] = kept.Query.Parameters.ToJsonString();
            if (OutputColumns(model.Catalog, kept.Query, name) is { } keptColumns) properties["columns"] = keptColumns;
            yield return new ServingObject(ServingObjectKind.View, [name, kept.Name], kept.Query.Description, Properties: properties);
        }
        foreach (var (dimension, def) in doc.Dimensions)
        {
            yield return new ServingObject(ServingObjectKind.Dimension, [name, dimension], def.Label);
            foreach (var (key, attribute) in doc.Attributes.Where(a => a.Key.StartsWith(dimension + ".", StringComparison.Ordinal)))
            {
                var properties = new Dictionary<string, string> { ["type"] = attribute.Type };
                if (view.Treated.TryGetValue(key, out var treatment)) properties["access"] = treatment.ToString();   // masked or null for this caller: described, with its type, and answered as such
                yield return new ServingObject(ServingObjectKind.Column, [name, dimension, key[(dimension.Length + 1)..]], Properties: properties);
            }
        }
        foreach (var (measure, def) in doc.Measures.Where(m => m.Value.Base is null && m.Value.Shift is null && m.Value.Window is null && m.Value.Index is null))
        {
            var properties = new Dictionary<string, string> { ["type"] = def.Type };
            if (def.Format is not null) properties["format"] = def.Format.ToJsonString();
            yield return new ServingObject(ServingObjectKind.Measure, [name, measure], Properties: properties);
        }
        foreach (var (hierarchy, def) in doc.Hierarchies)
        {
            yield return new ServingObject(ServingObjectKind.Hierarchy, [name, hierarchy]);
            foreach (var level in def.Levels) yield return new ServingObject(ServingObjectKind.Level, [name, hierarchy, level]);
        }
    }

    /// <summary>
    /// The columns a saved query answers and their logical types (plan 14a SL08), read from its request without running it: the attributes, then the measures, under the names the answer gives them
    /// (<see cref="Catalog.ColName"/>), as a JSON array of <c>{name, type}</c>. An entry the catalog does not name (an override, an ad hoc aggregate) is listed with the type <c>number</c> under its alias when it has one and left out
    /// when it has none. Null when the text of the query does not translate: <c>describe</c> never fails for it.
    /// </summary>
    private static string? OutputColumns(Catalog catalog, SavedQueryDef saved, string model)
    {
        JsonObject? request = saved.Request;
        if (request is null && saved.Sql is { } sql)
        {
            var translation = SemanticSqlTranslator.Translate(sql, model);
            if (!translation.Ok) return null;
            request = translation.Request;
        }
        if (request is null) return null;
        // a request is the query itself, or the document that wraps it (spec_version, kind, query)
        request = request["query"] as JsonObject ?? request;

        var columns = new JsonArray();
        foreach (var key in new[] { "attributes", "measures" })
            foreach (var entry in request[key] as JsonArray ?? new JsonArray())
            {
                if (entry is JsonValue v && v.TryGetValue<string>(out var member))
                {
                    if (catalog.Exists(member)) columns.Add(new JsonObject { ["name"] = Catalog.ColName(member), ["type"] = catalog.TypeOf(member) });
                }
                else if (entry is JsonObject o && (o["as"] ?? o["alias"] ?? o["name"]) is JsonValue named && named.TryGetValue<string>(out var alias) && alias.Length > 0)
                    columns.Add(new JsonObject { ["name"] = alias, ["type"] = "number" });
            }
        return columns.ToJsonString();
    }
}
