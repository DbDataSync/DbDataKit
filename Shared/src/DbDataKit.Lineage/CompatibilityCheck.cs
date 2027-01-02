using System.Text.Json.Nodes;

namespace DbDataKit.Lineage;

/// <summary>The two ways a change can break a node that reads a column: the column is gone, or its type is another.</summary>
public static class ColumnChanges
{
    public const string Removed = "removed";
    public const string Retyped = "retyped";
}

/// <summary>
/// One column a change removes or retypes while another node reads it: the reader (its id, and the project, kind and name of its key), the table and the column, how the column changes, and its type before and after
/// (after is null for a removed column). <see cref="WholeTable"/> says the reader lists no columns of the table, so the column cannot be ruled out. <see cref="Via"/> is the node the reader reads the column through (a semantic model
/// a page or an app reads), null for a reader that reads the table itself.
/// </summary>
public sealed record CompatibilityFinding(string Reader, string Project, string Kind, string Name, string Table, string Column, string Change, string? TypeBefore, string? TypeAfter, bool WholeTable = false, string? Via = null)
{
    /// <summary>The finding in words: "the build-model 'fct_orders' of 'sales-dw' (dbdatakit://...) reads 'amount' of 'staging.orders', which the change removes".</summary>
    public string Text =>
        Via is not null
            ? $"the {Kind} '{Name}' of '{Project}' ({Reader}) reads {ViaText(Via)}, which reads '{Column}' of '{CompatibilityCheck.ShortName(Table)}', which the change {Changes()}"
            : GatewayNodes.TryDefinitionReference(Table, out var modelKind, out var model)
                ? $"the {Kind} '{Name}' of '{Project}' ({Reader}) {(WholeTable ? "may use any member of" : $"uses '{Column}' of")} the {MemberCompatibility.ModelWords(modelKind)} '{model}'{(WholeTable ? $", and the change {(Change == ColumnChanges.Removed ? "removes" : "retypes")} '{Column}'" : $", which the change {Changes()}")}"
                : $"the {Kind} '{Name}' of '{Project}' ({Reader}) reads {(WholeTable ? "the whole table" : $"'{Column}' of")} '{CompatibilityCheck.ShortName(Table)}'{(WholeTable ? $", and the change {(Change == ColumnChanges.Removed ? "removes" : "retypes")} its column '{Column}'" : $", which the change {Changes()}")}";

    // how the change treats the column, in words: removes, retypes, or retypes from one type to another
    private string Changes() => Change == ColumnChanges.Removed ? "removes" : TypeBefore is null ? "retypes" : $"retypes from {TypeBefore} to {TypeAfter}";

    /// <summary>The channel the reader is served in: the part after <c>~</c> of its deployment; null for a reader of no channel.</summary>
    public string? Channel => CompatibilityCheck.ChannelOf(Reader);

    private static string ViaText(string via) =>
        LineageIdentity.TrySuiteObject(via, out _, out var kind, out var name) ? $"the {kind} '{name[(name.LastIndexOf('/') + 1)..]}'" : $"'{via}'";
}

/// <summary>One column a change takes away, as a plan that drops, renames away or retypes it says: its table's resolved id, the column, and how it changes (<see cref="ColumnChanges"/>).</summary>
public sealed record ColumnChange(string Table, string Column, string Change);

/// <summary>
/// What a held step needs before it goes on: the <see cref="Warning"/> in words (null when nothing holds it), the findings and the servers not asked that the person has not confirmed, the confirmation each needs
/// (<see cref="Confirm"/>: the reader's node id, or <c>server:&lt;name&gt;</c> for a server that did not answer), and the confirmations the person gave that were used, which the caller records.
/// </summary>
public sealed record CompatibilityHold(string? Warning, IReadOnlyList<CompatibilityFinding> Findings, IReadOnlyList<(string Server, string Why)> NotChecked, IReadOnlyList<string> Confirm, IReadOnlyList<string> ConfirmationsUsed)
{
    public bool Held => Warning is not null;
}

/// <summary>
/// The compatibility check of the dependency graph: which nodes a change of one definition breaks. It takes the nodes of the definition as they serve now (<c>before</c>) and as they would serve after the move (<c>after</c>),
/// and the nodes that may read their tables (of every kind: Build models, replication mappings, entity models, semantic models, apps, pages; the check reads only their <c>reads</c>), and returns a finding for each column a
/// <c>before</c> node writes that no <c>after</c> node writes with the same type while a reader reads it. A reader that reads the table with no columns listed is a finding for each such column, since the column cannot be ruled out.
/// An entity model's reader names attributes as <c>&lt;entity&gt;.&lt;attribute&gt;</c>, which are the columns of the entity's table. Nodes are matched by id only: two nodes meet where they name one resolved table id.
/// Design: docs/lineage.md#the-compatibility-check
/// </summary>
public static class CompatibilityCheck
{
    private const string EntityModelKind = DbDataKit.State.DefinitionKindNames.EntityModel;

    /// <summary>The findings, ordered by reader, table and column; none when the change breaks no reader.</summary>
    public static IReadOnlyList<CompatibilityFinding> Check(IReadOnlyList<DependencyNode> before, IReadOnlyList<DependencyNode> after, IEnumerable<DependencyNode> readers)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        ArgumentNullException.ThrowIfNull(readers);
        var written = Columns(after);
        // each column a node of the definition writes now, and how the move changes it
        var changed = new Dictionary<string, List<(string Column, string Change, string Before, string? After)>>(StringComparer.Ordinal);
        foreach (var (table, columns) in Columns(before))
            foreach (var (column, type) in columns)
            {
                var now = written.GetValueOrDefault(table);
                string? next = now is not null && now.TryGetValue(column, out var t) ? t : null;
                if (next is not null && string.Equals(Normal(next), Normal(type), StringComparison.Ordinal)) continue;
                if (!changed.TryGetValue(table, out var list)) changed[table] = list = [];
                list.Add((column, next is null ? ColumnChanges.Removed : ColumnChanges.Retyped, type, next));
            }
        if (changed.Count == 0) return [];

        // an entity model's attributes are the columns of its entity tables: <entity>.<attribute>
        var members = new Dictionary<string, List<(string Attribute, string Table, string Column, string Change, string Before, string? After)>>(StringComparer.Ordinal);
        foreach (var node in before.Where(n => n.Node.Key.Kind == EntityModelKind))
            foreach (var write in node.Node.Writes)
                foreach (var c in changed.GetValueOrDefault(write.Table) ?? [])
                {
                    if (!members.TryGetValue(node.Id, out var list)) members[node.Id] = list = [];
                    list.Add(($"{Entity(write.Table)}.{c.Column}", write.Table, c.Column, c.Change, c.Before, c.After));
                }

        var own = before.Concat(after).Select(n => n.Id).ToHashSet(StringComparer.Ordinal);
        return Findings(changed, members, readers.Where(r => !own.Contains(r.Id)));
    }

    /// <summary>
    /// The findings of a step that takes columns away from tables (a Build plan's drops, renames and retypes, a Store model's contract), in place of the nodes of a definition before and after a move. <paramref name="entityModels"/> are the ids
    /// an entity model whose tables these are has in the graphs of the readers (<c>dbdatakit://&lt;group&gt;~&lt;channel&gt;/entity-model/model-&lt;name&gt;/&lt;name&gt;</c>), so a reader of its attributes is found too.
    /// <paramref name="skip"/> leaves out readers the step itself replaces (the nodes of the project being applied).
    /// </summary>
    public static IReadOnlyList<CompatibilityFinding> Check(IReadOnlyList<ColumnChange> changes, IEnumerable<DependencyNode> readers, IReadOnlyCollection<string>? entityModels = null, Func<DependencyNode, bool>? skip = null)
    {
        ArgumentNullException.ThrowIfNull(changes);
        ArgumentNullException.ThrowIfNull(readers);
        if (changes.Count == 0) return [];
        var changed = new Dictionary<string, List<(string Column, string Change, string Before, string? After)>>(StringComparer.Ordinal);
        foreach (var c in changes)
        {
            if (!changed.TryGetValue(c.Table, out var list)) changed[c.Table] = list = [];
            if (!list.Any(x => string.Equals(x.Column, c.Column, StringComparison.OrdinalIgnoreCase))) list.Add((c.Column, c.Change, null!, null));
        }
        var members = new Dictionary<string, List<(string Attribute, string Table, string Column, string Change, string Before, string? After)>>(StringComparer.Ordinal);
        foreach (var id in entityModels ?? [])
            members[id] = [.. changed.SelectMany(t => t.Value.Select(c => ($"{Entity(t.Key)}.{c.Column}", t.Key, c.Column, c.Change, c.Before, c.After)))];
        return Findings(changed, members, skip is null ? readers : readers.Where(r => !skip(r)));
    }

    // each reader of a changed column, then each node that reads a broken node (a page or an app that reads a semantic model), until no more are found
    private static IReadOnlyList<CompatibilityFinding> Findings(Dictionary<string, List<(string Column, string Change, string Before, string? After)>> changed,
        Dictionary<string, List<(string Attribute, string Table, string Column, string Change, string Before, string? After)>> members, IEnumerable<DependencyNode> readers)
    {
        var all = readers.DistinctBy(r => r.Id).ToList();
        var findings = new List<CompatibilityFinding>();
        foreach (var reader in all)
        {
            var key = reader.Node.Key;
            foreach (var read in reader.Node.Reads)
                foreach (var c in changed.GetValueOrDefault(read.Table) ?? [])
                {
                    var whole = read.Columns.Count == 0;
                    if (whole || read.Columns.Contains(c.Column, StringComparer.OrdinalIgnoreCase))
                        findings.Add(new CompatibilityFinding(reader.Id, key.Project, key.Kind, key.Name, read.Table, c.Column, c.Change, c.Before, c.After, whole));
                }
            foreach (var read in reader.Node.EntityModelReads)
                foreach (var m in members.GetValueOrDefault(read.Model) ?? [])
                {
                    var whole = read.Attributes.Count == 0;
                    if (whole || read.Attributes.Contains(m.Attribute, StringComparer.OrdinalIgnoreCase))
                        findings.Add(new CompatibilityFinding(reader.Id, key.Project, key.Kind, key.Name, m.Table, m.Column, m.Change, m.Before, m.After, whole));
                }
        }

        // a node that reads a broken node by reference (a page or an app reading a semantic model) breaks with it. The model's node does not say which of its members reads which column, so every node that reads it is named, with the model it reads through
        var broken = findings.GroupBy(f => f.Reader, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        var next = broken.Keys.ToList();
        while (next.Count > 0)
        {
            var reached = new List<string>();
            foreach (var reader in all.Where(r => !broken.ContainsKey(r.Id)))
                foreach (var read in reader.Node.EntityModelReads.Where(r => next.Contains(r.Model, StringComparer.Ordinal)))
                {
                    var key = reader.Node.Key;
                    var through = broken[read.Model].Select(f => new CompatibilityFinding(reader.Id, key.Project, key.Kind, key.Name, f.Table, f.Column, f.Change, f.TypeBefore, f.TypeAfter, f.WholeTable, read.Model)).ToList();
                    if (!broken.TryGetValue(reader.Id, out var list)) { broken[reader.Id] = list = []; reached.Add(reader.Id); }
                    list.AddRange(through);
                    findings.AddRange(through);
                }
            next = reached;
        }
        return [.. findings.DistinctBy(f => (f.Reader, f.Table, f.Column)).OrderBy(f => f.Reader, StringComparer.Ordinal).ThenBy(f => f.Table, StringComparer.Ordinal).ThenBy(f => f.Column, StringComparer.Ordinal)];
    }

    /// <summary>The channel of a node: the part after <c>~</c> of its deployment (<c>prod</c> of <c>dbdatakit://runner-9c4e~prod/...</c>); null for a node of no channel.</summary>
    public static string? ChannelOf(string id) =>
        LineageIdentity.TrySuiteObject(id, out var deployment, out _, out _) && deployment.IndexOf(LineageIdentity.ChannelSeparator) is var at and >= 0 ? deployment[(at + 1)..] : null;

    /// <summary>The confirmation of a server that did not give its nodes: <c>server:&lt;name&gt;</c>.</summary>
    public static string ServerConfirmation(string server) => "server:" + server;

    /// <summary>
    /// What holds a step that takes columns away, after the person's confirmations: each finding and each server that did not answer (<paramref name="unreachable"/>) that <paramref name="confirmed"/> does not name holds it. A finding is confirmed
    /// by its reader's node id, by <c>&lt;name&gt;@&lt;channel&gt;</c>, or by the reader's name alone (in every channel); a server by <c>server:&lt;name&gt;</c>. The warning says what breaks and how to go on: the step sent again with
    /// <paramref name="confirmWith"/> and each confirmation, which is recorded. Nothing is refused: a confirmed step goes ahead.
    /// </summary>
    public static CompatibilityHold Hold(string step, IReadOnlyList<CompatibilityFinding> findings, IReadOnlyList<(string Server, string Why)> unreachable, IReadOnlyCollection<string> confirmed, string confirmWith)
    {
        var used = new SortedSet<string>(StringComparer.Ordinal);
        var open = new List<CompatibilityFinding>();
        foreach (var f in findings)
        {
            var channel = f.Channel;
            var token = confirmed.FirstOrDefault(a => a == f.Reader || a == f.Name || channel is not null && a == f.Name + "@" + channel);
            if (token is null) open.Add(f); else used.Add(token);
        }
        var notAsked = new List<(string Server, string Why)>();
        foreach (var (server, why) in unreachable)
        {
            var token = ServerConfirmation(server);
            if (confirmed.Contains(token)) used.Add(token); else notAsked.Add((server, why));
        }
        var confirm = open.Select(f => f.Reader).Distinct(StringComparer.Ordinal).Concat(notAsked.Select(n => ServerConfirmation(n.Server))).ToList();
        var warning = Warning(step, open, [.. notAsked.Select(n => $"The server '{n.Server}' did not give the nodes it serves ({n.Why}), so what it serves was not checked")]);
        if (warning is not null)
            warning += $" To go ahead anyway, confirm {(confirm.Count == 1 ? "it" : "each")} with {confirmWith}, which is recorded: {string.Join(" ", confirm.Select(c => $"{confirmWith} {c}"))}.";
        return new CompatibilityHold(warning, open, notAsked, confirm, [.. used]);
    }

    /// <summary>The warning for <paramref name="findings"/>: what is held, each reader and column, and how to go on; null when there are none.</summary>
    public static string? Warning(string move, IReadOnlyList<CompatibilityFinding> findings, IReadOnlyList<string>? notChecked = null)
    {
        notChecked ??= [];
        if (findings.Count == 0 && notChecked.Count == 0) return null;
        var parts = new List<string>();
        if (findings.Count > 0) parts.Add($"{move} would break what other definitions read: {string.Join("; ", findings.Select(f => f.Text))}.");
        parts.AddRange(notChecked.Select(n => n.EndsWith('.') ? n : n + "."));
        return string.Join(" ", parts);
    }

    /// <summary>A table's name without its engine and server: the part after the last <c>/</c> of its id (<c>staging.orders</c> of <c>postgres://dw.example/dw.staging.orders</c> keeps <c>dw.staging.orders</c>).</summary>
    public static string ShortName(string table) => table[(table.LastIndexOf('/') + 1)..];

    // an entity table's entity: the last part of its name (sales.territory is territory)
    private static string Entity(string table)
    {
        var name = ShortName(table);
        return name[(name.LastIndexOf('.') + 1)..];
    }

    // a type compared without case and spaces: "numeric(18, 2)" and "NUMERIC(18,2)" are one type
    private static string Normal(string type) => string.Concat(type.Where(c => !char.IsWhiteSpace(c))).ToLowerInvariant();

    private static Dictionary<string, Dictionary<string, string>> Columns(IEnumerable<DependencyNode> nodes)
    {
        var tables = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        foreach (var write in nodes.SelectMany(n => n.Node.Writes))
        {
            if (!tables.TryGetValue(write.Table, out var columns)) tables[write.Table] = columns = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var column in write.Columns) columns.TryAdd(column.Name, column.Type);
        }
        return tables;
    }
}

/// <summary>
/// The findings of <see cref="CompatibilityCheck"/> on the wire, the <c>findings</c> list of a held move's answer:
/// <c>[{"reader", "project", "kind", "name", "table", "column", "change", "type_before", "type_after", "whole_table", "via", "text"}]</c>. Reading is strict: another shape is a <see cref="LineageGraphException"/> saying where.
/// </summary>
public static class CompatibilityJson
{
    public static JsonArray Write(IEnumerable<CompatibilityFinding> findings) =>
        new([.. findings.Select(f => (JsonNode)new JsonObject
        {
            ["reader"] = f.Reader, ["project"] = f.Project, ["kind"] = f.Kind, ["name"] = f.Name, ["table"] = f.Table, ["column"] = f.Column, ["change"] = f.Change,
            ["type_before"] = f.TypeBefore, ["type_after"] = f.TypeAfter, ["whole_table"] = f.WholeTable, ["via"] = f.Via, ["text"] = f.Text,
        })]);

    public static IReadOnlyList<CompatibilityFinding> Read(JsonNode? list)
    {
        if (list is null) return [];
        if (list is not JsonArray items) throw new LineageGraphException("`findings` is not a list.");
        return [.. items.Select((item, i) =>
        {
            var where = $"findings[{i}]";
            if (item is not JsonObject f) throw new LineageGraphException($"{where} is not an object.");
            string Text(string key) => f[key] is JsonValue v && v.TryGetValue<string>(out var s) && s.Length > 0 ? s : throw new LineageGraphException($"{where} has no `{key}`.");
            string? Optional(string key) => f[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
            var change = Text("change");
            if (change is not (ColumnChanges.Removed or ColumnChanges.Retyped)) throw new LineageGraphException($"{where}.change is `{change}`, which is not one of: {ColumnChanges.Removed}, {ColumnChanges.Retyped}.");
            return new CompatibilityFinding(Text("reader"), Text("project"), Text("kind"), Text("name"), Text("table"), Text("column"), change, Optional("type_before"), Optional("type_after"),
                f["whole_table"] is JsonValue w && w.TryGetValue<bool>(out var whole) && whole, Optional("via"));
        })];
    }
}
