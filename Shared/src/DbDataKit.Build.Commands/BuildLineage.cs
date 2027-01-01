using DbDataKit.Build.Execution;
using DbDataKit.Build.Models;
using DbDataKit.Build.State;
using DbDataKit.Connections;
using DbDataKit.Lineage;

namespace DbDataKit.Build.Commands;

/// <summary>
/// Build's part of the suite's lineage graph (plan 18, G05 and G06), in the shared <c>DbDataKit.Lineage</c> types and the identity <see cref="LineageIdentity"/> gives a table, so Build's tables and the same tables seen by Sync or Proxy are one node.
/// What is Build's: the model graph, the column lineage the query analysis computes (the same one the metadata documents and `project show graph --columns` carry) and the tracking tables.
/// <list type="bullet">
/// <item>A dataset node for every model on every connection it is built for or declared on, and for every table a query reads that is none of the project's (its upstream is unknown). A mapped model's upstream is unknown too (the tool does not build it); a native model's is
/// unknown when it declares no `reads:`.</item>
/// <item>Table level: a `derives` edge from each table a model reads to the model (derived from the query), from each `reads:` of a native model (declared), and a `copies` edge from a copy's origin to the copy (declared). These are the load edges runs attach to.</item>
/// <item>Column level, for built models other than copies: a `derives` edge from each upstream column to the output column, with the transform as its detail. A column of a native model, a copy or a table of the engine has no column lineage and says so (unknown upstream).</item>
/// <item>A key edge: a `derives` column edge from a surrogate key's column in its owner to each column that holds the key because the query calls it (<see cref="LineageEdge.KeyDetail"/>). It belongs to no node's reads.</item>
/// </list>
/// A connection's identity needs its server and database, which a project does not hold (logins come from the environment): <c>connectionOf</c> supplies it (see <see cref="IdentityOf"/>). Without an address a connection is named by itself, so two of a project's
/// connections never become one node, and nothing joins with another product's node until the address is known.
/// </summary>
internal static class BuildLineage
{

    /// <summary>The connection a project names, as lineage identifies it: the address from its login when there is one in the environment, else a placeholder host made of the connection's name.</summary>
    public static Func<string, ConnectionDefinition> IdentityOf(ProjectConfig config, Func<string, string?> environment) => name =>
    {
        var (login, _) = LoginSettings.FromEnvironment(config, name, Login.Read, environment);
        if (login != null && login.AddressOnlyDefinition() is { ConnectionString.Length: > 0 } known) return known;
        return new ConnectionDefinition { Name = name, Engine = config.EngineOf(name) ?? name, Address = new AddressSpec { Host = "unresolved-" + name } };
    };

    /// <summary>
    /// The tables a refresh loaded (<c>connection, schema.table</c>), as the dataset lines a run reports with the DbDataKit.Jobs library's <c>run.Lineage</c> and a <c>data.changed</c> message carries (plan 24a UC13; the shared
    /// <see cref="RunTables"/>): the name the Gateway's graph holds for the table, the connection's address from the login in <paramref name="environment"/>.
    /// </summary>
    public static IReadOnlyList<string> LoadedDatasets(ProjectConfig config, Func<string, string?> environment, IEnumerable<(string Connection, string Model)> loaded)
    {
        var identityOf = IdentityOf(config, environment);
        return RunTables.Datasets(loaded.Select(l =>
        {
            var (schema, table) = DbDataKit.Build.Targets.Ddl.DdlGenerator.Split(l.Model);
            return new RunTable(identityOf(l.Connection), schema, table);
        }));
    }

    /// <summary>
    /// The design lineage of the project: what its definitions say can flow where. Offline; nothing is connected to. A semantic member is named as the package names a node of its own project
    /// (<see cref="LineageIdentity.PackageReference"/>: <c>&lt;project&gt;/semantic:&lt;model&gt;/&lt;member&gt;</c>), since a package holds no deployment; the Runner names it in the deployment that serves the package.
    /// </summary>
    public static LineageGraph Design(ProjectContext ctx, Func<string, ConnectionDefinition> connectionOf, string project = "local") => Describe(ctx, connectionOf, project, _ => NodeReports.None).Graph;

    /// <summary>The kind of a Build model's node in the dependency graph.</summary>
    public const string ModelNodeKind = "build-model";

    /// <summary>
    /// <see cref="Design"/> with each model as a node of the dependency graph (<see cref="PackageNode"/>), and each edge into a model's table or one of its columns naming that node. A node is made for every model the project
    /// builds and for every native model (whose rows its engine-native query gives, from the tables its <c>reads:</c> names). Its writes are the model's table on each connection it is built for, with the columns and their types
    /// as the connection's engine names them (the declared type where the engine has no Build target) and its key (the unique key, else the grain); a copy's columns are its origin's. Its reads are each table an edge into
    /// its table comes from, with the columns the column edges take from that table; a mapped model that no column edge names is read with its declared columns. <paramref name="reportsOf"/> gives what a model's runs report
    /// (its refresh plan's task and <c>expected_every</c>); the id of the model's <c>freshness</c> check is added to it.
    /// </summary>
    public static (LineageGraph Graph, IReadOnlyList<PackageNode> Nodes) Describe(ProjectContext ctx, Func<string, ConnectionDefinition> connectionOf, string project, Func<string, NodeReports> reportsOf)
    {
        var nodes = new Dictionary<string, LineageNode>(StringComparer.Ordinal);
        var edges = new List<LineageEdge>();
        var definitions = new Dictionary<string, ConnectionDefinition>(StringComparer.Ordinal);
        ConnectionDefinition Definition(string connection) => definitions.TryGetValue(connection, out var d) ? d : definitions[connection] = connectionOf(connection);

        var built = ctx.Project.BuiltModels.ToDictionary(m => m.Definition.Name, StringComparer.OrdinalIgnoreCase);
        var declared = ctx.Project.DeclaredModels.Where(d => !d.Generated).ToDictionary(d => d.Name, StringComparer.OrdinalIgnoreCase);
        var known = built.Keys.Concat(declared.Keys).ToDictionary(n => n, n => n, StringComparer.OrdinalIgnoreCase);
        string Canonical(string table) => known.GetValueOrDefault(table, table);

        string DatasetId(string connection, string table)
        {
            var (schema, name) = DbDataKit.Build.Targets.Ddl.DdlGenerator.Split(Canonical(table));
            var def = Definition(connection);
            return LineageIdentity.Dataset(def, schema, name).ToString();
        }
        string Dataset(string connection, string table, string kind, bool unknownUpstream)
        {
            var id = DatasetId(connection, table);
            nodes[id] = new LineageNode(id, NodeKind.Dataset, Canonical(table), unknownUpstream, new Dictionary<string, string> { ["model_kind"] = kind, ["connection"] = connection });
            return id;
        }

        // the columns whose upstream the analysis gave (to a column of a model: an edge, or no edge when it is made of constants)
        var columnEdges = new List<(string Connection, ColumnEdge Edge)>();
        var analysed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var model in ctx.Project.BuiltModels.Where(m => !m.Definition.IsCopy).OrderBy(m => m.Definition.Name, StringComparer.Ordinal))
        {
            var edgesOfModel = ProjectGraph.ColumnEdges(ctx, model);
            foreach (var e in edgesOfModel)
            {
                analysed.Add(e.ToModel + "\n" + e.ToColumn);
                foreach (var connection in ctx.TargetsOf(model.Definition)) columnEdges.Add((connection, e));
            }
        }
        string ColumnId(string connection, string table, string column) => LineageIdentity.Column(Definition(connection), IdentityDataset(Definition(connection), Canonical(table)), column);
        DatasetIdentity IdentityDataset(ConnectionDefinition def, string table)
        {
            var (schema, name) = DbDataKit.Build.Targets.Ddl.DdlGenerator.Split(table);
            return LineageIdentity.Dataset(def, schema, name);
        }
        void Column(string connection, string table, string column, bool knownUpstream)
        {
            var id = ColumnId(connection, table, column);
            if (nodes.TryGetValue(id, out var existing) && !existing.UnknownUpstream) return;
            nodes[id] = new LineageNode(id, NodeKind.Column, column, !knownUpstream);
        }

        // built models: a dataset on each connection, its declared columns, and what it reads
        foreach (var model in ctx.Project.BuiltModels.OrderBy(m => m.Definition.Name, StringComparer.Ordinal))
        {
            var def = model.Definition;
            foreach (var connection in ctx.TargetsOf(def))
            {
                var self = Dataset(connection, def.Name, def.Kind, unknownUpstream: false);
                if (def.IsCopy)
                {
                    // a copy is table level: its origin is declared, its columns are the origin's and are not followed
                    if (def.From is { } from)
                    {
                        var origins = def.LocalCopy ? [connection] : ctx.OriginsOf(def, connection).Select(o => o.Connection).ToList();
                        foreach (var origin in origins)
                        {
                            var kind = built.TryGetValue(from, out var b) ? b.Definition.Kind : declared.TryGetValue(from, out var d) ? d.Kind : "unknown";
                            var originId = Dataset(origin, from, kind, UnknownUpstreamOf(from));
                            if (originId == self) continue;
                            edges.Add(new LineageEdge(originId, self, EdgeKind.Copies, Granularity.Table, Confidence.Declared));
                            // a copy's columns are its origin's: where the origin says what its columns are (a mapped or native model's declaration, a built model's), each is a column edge (plan 18, G06b)
                            var originColumns = built.TryGetValue(from, out var originBuilt) ? (originBuilt.Definition.IsCopy ? [] : originBuilt.Definition.Columns.Select(c => c.Name).ToList())
                                : declared.TryGetValue(from, out var originDeclared) ? originDeclared.Columns.Select(c => c.Name).ToList() : [];
                            foreach (var column in originColumns)
                            {
                                Column(origin, from, column, knownUpstream: analysed.Contains(from + "\n" + column));
                                Column(connection, def.Name, column, knownUpstream: true);
                                var fromColumn = ColumnId(origin, from, column);
                                var toColumn = ColumnId(connection, def.Name, column);
                                if (fromColumn != toColumn) edges.Add(new LineageEdge(fromColumn, toColumn, EdgeKind.Copies, Granularity.Column, Confidence.Declared));
                            }
                        }
                    }
                    continue;
                }
                foreach (var column in def.Columns) Column(connection, def.Name, column.Name, analysed.Contains(def.Name + "\n" + column.Name));
                foreach (var read in ctx.Graph.Reads(def.Name).Where(r => !r.EndsWith("()", StringComparison.Ordinal)))
                {
                    var kind = built.TryGetValue(read, out var b) ? b.Definition.Kind : declared.TryGetValue(read, out var d) ? d.Kind : "unknown";
                    var upstreamId = Dataset(connection, read, kind, UnknownUpstreamOf(read));
                    if (upstreamId != self) edges.Add(new LineageEdge(upstreamId, self, EdgeKind.Derives, Granularity.Table, Confidence.Derived));
                }
            }
        }

        // declared models: mapped ones are sources, native ones know what they say they read
        foreach (var d in declared.Values.OrderBy(d => d.Name, StringComparer.Ordinal))
            foreach (var connection in d.Connections ?? ctx.Config.DefaultConnections)
            {
                var self = Dataset(connection, d.Name, d.Kind, UnknownUpstreamOf(d.Name));
                if (!d.IsNative) continue;
                foreach (var read in d.Native!.Reads)
                {
                    var kind = built.TryGetValue(read, out var b) ? b.Definition.Kind : declared.TryGetValue(read, out var r) ? r.Kind : "unknown";
                    var upstreamId = Dataset(connection, read, kind, UnknownUpstreamOf(read));
                    if (upstreamId != self) edges.Add(new LineageEdge(upstreamId, self, EdgeKind.Derives, Granularity.Table, Confidence.Declared));
                }
            }

        // column level
        foreach (var (connection, e) in columnEdges)
        {
            if (e.FromTable == null || e.FromColumn == null) continue;
            var fromBuilt = built.TryGetValue(e.FromTable, out var fb) && !fb.Definition.IsCopy;
            if (!nodes.ContainsKey(DatasetId(connection, e.FromTable)))
            {
                var kind = fromBuilt ? fb!.Definition.Kind : declared.TryGetValue(e.FromTable, out var d) ? d.Kind : "unknown";
                Dataset(connection, e.FromTable, kind, UnknownUpstreamOf(e.FromTable));
            }
            // a column of a table the project builds from a query has its upstream in this graph; any other (a mapped table, a native model, a copy, a table of the engine) is where column lineage stops
            Column(connection, e.FromTable, e.FromColumn, fromBuilt && analysed.Contains(e.FromTable + "\n" + e.FromColumn));
            var from = ColumnId(connection, e.FromTable, e.FromColumn);
            var to = ColumnId(connection, e.ToModel, e.ToColumn);
            if (from != to) edges.Add(new LineageEdge(from, to, EdgeKind.Derives, Granularity.Column, Confidence.Derived, e.Transform));
        }
        // the semantic models (plan 18, G11): each attribute and measure is a node, bound from the column of the model it reads
        foreach (var file in ctx.Semantic.Models.Where(m => m.Compilation is not null))
        {
            var compiled = file.Compilation!;
            foreach (var binding in compiled.Bindings)
            {
                // the binding names the generated table (`model` or `model@source`); the model is the table's
                if (compiled.Tables.FirstOrDefault(t => t.Name == binding.Model && t.Source == binding.Source) is not { } table || !file.Connections.TryGetValue(binding.Source, out var connection)) continue;
                if (!built.ContainsKey(table.Model) && !declared.ContainsKey(table.Model)) continue;
                var member = LineageIdentity.PackageReference(project, LineageIdentity.SemanticMemberKind, $"{file.Name}/{binding.Member}");
                nodes[member] = new LineageNode(member, NodeKind.SemanticMember, $"{file.Name}: {binding.Member}", UnknownUpstream: false,
                    new Dictionary<string, string> { ["catalog"] = file.Name, ["member"] = binding.Member, ["member_kind"] = binding.Kind });
                var modelBuilt = built.TryGetValue(table.Model, out var owner) && !owner.Definition.IsCopy;
                Dataset(connection, table.Model, modelBuilt ? owner!.Definition.Kind : declared.TryGetValue(table.Model, out var d) ? d.Kind : "unknown", UnknownUpstreamOf(table.Model));
                Column(connection, table.Model, binding.Column, modelBuilt && analysed.Contains(table.Model + "\n" + binding.Column));
                edges.Add(new LineageEdge(ColumnId(connection, table.Model, binding.Column), member, EdgeKind.Binds, Granularity.Column, Confidence.Declared, binding.Aggregate));
            }
        }
        // the models as nodes: which tables each writes, and from them what it reads
        var owners = new Dictionary<string, PackageNodeKey>(StringComparer.Ordinal);
        var described = new List<(PackageNodeKey Key, IReadOnlyList<ColumnDefinition> Declared, IReadOnlyList<string> TableKey, List<string> Tables, NodeReports Reports)>();
        foreach (var model in ctx.Project.BuiltModels.OrderBy(m => m.Definition.Name, StringComparer.Ordinal))
        {
            var def = model.Definition;
            var key = new PackageNodeKey(project, ModelNodeKind, def.Name);
            var declaredColumns = def.IsCopy && def.From is { } origin
                ? built.TryGetValue(origin, out var ob) && !ob.Definition.IsCopy ? ob.Definition.Columns : declared.TryGetValue(origin, out var od) ? od.Columns : []
                : def.Columns;
            var freshness = def.Checks.FirstOrDefault(c => c.Check.Kind == DbDataKit.Quality.CheckKind.Freshness)?.Check.Id;
            var tables = ctx.TargetsOf(def).Select(c => DatasetId(c, def.Name)).Distinct(StringComparer.Ordinal).ToList();
            foreach (var table in tables) owners[table] = key;
            described.Add((key, declaredColumns, def.UniqueKey.Count > 0 ? def.UniqueKey : def.Grain, tables, reportsOf(def.Name) with { Freshness = freshness }));
        }
        foreach (var d in declared.Values.Where(d => d.IsNative).OrderBy(d => d.Name, StringComparer.Ordinal))
        {
            var key = new PackageNodeKey(project, ModelNodeKind, d.Name);
            var tables = (d.Connections ?? ctx.Config.DefaultConnections).Select(c => DatasetId(c, d.Name)).Distinct(StringComparer.Ordinal).ToList();
            foreach (var table in tables) owners.TryAdd(table, key);
            described.Add((key, d.Columns, d.Grain, tables, reportsOf(d.Name)));
        }
        // a mapped model's declared columns, for a read no column edge names
        var mappedColumns = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        foreach (var d in declared.Values.Where(d => !d.IsNative))
            foreach (var connection in d.Connections ?? ctx.Config.DefaultConnections)
                mappedColumns[DatasetId(connection, d.Name)] = [.. d.Columns.Select(c => c.Name)];

        static string TableOf(string id) => id.IndexOf('#') is var hash and >= 0 ? id[..hash] : id;
        var named = edges.Select(e => owners.TryGetValue(TableOf(e.To), out var owner) && e.Kind != EdgeKind.Binds ? e with { Node = owner.Reference } : e).ToList();
        // key edges (a column that holds another model's key), after the nodes' edges are named: calling a key is no read of its owner's table, so no node counts one
        var downstream = named.GroupBy(e => e.From, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Select(e => e.To).ToList(), StringComparer.Ordinal);
        var flows = named.Where(e => e.Kind == EdgeKind.Derives).Select(e => (e.From, e.To)).ToHashSet();
        bool Reaches(string start, string goal)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var queue = new Queue<string>([start]);
            while (queue.TryDequeue(out var at))
            {
                if (at == goal) return true;
                if (seen.Add(at) && downstream.TryGetValue(at, out var next)) foreach (var n in next) queue.Enqueue(n);
            }
            return false;
        }
        foreach (var r in ctx.KeyRelationships)
        {
            foreach (var connection in ctx.TargetsOf(built[r.Model].Definition).Intersect(ctx.TargetsOf(built[r.Owner].Definition), StringComparer.Ordinal))
            {
                var from = ColumnId(connection, r.Owner, r.Key);
                var to = ColumnId(connection, r.Model, r.Column);
                // an edge the query analysis already gave stands; one that would close a circle (an owner that takes the column back from this model) is left out
                if (!nodes.ContainsKey(from) || !nodes.ContainsKey(to) || flows.Contains((from, to)) || Reaches(to, from)) continue;
                flows.Add((from, to));
                (downstream.TryGetValue(from, out var list) ? list : downstream[from] = []).Add(to);
                named.Add(new LineageEdge(from, to, EdgeKind.Derives, Granularity.Column, Confidence.Derived, LineageEdge.KeyDetail(r.Role)));
            }
        }
        var packageNodes = new List<PackageNode>();
        foreach (var (key, declaredColumns, tableKey, tables, reports) in described)
        {
            var reads = new SortedDictionary<string, SortedSet<string>>(StringComparer.Ordinal);
            foreach (var edge in named.Where(e => e.Node == key.Reference && e.Kind is EdgeKind.Derives or EdgeKind.Copies))
            {
                var from = TableOf(edge.From);
                if (tables.Contains(from)) continue;
                if (!reads.TryGetValue(from, out var columns)) reads[from] = columns = new SortedSet<string>(StringComparer.Ordinal);
                if (edge.Granularity == Granularity.Column && nodes.TryGetValue(edge.From, out var column)) columns.Add(column.Name);
            }
            var tableReads = reads.Select(r => new TableRead(r.Key, r.Value.Count > 0 ? [.. r.Value] : mappedColumns.GetValueOrDefault(r.Key) ?? [])).ToList();
            var writes = new List<TableWrite>();
            foreach (var table in tables)
            {
                var connection = nodes.TryGetValue(table, out var node) ? node.PropertyMap.GetValueOrDefault("connection") : null;
                writes.Add(new TableWrite(table, [.. declaredColumns.Select(c => new WrittenColumn(c.Name, TypeOn(connection, key.Name, c)))], tableKey));
            }
            packageNodes.Add(new PackageNode(key, tableReads, writes, reports));
        }
        return (new LineageGraph(nodes.Values, named), packageNodes);

        // the type of a column as the connection's engine names it: Build's own type table for its targets, the declared type for any other engine
        string TypeOn(string? connection, string model, ColumnDefinition column)
        {
            if (connection is null || ctx.Config.EngineOf(connection) is not { } engine || DbDataKit.Build.Targets.TargetRegistry.Find(engine) is not { } target) return column.Type;
            try { return target.CreateDdl(ctx.Config).Map(model, column).Declaration; }
            // recovery: a type the engine cannot hold is refused by the plan, which names it; the node says the type as declared
            catch (DbDataKit.Build.Targets.Ddl.DdlUnsupportedException) { return column.Type; }
        }

        // what feeds a table is unknown to the project unless it builds it from a query or a copy, or a native model says what it reads
        bool UnknownUpstreamOf(string table)
        {
            if (built.ContainsKey(table)) return false;
            if (declared.TryGetValue(table, out var d)) return !d.IsNative || d.Native!.Reads.Count == 0;
            return true;
        }
    }

    /// <summary>
    /// The runs of the project's loads (G06): for each model on <paramref name="connection"/> that has run, the last run laid along every table-level edge into the model (a load reads all its inputs, so each of its load edges carries it) and along every column edge into a column of the model (G06b), with when it
    /// ended, whether every step of it ended `ok`, and the rows it wrote. A model that reads nothing (a copy of nothing, constants) has no load edge to carry a run.
    /// </summary>
    public static IReadOnlyList<EdgeRun> Runs(LineageGraph design, ProjectContext ctx, string connection, ConnectionDefinition definition, IReadOnlyList<AuditLog.LastLoad> lastLoads)
    {
        var runs = new List<EdgeRun>();
        var columnsOf = design.Nodes.Where(n => n.Kind == NodeKind.Column && n.Id.LastIndexOf('#') > 0).GroupBy(n => n.Id[..n.Id.LastIndexOf('#')], StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Select(n => n.Id).ToList(), StringComparer.Ordinal);
        foreach (var load in lastLoads)
        {
            var (schema, name) = DbDataKit.Build.Targets.Ddl.DdlGenerator.Split(load.Model);
            var id = LineageIdentity.Dataset(definition, schema, name).ToString();
            var at = new DateTimeOffset(DateTime.SpecifyKind(load.EndedUtc, DateTimeKind.Utc));
            var outcome = load.Succeeded ? RunOutcome.Succeeded : RunOutcome.Failed;
            foreach (var edge in design.Upstream(id).Where(e => e.Granularity == Granularity.Table && e.Kind is EdgeKind.Derives or EdgeKind.Copies))
                runs.Add(new EdgeRun(edge.From, edge.To, edge.Kind, at, outcome, load.Rows));
            // the same load is the run of each column edge into a column of the model (G06b): the console draws it on the line of an opened table
            if (columnsOf.TryGetValue(id, out var columns))
                foreach (var column in columns)
                    foreach (var edge in design.Upstream(column).Where(e => e.Granularity == Granularity.Column && e.Kind is EdgeKind.Derives or EdgeKind.Copies))
                        runs.Add(new EdgeRun(edge.From, edge.To, edge.Kind, at, outcome, load.Rows));
        }
        return runs;
    }

    /// <summary>The last run of every model on a connection from its tracking tables (read only).</summary>
    public static Task<IReadOnlyList<AuditLog.LastLoad>> LastLoadsAsync(ReadSession read, TrackingScope scope, CancellationToken ct = default) =>
        AuditLog.LastLoadsAsync(read, scope, HookEvents.All.Select(e => e.Name).ToList(), ct: ct);

    /// <summary>
    /// The design graph of one project, in the shape <c>LineageNoun.Create(source)</c> takes. Build's per-project command line has no <c>lineage</c> verb.
    /// </summary>
    public static Func<CancellationToken, Task<LineageGraph>> Source(string projectRoot, Func<string, string?> environment) => _ =>
    {
        var ctx = ProjectContext.Load(projectRoot);
        return Task.FromResult(Design(ctx, IdentityOf(ctx.Config, environment)));
    };
}
