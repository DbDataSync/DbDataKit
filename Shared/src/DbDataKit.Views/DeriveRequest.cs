using System.Text.Json.Nodes;
using DbDataKit.Config.Yaml;

namespace DbDataKit.Views;

/// <summary>What the catalog says a name is: a measure, an attribute (a dimension's attribute, a calendar level, a datetime bucket), or nothing it knows.</summary>
public enum CatalogRole { Unknown, Measure, Attribute }

/// <summary>
/// The roles of a semantic model's members (plan 32 section 2, DBR03): the only thing <see cref="DeriveRequest"/> needs from the catalog. It is built from a loaded catalog (the host, the console's
/// copy of the Gateway's <c>GET /api/v1/semantic-models/{name}</c>, Build's <c>project compile</c>) or from two lists, so the function stays pure and the editor's TypeScript twin can use the same data.
/// </summary>
public sealed class CatalogRoles
{
    private readonly Func<string, CatalogRole> of;

    public CatalogRoles(string model, Func<string, CatalogRole> of) { Model = model; this.of = of; }

    public CatalogRoles(string model, IEnumerable<string> measures, IEnumerable<string> attributes)
    {
        Model = model;
        var m = measures.ToHashSet(StringComparer.Ordinal);
        var a = attributes.ToHashSet(StringComparer.Ordinal);
        of = name => m.Contains(name) ? CatalogRole.Measure : a.Contains(name) ? CatalogRole.Attribute : CatalogRole.Unknown;
    }

    /// <summary>The model's name (the <c>model</c> of a widget's query).</summary>
    public string Model { get; }

    public CatalogRole Of(string name) => of(name);

    /// <summary>Reads <c>{"model": "...", "measures": [...], "attributes": [...]}</c>, the form of the shared goldens.</summary>
    public static CatalogRoles FromJson(JsonNode node) =>
        new(node["model"]?.GetValue<string>() ?? "", Names(node["measures"]), Names(node["attributes"]));

    private static IEnumerable<string> Names(JsonNode? list) => list is JsonArray a ? a.Select(n => n!.GetValue<string>()) : [];
}

/// <summary>A document parameter that supplies a request's <c>{"param": name}</c> marker: the request's name, and the document's (they differ when the query's <c>params</c> maps one to the other).</summary>
public sealed record ParameterBinding(string RequestParameter, string DocumentParameter);

/// <summary>
/// The result of <see cref="DeriveRequest.Derive"/>: the semantic request (the envelope of <c>docs/semantic/query.md</c>) or null with the diagnostics, the parameters it leaves to be bound, and for each
/// entry of the request's <c>measures</c> and <c>attributes</c> the path in the document of the encoded field that asked for it (so a refusal of the engine lands on the field, <see cref="DocumentPath"/>).
/// </summary>
public sealed class DerivedRequest(JsonObject? request, IReadOnlyList<ParameterBinding> bindings, IReadOnlyDictionary<string, string> origins, string widgetPath, IReadOnlyList<ConfigDiagnostic> diagnostics)
{
    public JsonObject? Request { get; } = request;
    public IReadOnlyList<ParameterBinding> Bindings { get; } = bindings;
    public IReadOnlyList<ConfigDiagnostic> Diagnostics { get; } = diagnostics;
    public bool Ok => Request is not null && !Diagnostics.HasErrors();

    /// <summary>
    /// Where in the document a place of the request comes from: <c>$.query.measures[1]</c> is the encoded field that asked for it (<c>widgets.by_region.encodings.y</c>), <c>$.query.filters[0]</c> is
    /// <c>widgets.by_region.query.filters[0]</c>, and so on; a place nothing in the document wrote (the default limit) is the widget's query.
    /// </summary>
    public string DocumentPath(string requestPath)
    {
        var key = RequestPath.Normalise(requestPath)[2..];
        // the longest place the document wrote: `query.filters[0].operator` is a place inside the filter at `query.filters[0]`
        for (var k = key; k.Length > 0;)
        {
            if (origins.TryGetValue(k, out var found)) return found + key[k.Length..];
            var cut = Math.Max(k.LastIndexOf('.'), k.LastIndexOf('['));
            k = cut < 0 ? "" : k[..cut];
        }
        return key.StartsWith("query", StringComparison.Ordinal) ? widgetPath + "." + key : $"{widgetPath}.query";
    }
}

/// <summary>The engine names a place of a request two ways: <c>$.query.filters[0].attribute</c> (its own checks) and <c>$/query/filters/0</c> (the JSON Schema's); both become the first.</summary>
internal static class RequestPath
{
    public static string Normalise(string path)
    {
        if (!path.StartsWith("$/", StringComparison.Ordinal)) return path.StartsWith("$.", StringComparison.Ordinal) || path == "$" ? path : "$." + path;
        var result = "$";
        foreach (var segment in path[2..].Split('/', StringSplitOptions.RemoveEmptyEntries))
            result += int.TryParse(segment, out var index) ? $"[{index}]" : "." + segment;
        return result;
    }
}

/// <summary>
/// <c>DeriveRequest</c> (plan 32 section 2.3, DBR03): a widget's encodings, with the catalog's roles, become the semantic request they need. Pure: nothing is read or run, so what is drawn and what is
/// asked cannot drift, and the TypeScript twin in <c>@dbdatakit/visuals</c> (the editor's field wells) passes the same goldens (<c>conformance/views/derive</c>).
/// <para>
/// The rules: a measure well (a metric's <c>value</c> and <c>compare</c>, a matrix's <c>values</c>) asks for measures; a matrix's <c>rows</c> and <c>columns</c> for attributes; every other encoded field
/// (a chart's channels, a table's columns) goes to <c>measures</c> when the catalog says it is a measure and to <c>attributes</c> otherwise. Fields are taken in a fixed order (chart: x, y, color, column, row,
/// tooltip; matrix: rows, columns, values) and each once, whatever order the file wrote them in. <c>filters</c>, <c>segments</c> and <c>timezone</c> are the query's, as written; <c>order</c> is the query's, or
/// a table's own <c>sort</c> (a sort by a field the table does not show adds it to the request); <c>limit</c> is the query's or the widget type's default (metric 1, chart 500, table 100, matrix 10,000),
/// never above 10,000; a matrix's <c>totals</c> become the request's <c>totals</c> (and so does a sort by a measure, which needs the axis total); a table's or chart's <c>totals: {grand_total: true}</c> without
/// <c>subtotal_by</c> rolls up every attribute shown. A chart's channel <c>sort</c>, a matrix's <c>sort</c> and <c>column_limit</c> are the view's and add nothing.
/// </para>
/// </summary>
public static class DeriveRequest
{
    public const string SpecVersion = DbDataKit.Semantic.Abstractions.QisSpec.Version;
    public const int MaximumLimit = 10_000;

    private static readonly string[] ChartChannels = ["x", "y", "color", "column", "row", "tooltip"];

    /// <summary>The widget type's default <c>limit</c> when its query has none.</summary>
    public static int DefaultLimit(string widgetType) => widgetType switch { "metric" => 1, "chart" => 500, "table" => 100, "matrix" => 10_000, _ => 100 };

    private enum Well { Either, Measure, Attribute }

    /// <summary>An encoded field: its name, its place, the well it goes to and, for the object form (DBR50), the entry (<c>alias</c>, <c>filters</c>) and its path.</summary>
    private sealed record Slot(string Field, string Path, Well Well, JsonObject? Entry = null, string EntryPath = "", string? Group = null);

    public static DerivedRequest Derive(ViewWidget widget, CatalogRoles roles, string file = "")
    {
        var wp = $"widgets.{widget.Id}";
        var diagnostics = new List<ConfigDiagnostic>();
        ConfigDiagnostic Diag(string code, string path, string message, string? fix = null)
        {
            var at = widget.Fields.FirstOrDefault(f => f.Path == path);
            return DefaultDiagnosticCatalog.Instance.Create(code, file, at?.Line ?? widget.Line, at?.Column ?? widget.Column, message, fix, path);
        }
        DerivedRequest Refused() => new(null, [], new Dictionary<string, string>(), wp, diagnostics);

        if (widget.Type is not ("metric" or "chart" or "matrix" or "table"))
        { diagnostics.Add(Diag(ViewsCodes.NothingToDerive, wp, $"A {widget.Type} widget asks for nothing: it has no query.")); return Refused(); }
        if (widget.Query is null || widget.Query.Explicit)
        { diagnostics.Add(Diag(ViewsCodes.NothingToDerive, $"{wp}.query", "This query is written out (`mode: explicit`), so the encodings do not drive it and there is nothing to derive.", "Use the query's own request, or drop `mode: explicit` and the written query.")); return Refused(); }

        var encodings = widget.Raw["encodings"] as JsonObject ?? [];
        var slots = Slots(widget.Type, encodings, $"{wp}.encodings", widget.Groups, (code, path, message) => diagnostics.Add(Diag(code, path, message)));
        // a field is in one place of a widget when a group is involved: the group's levels are the field's place, so a second place (an axis, a channel, a tooltip, another group) is refused naming both
        foreach (var g in slots.GroupBy(sl => sl.Field).Where(g => g.Count() > 1 && g.Any(sl => sl.Group is not null)))
            foreach (var again in g.Skip(1).Where(sl => sl.Group is not null || g.First().Group is not null))
                diagnostics.Add(Diag(ViewsCodes.GroupConflict, again.Path, $"{g.Key} is in two places of the widget ({g.First().Path} and {again.Path}), and one of them is a group: a field is in one place."));
        var query = widget.Query.Raw;

        var measures = new List<(string Name, JsonNode Node)>();
        var attributes = new List<string>();
        var origins = new Dictionary<string, string>();

        void Place(string field, string path, Well well) => PlaceEntry(new Slot(field, path, well));

        void PlaceEntry(Slot slot)
        {
            var (field, path, well, entry, entryPath, _) = slot;
            // a name that an entry already gives the output (an alias) is that output: a sort or an order may name it
            if (entry is null && measures.Any(m => m.Name == field)) return;
            var role = roles.Of(field);
            // the words are the engine's own (Validator.CheckMember), so a field well and the engine refuse in one voice
            if (role == CatalogRole.Unknown)
                diagnostics.Add(Diag("unknown_member", path, $"{field} is not a catalog member."));
            else if (well == Well.Measure && role == CatalogRole.Attribute)
                diagnostics.Add(Diag("wrong_member_kind", path, $"{field} is a attribute, not a measure."));
            else if (well == Well.Attribute && role == CatalogRole.Measure)
                diagnostics.Add(Diag("wrong_member_kind", path, $"{field} is a measure, not a attribute."));
            var toMeasures = well == Well.Measure || (well == Well.Either && role == CatalogRole.Measure);
            var alias = entry?["alias"] is JsonValue av && av.TryGetValue<string>(out var a) && a.Length > 0 && a != field ? a : null;
            var filters = entry?["filters"] is JsonArray { Count: > 0 } f ? f : null;
            if (!toMeasures)
            {
                if (alias is not null || filters is not null)
                    diagnostics.Add(Diag("wrong_member_kind", filters is not null ? $"{entryPath}.filters" : $"{entryPath}.alias", $"{field} is an attribute: only a measure takes `alias` and `filters`."));
                if (attributes.Contains(field)) return;
                attributes.Add(field);
                origins[$"query.attributes[{attributes.Count - 1}]"] = path;
                return;
            }
            // the object form (DBR50): the engine's own rule, in its words, so the editor and the engine refuse in one voice
            if (filters is not null && alias is null)
                diagnostics.Add(Diag("alias_required", $"{entryPath}.filters", "A measure with its own filters needs an 'as' alias, so it can't be mistaken for the unfiltered measure."));
            JsonNode node = alias is null && filters is null ? JsonValue.Create(field)! : new JsonObject { ["measure"] = field };
            if (node is JsonObject o)
            {
                if (alias is not null) o["as"] = alias;
                if (filters is not null) o["filters"] = filters.DeepClone();
            }
            var name = alias ?? field;
            var at = measures.FindIndex(m => m.Name == name);
            if (at >= 0)
            {
                if (!JsonNode.DeepEquals(measures[at].Node, node))
                    diagnostics.Add(Diag("duplicate_measure", alias is not null ? $"{entryPath}.alias" : path, $"{name} is listed more than once: give one of the entries an `alias`."));
                return;
            }
            measures.Add((name, node));
            origins[$"query.measures[{measures.Count - 1}]"] = path;
            if (entry is not null)
            {
                if (alias is not null) origins[$"query.measures[{measures.Count - 1}].as"] = $"{entryPath}.alias";
                if (filters is not null) origins[$"query.measures[{measures.Count - 1}].filters"] = $"{entryPath}.filters";
            }
        }

        foreach (var s in slots) PlaceEntry(s);

        // ---- order: the query's own, else a table's sort ----
        JsonArray? order = null;
        if (query["order"] is JsonArray written && written.Count > 0)
        {
            order = (JsonArray)written.DeepClone();
            for (var i = 0; i < order.Count; i++) origins[$"query.order[{i}]"] = $"{wp}.query.order[{i}]";
        }
        else if (widget.Type == "chart" && encodings["x"] is JsonArray { Count: > 1 } xLevels)
            order = NestedOrder(xLevels, $"{wp}.encodings.x", origins, Place, diagnostics, Diag);
        // a group on a chart's `x` (DBR52): its levels in turn, so a line over year and month is in calendar order whatever order the rows arrive in
        else if (widget.Type == "chart" && encodings["x"] is JsonObject { } xGroup && xGroup["group"] is not null)
            order = GroupOrder(slots.Where(sl => sl.Group is not null && sl.Path == $"{wp}.encodings.x.group"), xGroup["sort"]?.GetValue<string>() == "descending", origins);
        // a matrix with a group (DBR52): the rows' attributes then the columns', each ascending, the group's levels in place, so a combined member and a details column read in order
        else if (widget.Type == "matrix" && slots.Any(sl => sl.Group is not null && (sl.Path.Contains(".rows[", StringComparison.Ordinal) || sl.Path.Contains(".columns[", StringComparison.Ordinal))))
            order = GroupOrder(slots.Where(sl => sl.Path.Contains(".rows[", StringComparison.Ordinal) || sl.Path.Contains(".columns[", StringComparison.Ordinal)), false, origins);
        else if (widget.Type == "table" && encodings["sort"] is JsonObject { } sort && sort["by"] is JsonValue by && by.TryGetValue<string>(out var sortField))
        {
            var direction = sort["dir"] is JsonValue d && d.TryGetValue<string>(out var dir) ? dir : "asc";
            var sortPath = $"{wp}.encodings.sort.by";
            if (!measures.Any(m => m.Name == sortField) && !attributes.Contains(sortField)) Place(sortField, sortPath, Well.Either);
            order = [new JsonArray(sortField, direction)];
            origins["query.order[0]"] = sortPath;
        }

        // ---- totals ----
        JsonObject? totals = null;
        if (widget.Type == "matrix") totals = MatrixTotals(encodings, widget.Groups, n => roles.Of(n) == CatalogRole.Measure || measures.Any(m => m.Name == n), CellAttributes(encodings), wp, query, diagnostics, Diag);
        else if (query["totals"] is JsonObject qt)
        {
            totals = (JsonObject)qt.DeepClone();
            if (totals["subtotal_by"] is null && attributes.Count > 0)
            {
                // the engine's schema wants the list; a grand total alone is the roll-up of everything the widget groups by
                var withList = new JsonObject { ["subtotal_by"] = new JsonArray(attributes.Select(a => (JsonNode)a).ToArray()) };
                foreach (var (key, value) in totals) withList[key] = value?.DeepClone();
                totals = withList;
            }
        }
        if (measures.Count == 0 && diagnostics.Count == 0)
            diagnostics.Add(Diag(ViewsCodes.NoMeasure, $"{wp}.encodings", "The encodings name no measure, and a request needs at least one.", widget.Type == "table" ? "Add a measure column, or write the query out with `mode: explicit` and a `store` read for rows as they are." : "Encode a measure."));
        if (diagnostics.Count > 0) return Refused();

        // ---- the request ----
        var limit = query["limit"] is JsonValue lv && Whole(lv) is { } written2 ? (int)Math.Min(written2, MaximumLimit) : DefaultLimit(widget.Type);
        var q = new JsonObject { ["measures"] = new JsonArray(measures.Select(m => m.Node).ToArray()) };
        if (attributes.Count > 0) q["attributes"] = new JsonArray(attributes.Select(a => (JsonNode)a).ToArray());
        if (query["filters"] is JsonArray { Count: > 0 } filters)
        {
            q["filters"] = filters.DeepClone();
            for (var i = 0; i < filters.Count; i++) origins[$"query.filters[{i}]"] = $"{wp}.query.filters[{i}]";
        }
        if (query["segments"] is JsonArray { Count: > 0 } segments)
        {
            q["segments"] = segments.DeepClone();
            for (var i = 0; i < segments.Count; i++) origins[$"query.segments[{i}]"] = $"{wp}.query.segments[{i}]";
        }
        if (order is not null) q["order"] = order;
        q["limit"] = limit;
        if (totals is not null) { q["totals"] = totals; origins["query.totals"] = widget.Type == "matrix" ? $"{wp}.encodings.totals" : $"{wp}.query.totals"; }
        if (query["timezone"] is JsonValue { } tz && tz.TryGetValue<string>(out var zone)) q["timezone"] = zone;

        // a number read from YAML is a long; the request is JSON as it travels, so the engine reads it as it reads any request
        var request = (JsonObject)JsonNode.Parse(new JsonObject { ["spec_version"] = SpecVersion, ["kind"] = "query", ["query"] = q }.ToJsonString())!;
        return new DerivedRequest(request, Bindings(q, query["params"] as JsonObject), origins, wp, []);
    }

    /// <summary>
    /// The request for the details of one expanded row (plan 32 DBR55): the widget's request with its <c>show: drill</c> groups asked for like <c>show: always</c> ones (their attributes after the row's own fields, the order by their
    /// levels), no totals, and the row's own fields filtered to the row's member values <paramref name="key"/> (the rows' fields in order, as the base answer gave them, typed). Run as the viewer like any other request.
    /// </summary>
    public static DerivedRequest DeriveExpansion(ViewWidget widget, CatalogRoles roles, IReadOnlyList<JsonNode?> key, string file = "")
    {
        var wp = $"widgets.{widget.Id}";
        var raw = (JsonObject)widget.Raw.DeepClone();
        var encodings = raw["encodings"] as JsonObject ?? [];
        var own = new List<string>();
        if (encodings["rows"] is JsonArray rows)
            foreach (var entry in rows)
            {
                if (entry is JsonObject o && o["group"] is not null) { if (o["show"]?.GetValue<string>() == "drill") o["show"] = "always"; }
                else own.Add(entry is JsonObject f ? f["field"]?.GetValue<string>() ?? "" : entry?.GetValue<string>() ?? "");
            }
        var asked = Derive(widget with { Raw = raw }, roles, file);
        if (asked.Request is null) return asked;
        if (key.Count != own.Count)
            return new DerivedRequest(null, [], new Dictionary<string, string>(), wp, [DefaultDiagnosticCatalog.Instance.Create(ViewsCodes.InvalidValue, file, widget.Line, widget.Column, $"A row names a value for each of the rows' fields ({own.Count}); this one names {key.Count}.", null, $"{wp}.encodings.rows")]);
        var query = (JsonObject)asked.Request["query"]!;
        query.Remove("totals");
        var filters = query["filters"] as JsonArray ?? [];
        for (var i = 0; i < own.Count; i++)
            filters.Add(new JsonObject { ["attribute"] = own[i], ["operator"] = "equals", ["values"] = new JsonArray(key[i]?.DeepClone()) });
        query["filters"] = filters;
        // the keys in the order a derived request writes them, so the request (and its hash) is the one a hand-written equal would be
        var ordered = new JsonObject();
        foreach (var name in new[] { "measures", "attributes", "filters", "segments", "order", "limit", "totals", "timezone" })
            if (query[name] is { } part) ordered[name] = part.DeepClone();
        var envelope = (JsonObject)JsonNode.Parse(new JsonObject { ["spec_version"] = SpecVersion, ["kind"] = "query", ["query"] = ordered }.ToJsonString())!;
        return new DerivedRequest(envelope, Bindings(ordered, widget.Query?.Raw["params"] as JsonObject), new Dictionary<string, string>(), wp, []);
    }

    // ---- the fields of each widget type, in the fixed order ----

    private static List<Slot> Slots(string type, JsonObject encodings, string path, IReadOnlyDictionary<string, ViewGroup>? groups, Action<string, string, string> refuse)
    {
        var slots = new List<Slot>();
        // a field group in a channel or an axis (DBR52): its levels, outermost first, are the attributes it asks for
        bool Group(JsonNode? node, string p)
        {
            if (node is not JsonObject { } o || o["group"] is not JsonValue gv || !gv.TryGetValue<string>(out var name)) return false;
            // the details of a row that expands on request (DBR55) are asked for when a row is expanded, never with the rows
            if (o["show"] is JsonValue sv && sv.TryGetValue<string>(out var show) && show == "drill") return true;
            if (groups is null || !groups.TryGetValue(name, out var group)) { refuse(ViewsCodes.UnknownGroup, $"{p}.group", $"`{name}` is not a group of this document."); return true; }
            foreach (var level in group.Levels) slots.Add(new Slot(level.Field, $"{p}.group", Well.Attribute, Group: name));
            return true;
        }
        // a field name, or the object form (DBR50): `{field, alias, label, filters, format}` where a measure goes
        void Entry(JsonNode? node, string p, Well well)
        {
            if (Group(node, p)) return;
            if (node is JsonValue v && v.TryGetValue<string>(out var f) && f.Length > 0) slots.Add(new(f, p, well));
            else if (node is JsonObject o && o["field"] is JsonValue fv && fv.TryGetValue<string>(out var name) && name.Length > 0) slots.Add(new(name, $"{p}.field", well, o, p));
        }
        switch (type)
        {
            case "metric": Entry(encodings["value"], $"{path}.value", Well.Measure); Entry(encodings["compare"], $"{path}.compare", Well.Measure); break;
            case "chart":
                foreach (var c in ChartChannels)
                {
                    // the tooltip's list and a `y` of several measures (one series each)
                    if ((c == "tooltip" || c == "y") && encodings[c] is JsonArray list) { for (var i = 0; i < list.Count; i++) Entry(list[i], $"{path}.{c}[{i}]", Well.Either); }
                    // a nested axis (DBR42): every level is an attribute, outermost first
                    else if (c == "x" && encodings[c] is JsonArray levels)
                    {
                        for (var i = 0; i < levels.Count; i++) Entry(levels[i], $"{path}.x[{i}]", Well.Attribute);
                    }
                    else Entry(encodings[c], $"{path}.{c}", Well.Either);
                }
                break;
            case "matrix":
                foreach (var axis in new[] { "rows", "columns" })
                    if (encodings[axis] is JsonArray fields)
                        for (var i = 0; i < fields.Count; i++) Entry(fields[i], $"{path}.{axis}[{i}]", Well.Attribute);
                if (encodings["values"] is JsonArray values)
                    for (var i = 0; i < values.Count; i++)
                    {
                        // an attribute in the cell area (DBR51) is asked for at the cells' grain, after the axes
                        if (values[i] is JsonObject { } entry && entry["attribute"] is JsonValue av && av.TryGetValue<string>(out var attribute) && attribute.Length > 0) slots.Add(new(attribute, $"{path}.values[{i}].attribute", Well.Attribute));
                        else if (values[i] is JsonObject) Entry(values[i], $"{path}.values[{i}]", Well.Measure);
                    }
                break;
            case "table":
                if (encodings["columns"] is JsonArray columns)
                    for (var i = 0; i < columns.Count; i++)
                        if (columns[i] is JsonObject) Entry(columns[i], $"{path}.columns[{i}]", Well.Either);
                break;
        }
        return slots;
    }

    // ---- a nested axis's order (DBR42) ----

    /// <summary>The fields of a matrix axis in order, a group expanded to its levels (plan 32 DBR52); an entry is a field name, <c>{field, format, sort}</c> or <c>{group, show}</c>.</summary>
    internal static List<string> AxisFields(JsonObject encodings, string axis, IReadOnlyDictionary<string, ViewGroup>? groups)
    {
        var result = new List<string>();
        if (encodings[axis] is not JsonArray list) return result;
        foreach (var n in list)
        {
            if (n is JsonObject o && o["group"] is JsonValue gv && gv.TryGetValue<string>(out var name)) { if (o["show"] is JsonValue sv && sv.TryGetValue<string>(out var shown) && shown == "drill") continue; if (groups is not null && groups.TryGetValue(name, out var g)) result.AddRange(g.Levels.Select(l => l.Field)); }
            else result.Add(n is JsonObject f ? f["field"]?.GetValue<string>() ?? "" : n?.GetValue<string>() ?? "");
        }
        return [.. result.Distinct()];
    }

    /// <summary>The <c>order</c> of the group levels a widget's slots hold, each level ascending (descending when asked), so a combined member is ordered by its levels in turn.</summary>
    private static JsonArray? GroupOrder(IEnumerable<Slot> slots, bool descending, Dictionary<string, string> origins)
    {
        var order = new JsonArray();
        foreach (var slot in slots)
        {
            if (order.Any(o => o![0]!.GetValue<string>() == slot.Field)) continue;
            origins[$"query.order[{order.Count}]"] = slot.Path;
            order.Add(new JsonArray(slot.Field, descending ? "desc" : "asc"));
        }
        return order.Count > 0 ? order : null;
    }

    /// <summary>The widest a nested <c>x</c> may be before the shaper cuts the members and says so: 200 member combinations.</summary>
    public const int LeafLimit = 200;

    /// <summary>
    /// The <c>order</c> of a nested axis, one entry per level from the outermost: a level sorted by <c>sort_key</c> (the default) or <c>label</c> asks for its attribute in its direction (the engine's order is the
    /// attribute's own, which is chronological for a time grain; the shaper writes the labels in the level's order whatever the rows' arrival order), a level sorted by a measure asks for the measure (the members of
    /// the level, within the level outside it, in the measure's order). A measure belongs to the innermost level only: an outer level would need its own total.
    /// </summary>
    private static JsonArray? NestedOrder(JsonArray levels, string xPath, Dictionary<string, string> origins, Action<string, string, Well> place, List<ConfigDiagnostic> diagnostics,
        Func<string, string, string, string?, ConfigDiagnostic> diag)
    {
        var order = new JsonArray();
        for (var i = 0; i < levels.Count; i++)
        {
            var field = levels[i] is JsonObject o ? o["field"]?.GetValue<string>() : levels[i] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
            if (string.IsNullOrEmpty(field)) continue;
            var sort = (levels[i] as JsonObject)?["sort"] as JsonObject;
            var by = sort?["by"] is JsonValue bv && bv.TryGetValue<string>(out var b) ? b : "sort_key";
            var direction = sort?["dir"] is JsonValue dv && dv.TryGetValue<string>(out var d) ? d : "asc";
            var sortPath = $"{xPath}[{i}].sort.by";
            string target = field;
            var path = $"{xPath}[{i}]" + (levels[i] is JsonObject ? ".field" : "");
            if (by is not ("sort_key" or "label"))
            {
                if (i != levels.Count - 1)
                { diagnostics.Add(diag(ViewsCodes.InvalidValue, sortPath, "Only the innermost level of a nested axis sorts by a measure: an outer level would need its own total.", "Sort the outer level by `sort_key` or `label`.")); continue; }
                place(by, sortPath, Well.Measure);
                target = by;
                path = sortPath;
            }
            origins[$"query.order[{order.Count}]"] = path;
            order.Add(new JsonArray(target, direction));
        }
        return order.Count > 0 ? order : null;
    }

    // ---- a matrix's totals ----

    /// <summary>
    /// The attributes of a matrix's cell area (DBR51): the <c>attribute</c> entries of <c>values</c> that are not already on an axis (an axis attribute is the same in every row of its cell). They are asked for at the cells' grain, and
    /// rolled up <b>last</b> in the request's totals, so the answer holds the cell's own row (the attribute rolled up: every measure as the engine adds it) beside the rows that say which values the cell has.
    /// </summary>
    internal static List<string> CellAttributes(JsonObject encodings)
    {
        static string EntryField(JsonNode? n) => n is JsonObject o ? o["field"]?.GetValue<string>() ?? "" : n?.GetValue<string>() ?? "";
        var onAxes = new HashSet<string>(new[] { "rows", "columns" }.SelectMany(a => encodings[a] is JsonArray l ? l.Select(EntryField) : []));
        return encodings["values"] is JsonArray values
            ? [.. values.OfType<JsonObject>().Select(o => o["attribute"] is JsonValue v && v.TryGetValue<string>(out var a) ? a : null).OfType<string>().Where(a => a.Length > 0 && !onAxes.Contains(a)).Distinct()]
            : [];
    }

    private static JsonObject? MatrixTotals(JsonObject encodings, IReadOnlyDictionary<string, ViewGroup>? groups, Func<string, bool> isMeasure, List<string> cellAttributes, string wp, JsonObject query, List<ConfigDiagnostic> diagnostics, Func<string, string, string, string?, ConfigDiagnostic> diag)
    {
        List<string> Axis(string name) => AxisFields(encodings, name, groups);
        JsonNode? AxisSort(string axis) => encodings["sort"]?[axis] ?? (encodings[axis] is JsonArray a ? a.OfType<JsonObject>().Select(o => o["sort"]).FirstOrDefault(x => x is not null) : null);
        var rows = Axis("rows");
        var columns = Axis("columns");
        var wantRow = encodings["totals"]?["rows"]?.GetValue<bool>() ?? false;      // a total row: the row fields rolled up, the column fields kept
        var wantColumn = encodings["totals"]?["columns"]?.GetValue<bool>() ?? false;
        // sorting an axis by a measure reads each member's value in the axis total (the view's `sort_needs_totals`), so the request asks for that total too
        bool ByMeasure(string axis) => AxisSort(axis)?["by"] is JsonValue v && v.TryGetValue<string>(out var by) && isMeasure(by);
        var needRow = wantRow || (ByMeasure("columns") && rows.Count > 0);
        var needColumn = wantColumn || (ByMeasure("rows") && columns.Count > 0);
        if (!needRow && !needColumn && cellAttributes.Count == 0) return null;

        if (query["totals"] is not null)
        { diagnostics.Add(diag(ViewsCodes.TotalsConflict, $"{wp}.query.totals", "A matrix's totals are made from its encodings (`totals`, and a sort by a measure); the query asks for them too.", "Remove `totals` from the query.")); return null; }
        if (wantRow && rows.Count == 0)
        { diagnostics.Add(diag(ViewsCodes.TotalsConflict, $"{wp}.encodings.totals.rows", "A total row needs at least one row field to roll up.", null)); return null; }
        if (wantColumn && columns.Count == 0)
        { diagnostics.Add(diag(ViewsCodes.TotalsConflict, $"{wp}.encodings.totals.columns", "A total column needs at least one column field to roll up.", null)); return null; }

        string[] all = [.. rows, .. columns, .. cellAttributes];
        if (needRow && needColumn)
            return new JsonObject { ["subtotal_by"] = Array(all), ["grand_total"] = true, ["cube"] = true };
        // a roll-up takes the innermost attribute first: the axis to roll up goes last, and the attributes of the cell area after it
        return needRow || !needColumn
            ? new JsonObject { ["subtotal_by"] = Array([.. columns, .. rows, .. cellAttributes]) }
            : new JsonObject { ["subtotal_by"] = Array(all) };
    }

    private static long? Whole(JsonValue v) => v.TryGetValue<long>(out var l) ? l : v.TryGetValue<int>(out var i) ? i : v.TryGetValue<double>(out var d) && d == Math.Floor(d) ? (long)d : null;

    private static JsonArray Array(IEnumerable<string> names) => new(names.Select(n => (JsonNode)n).ToArray());

    // ---- parameter markers ----

    private static List<ParameterBinding> Bindings(JsonObject request, JsonObject? map)
    {
        var found = new List<ParameterBinding>();
        void Walk(JsonNode? node)
        {
            switch (node)
            {
                case JsonObject { Count: 1 } o when o["param"] is JsonValue v && v.TryGetValue<string>(out var name):
                    var document = map?[name] is JsonValue m && m.TryGetValue<string>(out var mapped) ? mapped : name;
                    if (!found.Any(b => b.RequestParameter == name)) found.Add(new ParameterBinding(name, document));
                    break;
                case JsonObject o: foreach (var (_, child) in o) Walk(child); break;
                case JsonArray a: foreach (var child in a) Walk(child); break;
            }
        }
        Walk(request);
        return found;
    }
}
