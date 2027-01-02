using DbDataKit.State;
using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using DbDataKit.Connections;
using DbDataKit.Lineage;
using DbDataKit.Serving.Semantic;
using DbDataKit.Store;
using DbDataKit.Web.Trust;
using DbDataGateway.Server.Configuration;
using DbDataGateway.Server.Serving;
using DbDataGateway.Server.State;
using EngineNames = DbDataKit.Dialect.EngineNames;

namespace DbDataGateway.Server.Management;

/// <summary>
/// The Gateway's part of the suite's lineage graph (plan 18, G08 and G11b), in the shared <c>DbDataKit.Lineage</c> types and the identity <see cref="LineageIdentity"/> gives a table, so a table the Gateway serves, the same table Sync writes and
/// the same table a Build model produces are one node. What is the Gateway's:
/// <list type="bullet">
/// <item>A <c>serving</c> node for each data source (<c>dbdatakit://&lt;group&gt;/data-source/&lt;name&gt;</c>: the Gateway group's id is the implicit deployment of what belongs to no channel), and for each table that is known to be served, a <c>serves</c> edge from the table (a dataset by its identity) to the data source: <em>observed</em> when
/// statements read it, <em>derived</em> when a served semantic model names it. The Gateway does not list a data source's tables in the graph (that would be a live read of the database on every call, with a login the call does not have): a data source
/// shows the tables something used or modelled, and says so (<c>tables: used or modelled</c>).</item>
/// <item>The <b>run summary</b> of a table (G08): <c>reads</c>, <c>last_read</c> and the readers, as properties of its node, from <see cref="TableReadStore"/>; never a record per query (those belong to the Gateway's activity, under its own retention).
/// The names of the readers are for an administrator; anyone else gets only how many (<c>reader_count</c>).</item>
/// <item>The semantic models the Gateway serves (G11b): a <c>serving</c> node for each, the one node of the model in the channel it is served from and the project that published it
/// (<c>dbdatakit://&lt;group&gt;~prod/semantic-model/&lt;project&gt;/&lt;name&gt;</c>, <see cref="LineageIdentity.SemanticModel"/>), a <c>semantic_member</c> node for each measure and attribute beside it, a <c>binds</c> edge from the column
/// it reads to the member (derived from the catalog), and a <c>serves</c> edge from each member to the model. A column that is an expression and not a name has no column node: its table is bound to the member instead, with the expression as the detail.
/// A derived measure binds nothing (it is made of other measures) and says so by having no edge into it.</item>
/// </list>
/// A data source whose connection string cannot be read (a secret that is not there, an address that holds no server or database) is named by itself, so two of them never become one node and nothing joins wrongly; it is said in <paramref name="notes"/>.
/// </summary>
/// <summary>A dashboard, a report or an app instance as the lineage's consumer (plan 18, G12): what it reads, as the registry writes a dependency (<c>semantic-model:sales</c>, <c>entity-model:territories</c>), and the channel it is published in (one node per channel, with the property <c>channel</c>; a dashboard's or report's node is in the implicit deployment of its channel, <c>dbdatakit://&lt;group&gt;~&lt;channel&gt;/&lt;kind&gt;/&lt;name&gt;</c>, and an app instance's, whose name is unique in the group, in the group's).</summary>
public sealed record GatewayConsumer(string Kind, string Name, IReadOnlyList<string> Reads, string Channel = DbDataKit.Dialect.ReleaseChannelNames.Production);

public static class GatewayLineageGraph
{
    /// <summary>
    /// The channel the Gateway serves its semantic models from: the one a publish that names no channel goes to, whose current version <c>PublishedSemanticModels</c> serves. A served model and its members are in that channel's
    /// implicit deployment, as the node its version carries is.
    /// </summary>
    public const string SemanticModelChannel = DefinitionStore.Production;

    /// <summary>The kind of a consumer that is an app instance.</summary>
    public const string AppConsumerKind = DefinitionKindNames.App;

    /// <summary>The property of a consumer's node that names the channel it is published in.</summary>
    public const string ChannelProperty = "channel";

    private static readonly Regex Plain = new(@"^[A-Za-z_][A-Za-z0-9_]*$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <param name="dataSources">The data sources the Gateway serves (its configuration, and what was published to the group), by name.</param>
    /// <param name="models">The semantic models it serves.</param>
    /// <param name="resolve">The connection string of a data source with its secret references resolved (<c>name</c>, as written); a failure is a data source with no address.</param>
    /// <param name="reads">What statements have read (<see cref="TableReadStore.Summaries"/>).</param>
    /// <param name="readers">Whether the names of the readers are told (an administrator's call).</param>
    /// <param name="group">The Gateway group's id: the implicit deployment of every node that belongs to no channel.</param>
    /// <param name="projectOf">The project whose build published the served version of a semantic model (the <c>project</c> of its <c>lineage/design.json</c>), or null when the version carries no node.</param>
    public static LineageGraph Design(string group, IReadOnlyDictionary<string, DataSourceOptions> dataSources, IEnumerable<SemanticModel> models, Func<string, string, string> resolve,
        IReadOnlyList<TableReadSummary> reads, bool readers, List<string>? notes = null, IEnumerable<ServedEntityModel>? entityModels = null, IEnumerable<GatewayConsumer>? consumers = null,
        Func<SemanticModel, string?>? projectOf = null)
    {
        const string servedChannel = SemanticModelChannel;
        var servedModels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var deployment = LineageIdentity.ImplicitDeployment(group);
        var nodes = new Dictionary<string, LineageNode>(StringComparer.Ordinal);
        var edges = new List<LineageEdge>();
        var definitions = new Dictionary<string, ConnectionDefinition?>(StringComparer.OrdinalIgnoreCase);

        ConnectionDefinition? Definition(string source)
        {
            if (definitions.TryGetValue(source, out var known)) return known;
            ConnectionDefinition? made = null;
            if (dataSources.TryGetValue(source, out var options))
            {
                try
                {
                    var text = resolve(source, options.ConnectionString);
                    made = DefinitionOf(source, options, text);
                    // an address with no server and no database names nothing: the data source stands for itself
                    var probe = LineageIdentity.Dataset(made, null, "t");
                    if (probe.Namespace.EndsWith("://", StringComparison.Ordinal) && probe.Name == "t")
                    {
                        notes?.Add($"The data source `{source}` has no server or database in its connection string, so its tables are named by the data source and join with no other product's.");
                        made = Placeholder(source, options);
                    }
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    notes?.Add($"The data source `{source}` has a connection string that cannot be read ({ex.GetType().Name}), so its tables are named by the data source and join with no other product's.");
                    made = Placeholder(source, options);
                }
            }
            return definitions[source] = made;
        }

        string ServingNode(string source)
        {
            var id = LineageIdentity.SuiteObject(deployment, DefinitionKindNames.DataSource, source);
            if (!nodes.ContainsKey(id))
                nodes[id] = new LineageNode(id, NodeKind.Serving, source, UnknownUpstream: false,
                    new Dictionary<string, string> { ["serving"] = DefinitionKindNames.DataSource, ["provider"] = dataSources[source].Provider.ToLowerInvariant(), ["tables"] = "used or modelled" });
            return id;
        }

        string Dataset(string source, string? schema, string table)
        {
            var identity = LineageIdentity.Dataset(Definition(source)!, schema, table).ToString();
            if (!nodes.ContainsKey(identity))
                nodes[identity] = new LineageNode(identity, NodeKind.Dataset, schema is null ? table : $"{schema}.{table}", UnknownUpstream: true, new Dictionary<string, string> { ["connection"] = source });
            return identity;
        }

        // the tables statements read: the data source's summary, observed
        foreach (var read in reads.Where(r => dataSources.ContainsKey(r.DataSource) && Definition(r.DataSource) is not null))
        {
            var id = Dataset(read.DataSource, read.Schema, read.Table);
            var properties = new Dictionary<string, string>(nodes[id].PropertyMap)
            {
                ["reads"] = read.Reads.ToString(CultureInfo.InvariantCulture),
                ["last_read"] = read.LastRead.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
                ["reader_count"] = read.Readers.Count.ToString(CultureInfo.InvariantCulture),
            };
            if (readers) properties["readers"] = string.Join(", ", read.Readers.Take(20));
            nodes[id] = nodes[id] with { Properties = properties };
            edges.Add(new LineageEdge(id, ServingNode(read.DataSource), EdgeKind.Serves, Granularity.Table, Confidence.Observed));
        }

        foreach (var model in models.OrderBy(m => m.Name, StringComparer.Ordinal))
        {
            var project = projectOf?.Invoke(model);
            var served = LineageIdentity.SemanticModel(group, servedChannel, project, model.Name);
            var properties = new Dictionary<string, string> { ["serving"] = DefinitionKindNames.SemanticModel, ["catalog"] = model.Name, ["version"] = model.Version?.ToString(CultureInfo.InvariantCulture) ?? "configured" };
            if (project is not null) properties["project"] = project;
            nodes[served] = new LineageNode(served, NodeKind.Serving, model.Name, UnknownUpstream: false, properties);
            servedModels[model.Name] = served;
            Bind(model, project, served);
        }
        // the entity models the Gateway serves (a Store's): their tables under the identity the Store gives them, so the two servers' graphs meet
        var entityTables = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var served in entityModels ?? [])
        {
            if (!dataSources.ContainsKey(served.DataSource) || Definition(served.DataSource) is not { } definition) { notes?.Add($"The entity model `{served.Model.Name}` is on the data source `{served.DataSource}`, which is not served here, so it has no tables in the graph."); continue; }
            // entity models are served from production only, so the node is in that channel's implicit deployment, as the Runner that runs the model's package names it
            var graph = EntityModelLineage.Design(served.Model, definition, LineageIdentity.ImplicitDeployment(group, DbDataKit.Dialect.ReleaseChannelNames.Production), served.DataSource);
            foreach (var node in graph.Nodes) nodes[node.Id] = nodes.TryGetValue(node.Id, out var known) ? node with { Properties = known.PropertyMap.Concat(node.PropertyMap).GroupBy(p => p.Key).ToDictionary(g => g.Key, g => g.Last().Value) } : node;
            edges.AddRange(graph.Edges);
            entityTables[served.Model.Name] = [.. graph.Nodes.Where(n => n.Kind == NodeKind.Dataset).Select(n => n.Id)];
        }

        // dashboards, reports and app instances read what they depend on: an edge from the model or the tables to the consumer
        foreach (var consumer in consumers ?? [])
        {
            // an app instance's name is unique in the group whatever channel it runs; a dashboard or report has a version per channel, so each is in its channel's implicit deployment
            var id = LineageIdentity.SuiteObject(consumer.Kind == AppConsumerKind ? deployment : LineageIdentity.ImplicitDeployment(group, consumer.Channel), consumer.Kind, consumer.Name);
            var sources = new List<string>();
            foreach (var reference in consumer.Reads)
            {
                // a dependency is written kind:name@version; the version does not change which node it is
                var (kind, name) = reference.Split(':', 2) is [var k, var n] ? (k, n.Split('@')[0]) : ("", reference);
                if (kind == DefinitionKindNames.SemanticModel && servedModels.TryGetValue(name, out var model)) sources.Add(model);
                else if (kind == DefinitionKindNames.EntityModel && entityTables.TryGetValue(name, out var tables)) sources.AddRange(tables);
            }
            if (sources.Count == 0) continue;           // what it reads is not in this graph: nothing to draw, and no consumer node without a flow into it
            nodes[id] = new LineageNode(id, NodeKind.Consumer, consumer.Name, UnknownUpstream: false, new Dictionary<string, string> { ["consumer"] = consumer.Kind, [ChannelProperty] = consumer.Channel });
            foreach (var source in sources.Distinct()) edges.Add(new LineageEdge(source, id, EdgeKind.Reads, Granularity.Table, Confidence.Declared));
        }
        return new LineageGraph(nodes.Values, edges);

        void Bind(SemanticModel model, string? project, string served)
        {
            var json = model.Catalog.Source;
            // the tables of the catalog by name: the serving source, the physical table and the columns' own names for each column
            var tables = new Dictionary<string, (string Source, string? Schema, string Table, Dictionary<string, string> Columns)>(StringComparer.Ordinal);
            foreach (var table in GatewayNodes.Tables(json))
            {
                if (model.Ssas?.ContainsKey(SemanticModel.BaseSource(table.SourceId)) == true) continue;       // an Analysis Services source is not a table of a data source of the Gateway
                var serving = model.ServingSource(table.SourceId);
                if (!dataSources.ContainsKey(serving) || Definition(serving) is null) { notes?.Add($"The model `{model.Name}` reads `{table.SourceId}`, which no data source named `{serving}` serves here, so it has no tables in the graph."); continue; }
                var (schema, tableName) = Split(table.Physical);
                tables[table.Name] = (serving, schema, tableName, table.Columns.ToDictionary(c => c.Key, c => c.Value ?? "", StringComparer.Ordinal));
            }

            void Member(string member, string kind, string table, string column, string? detail)
            {
                if (!tables.TryGetValue(table, out var t)) return;
                var datasetId = Dataset(t.Source, t.Schema, t.Table);
                var memberId = LineageIdentity.SemanticMember(group, servedChannel, project, model.Name, member);
                nodes[memberId] = new LineageNode(memberId, NodeKind.SemanticMember, $"{model.Name}: {member}", UnknownUpstream: false,
                    new Dictionary<string, string> { ["catalog"] = model.Name, ["member"] = member, ["member_kind"] = kind });
                var ds = nodes[datasetId];
                // the table is served by its data source, and by it because the model names it
                edges.Add(new LineageEdge(datasetId, ServingNode(t.Source), EdgeKind.Serves, Granularity.Table, nodes[datasetId].PropertyMap.ContainsKey("reads") ? Confidence.Observed : Confidence.Derived));
                var physicalColumn = t.Columns.TryGetValue(column, out var expression) ? expression : column;
                if (physicalColumn.Length > 0 && Plain.IsMatch(physicalColumn))
                {
                    var columnId = LineageIdentity.Column(Definition(t.Source)!, LineageIdentity.Dataset(Definition(t.Source)!, t.Schema, t.Table), physicalColumn);
                    if (!nodes.ContainsKey(columnId)) nodes[columnId] = new LineageNode(columnId, NodeKind.Column, physicalColumn, UnknownUpstream: true);
                    edges.Add(new LineageEdge(columnId, memberId, EdgeKind.Binds, Granularity.Column, Confidence.Derived, detail));
                }
                else
                    edges.Add(new LineageEdge(datasetId, memberId, EdgeKind.Binds, Granularity.Table, Confidence.Derived, detail ?? (expression is { Length: > 0 } ? expression : null)));
                edges.Add(new LineageEdge(memberId, served, EdgeKind.Serves, Granularity.Table, Confidence.Derived));
                _ = ds;
            }

            foreach (var member in GatewayNodes.Members(json))
                Member(member.Name, member.Kind, member.Table, member.Column, member.Aggregation);
        }
    }

    // the Gateway's own configuration shape as the shared connection type: what lineage reads of it is the server and the database, and a DuckDB file is its path
    private static ConnectionDefinition DefinitionOf(string name, DataSourceOptions options, string connectionString)
    {
        var engine = options.Provider.ToLowerInvariant();
        if (engine == EngineNames.DuckDb)
        {
            var pairs = connectionString.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(p => p.Split('=', 2)).Where(p => p.Length == 2)
                .ToDictionary(p => p[0].Trim().ToLowerInvariant(), p => p[1].Trim(), StringComparer.Ordinal);
            var file = pairs.GetValueOrDefault("data source") ?? pairs.GetValueOrDefault("database") ?? pairs.GetValueOrDefault("filename");
            return new ConnectionDefinition { Name = name, Engine = engine, Address = file is null ? null : new AddressSpec { Database = file } };
        }
        return new ConnectionDefinition { Name = name, Engine = engine, ConnectionString = connectionString };
    }

    /// <summary>The lineage identity of a physical table of a data source (the one <see cref="Design"/> gives it), or null when the data source is not one of these; a connection string that cannot be resolved names the table by the data source.</summary>
    internal static string? DatasetIdentity(IReadOnlyDictionary<string, DataSourceOptions> dataSources, Func<string, string, string> resolve, string source, string physical)
    {
        if (ConnectionOf(dataSources, resolve, source) is not { } definition) return null;
        var (schema, table) = Split(physical);
        return LineageIdentity.Dataset(definition, schema, table).ToString();
    }

    /// <summary>
    /// A data source as lineage identifies it (its engine and address, no secret kept), or null when the Gateway has no data source of that name. A connection string that cannot be resolved, or that names no server or database, gives a placeholder
    /// named by the data source, so its tables join with no other product's.
    /// </summary>
    internal static ConnectionDefinition? ConnectionOf(IReadOnlyDictionary<string, DataSourceOptions> dataSources, Func<string, string, string> resolve, string source)
    {
        if (!dataSources.TryGetValue(source, out var options)) return null;
        try
        {
            var definition = DefinitionOf(source, options, resolve(source, options.ConnectionString));
            var probe = LineageIdentity.Dataset(definition, null, "t");
            return probe.Namespace.EndsWith("://", StringComparison.Ordinal) && probe.Name == "t" ? Placeholder(source, options) : definition;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return Placeholder(source, options); }
    }

    private static ConnectionDefinition Placeholder(string name, DataSourceOptions options) =>
        new() { Name = name, Engine = options.Provider.ToLowerInvariant(), Address = new AddressSpec { Host = "unresolved-" + name } };

    /// <summary>
    /// The newest run of each <c>serves</c> edge that statements used (plan 18, G10b): the last read of the table, laid along the edge from the table to its data source, as a run that succeeded (the Gateway counts statements and not rows, so it
    /// has no row count). Read from the node's <c>last_read</c>; an edge nothing read has no run.
    /// </summary>
    public static IReadOnlyList<EdgeRun> Runs(LineageGraph graph)
    {
        var runs = new List<EdgeRun>();
        foreach (var edge in graph.Edges.Where(e => e.Kind == EdgeKind.Serves && e.Confidence == Confidence.Observed))
            if (graph.Node(edge.From)?.PropertyMap.GetValueOrDefault("last_read") is { } text
                && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var at))
                runs.Add(new EdgeRun(edge.From, edge.To, EdgeKind.Serves, at, RunOutcome.Succeeded));
        return runs;
    }

    /// <summary>A physical table as the catalog writes it (<c>marts.fct_sales</c>, <c>[dbo].[orders]</c>, <c>"S"."T"</c>) as its schema and table.</summary>
    internal static (string? Schema, string Table) Split(string physical) => GatewayNodes.SplitPhysical(physical);
}

/// <summary>
/// <c>GET /api/v1/lineage</c> (plan 18, G08; viewer role): the Gateway's graph in the wire form every server's lineage has (<see cref="LineageJson"/>), so the console joins it with the others. The graph is built on request from the
/// data sources and models in force and the counted reads (<see cref="TableReadStore"/>), which are written first so a read a moment ago is in the answer. An administrator also gets the names of the readers.
/// </summary>
public sealed class GatewayLineage(Func<GatewayOptions> options, Func<IEnumerable<SemanticModel>> models, Func<IEnumerable<ServedEntityModel>> entityModels, Func<IEnumerable<GatewayConsumer>> consumers, Func<string, string, string> resolve, TableReadRecorder recorder, TableReadStore reads, string group,
    Func<IEnumerable<GatewayNodeFile>>? nodeFiles = null)
{
    public const string Route = GatewayManagement.Prefix + "/lineage";

    public static bool Handles(string route) => route == Route;

    public ManagementResult Handle(string method, ManagementCaller caller)
    {
        if (method != "GET") return ManagementResult.Problem(405, "The lineage is read, not written.");
        // a caller with the Publisher role (the console, or a peer the policy lets read lineage) reads it too: Build's plan and the Store's contract step ask it before a column goes (plan 21 CH06); reader names stay the administrator's
        if (!caller.Holds(ServerRole.Viewer) && !caller.Holds(ServerRole.Publisher)) return ManagementResult.Problem(403, "This call needs the viewer or publisher role.");
        try
        {
            var files = Files();
            var graph = Build(caller.Holds(ServerRole.Admin), files, out var notes);
            var body = LineageJson.Write(graph);
            body["runs"] = LineageJson.WriteRuns(GatewayLineageGraph.Runs(graph));
            var definitions = Definitions(files, notes);
            if (definitions.Count > 0) body["definitions"] = LineageJson.WriteDefinitions(definitions);
            if (notes.Count > 0) body["problems"] = new JsonArray([.. notes.Select(n => (JsonNode)JsonValue.Create(n)!)]);
            return ManagementResult.Ok(body);
        }
        catch (LineageGraphException ex) { return ManagementResult.Problem(500, $"The Gateway's lineage cannot be built: {ex.Message}"); }
    }

    /// <summary>The graph, for the command line's and the console's use alike.</summary>
    public LineageGraph Build(bool readers, out List<string> notes) => Build(readers, Files(), out notes);

    // the graph with each served semantic model named in the project its version's node gives
    private LineageGraph Build(bool readers, IReadOnlyList<GatewayNodeFile> files, out List<string> notes)
    {
        recorder.Flush();
        notes = [];
        var projects = GatewayDefinitionNodes.ServedProjects(files, GatewayLineageGraph.SemanticModelChannel);
        return GatewayLineageGraph.Design(group, options().DataSources, models(), resolve, reads.Summaries(), readers, notes, entityModels(), consumers(),
            model => model.Version is { } version && projects.TryGetValue(model.Name, out var served) && served.Version == version ? served.Project : null);
    }

    /// <summary>
    /// The nodes of the semantic models, pages and apps each channel serves, from the <c>lineage/design.json</c> their active versions carry (<see cref="GatewayDefinitionNodes"/>), with each slot named by the data source of the same name.
    /// What cannot be read is said in <paramref name="notes"/>.
    /// </summary>
    public IReadOnlyList<DependencyNode> Definitions(List<string> notes) => Definitions(Files(), notes);

    private IReadOnlyList<DependencyNode> Definitions(IReadOnlyList<GatewayNodeFile> files, List<string> notes) =>
        files.Count == 0 ? [] : GatewayDefinitionNodes.Served(group, files, options().DataSources, resolve, notes);

    private IReadOnlyList<GatewayNodeFile> Files() => nodeFiles is null ? [] : [.. nodeFiles()];
}
