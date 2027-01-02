using System.Globalization;
using DbDataKit.Lineage;
using DbDataKit.Monitoring;
using DbDataKit.Runner.Scheduler;
using DbDataKit.State;

namespace DbDataKit.Runner.Deployments;

/// <summary>
/// The deployment lineage of one runner group (plan 28c E24, ED18; plan 18 section 3): what the <c>definitions</c> module and the runner module already hold, laid out as nodes and edges of the plan 18 graph
/// (<see cref="DeploymentIds"/> says the shape): for every package of kind <c>integration</c>, its versions, the channels with their active, previous and staged version and the latest activate, switch or rollback
/// (who, when), the runner instances with the version they report in each channel and whether it is ready, active, preparing or failed, the runtime each runs on (its software version, the module versions beside it), and the
/// newest runs, each joined to the version it names. Nothing is stored: the graph is read from the state every time, so it is never behind what the runner knows.
/// </summary>
public static class RunnerDeploymentLineage
{
    /// <summary>The newest runs of a package that are laid in the graph.</summary>
    public const int RunsPerPackage = 25;

    /// <summary>The events that move what a channel serves: a publish that serves at once, an activation, a switch, a rollback, a retire (a stage does not).</summary>
    private static readonly string[] ChangesOfTheServingVersion = ["publish", "activate", "switch", "rollback", "retire"];

    /// <param name="state">The group's state database.</param>
    /// <param name="groupInstance">The group's instance id (<c>runner-&lt;guid&gt;</c>), the start of every id of the graph, so that two groups of one name never share a node.</param>
    /// <param name="group">The runner group's name, which the group's nodes show.</param>
    /// <param name="lease">How long after its last heartbeat an instance is live.</param>
    /// <param name="runsPerPackage">How many of the newest runs of each package are laid in the graph.</param>
    public static LineageGraph Build(StateDatabase state, string groupInstance, string group, TimeSpan lease, int runsPerPackage = RunsPerPackage) => BuildWithProblems(state, groupInstance, group, lease, runsPerPackage).Graph;

    /// <summary>
    /// <see cref="Build"/> and what was left out, in words (plan 27a IX12): the outside systems the tasks of the packages reported reading and writing (<see cref="OutsideSystems"/>), as nodes beside the deployment, and a task whose systems
    /// would make data flow in a circle with another's, which the graph refuses and this names instead of failing the whole graph.
    /// </summary>
    public static (LineageGraph Graph, List<string> Problems) BuildWithProblems(StateDatabase state, string groupInstance, string group, TimeSpan lease, int runsPerPackage = RunsPerPackage)
    {
        var (graph, problems, _, _) = BuildWithDesign(state, groupInstance, group, lease, null, runsPerPackage);
        return (graph, problems);
    }

    /// <summary>
    /// <see cref="BuildWithProblems"/> and the design lineage of the packages (plan 18 G18): for each channel's active version of a package that carries <see cref="PackageLineage.Path"/> (Build's models and column edges, Sync's
    /// replications), its graph, with a table named by its slot named by the connection the channel binds (<paramref name="connectionOf"/> finds the runner's connection by name; null names them by the slot), joined with the deployment;
    /// the nodes of the dependency graph the file describes, each in the channel's implicit deployment and naming its tables as the graph does, so two definitions meet where their resolved table ids are the same and nowhere else;
    /// and the runs along it: the newest run of a task that reported writing a table, laid on the edges into the table and its columns. A package whose graph does not read, or would close a circle, is left out and named in the problems.
    /// </summary>
    public static (LineageGraph Graph, List<string> Problems, IReadOnlyList<EdgeRun> Runs, IReadOnlyList<DependencyNode> Nodes) BuildWithDesign(StateDatabase state, string groupInstance, string group, TimeSpan lease, Func<string, DbDataKit.Connections.ConnectionDefinition?>? connectionOf, int runsPerPackage = RunsPerPackage,
        Func<DbDataKit.Dialect.ReleaseChannelList>? channels = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(groupInstance);
        ArgumentException.ThrowIfNullOrWhiteSpace(group);
        var publisher = new DefinitionPublisher(state, RunnerPackages.Kinds(), null, "runner") { ReleaseChannels = channels ?? (() => DbDataKit.Dialect.ReleaseChannelList.Default) };
        var registered = new RunnerInstances(state);
        var runs = new RunStore(state, RunnerNames.EngineService);
        var kind = DefinitionVersionSource.Kind;

        var nodes = new Dictionary<string, LineageNode>(StringComparer.Ordinal);
        var edges = new List<LineageEdge>();
        var packages = new HashSet<string>(StringComparer.Ordinal);

        LineageNode Put(string id, string name, string type, params (string Key, string? Value)[] properties)
        {
            var map = new Dictionary<string, string>(StringComparer.Ordinal) { [DeploymentProperties.Type] = type };
            foreach (var (key, value) in properties)
                if (!string.IsNullOrEmpty(value)) map[key] = value;
            return nodes[id] = new LineageNode(id, NodeKind.Deployment, name, false, map);
        }

        string Time(DateTimeOffset at) => at.UtcDateTime.ToString("O", CultureInfo.InvariantCulture);

        // the group, and every instance of it with the runtime it runs on
        var groupId = DeploymentIds.Group(groupInstance);
        Put(groupId, group, DeploymentTypes.Group, (DeploymentProperties.Group, group));
        var known = registered.ListAll();
        var liveIds = registered.ListLive(lease).Select(i => i.Id).ToHashSet();
        foreach (var instance in known)
        {
            var id = DeploymentIds.Instance(groupInstance, instance.Id.ToString());
            var runtime = instance.SoftwareVersion ?? instance.Version;
            var modules = ModuleVersionText.Parse(instance.ModuleVersions);
            Put(id, instance.Host, DeploymentTypes.Instance, (DeploymentProperties.InstanceId, instance.Id.ToString()), (DeploymentProperties.Group, group), (DeploymentProperties.Host, instance.Host),
                (DeploymentProperties.RunnerVersion, instance.Version), (DeploymentProperties.Runtime, runtime), (DeploymentProperties.Live, liveIds.Contains(instance.Id) ? "true" : "false"),
                (DeploymentProperties.Modules, modules is null ? null : string.Join(",", modules.OrderBy(m => m.Key, StringComparer.Ordinal).Select(m => $"{m.Key}={m.Value}"))));
            edges.Add(new LineageEdge(groupId, id, EdgeKind.Deploys, Granularity.Table, Confidence.Observed, "member"));
            if (!string.IsNullOrEmpty(runtime))
            {
                var runtimeId = DeploymentIds.Runtime(groupInstance, runtime);
                Put(runtimeId, $"runtime {runtime}", DeploymentTypes.Runtime, (DeploymentProperties.Version, runtime), (DeploymentProperties.Group, group));
                edges.Add(new LineageEdge(runtimeId, id, EdgeKind.Deploys, Granularity.Table, Confidence.Observed, "runs on"));
            }
        }

        foreach (var name in publisher.Names(kind))
        {
            var packageId = DeploymentIds.Package(groupInstance, kind, name);
            packages.Add(name);
            Put(packageId, name, DeploymentTypes.Package, (DeploymentProperties.Kind, kind), (DeploymentProperties.Name, name), (DeploymentProperties.Group, group));
            var events = publisher.EventsOf(kind, name, 200);

            string VersionNode(int version)
            {
                var id = DeploymentIds.Version(groupInstance, kind, name, version);
                if (nodes.ContainsKey(id)) return id;
                var published = events.Where(e => e.Version == version && e.Action is "publish" or "stage").OrderBy(e => e.Id).FirstOrDefault();
                Put(id, $"{name} v{version}", DeploymentTypes.Version, (DeploymentProperties.Kind, kind), (DeploymentProperties.Name, name), (DeploymentProperties.Version, version.ToString(CultureInfo.InvariantCulture)),
                    (DeploymentProperties.Group, group), (DeploymentProperties.PublishedBy, published?.ActorId), (DeploymentProperties.PublishedAt, published is null ? null : Time(published.At)));
                edges.Add(new LineageEdge(packageId, id, EdgeKind.Deploys, Granularity.Table, Confidence.Declared, "version"));
                return id;
            }

            foreach (var head in publisher.HeadsOf(kind, name))
            {
                var channelId = DeploymentIds.Channel(groupInstance, kind, name, head.Channel);
                var channelEvents = events.Where(e => e.Channel == head.Channel).ToList();
                var last = channelEvents.FirstOrDefault(e => ChangesOfTheServingVersion.Contains(e.Action));
                var history = string.Join("; ", channelEvents.Take(5).Select(e => $"{Time(e.At)} {e.Action} v{e.Version} by {e.ActorId}"));
                Put(channelId, $"{name} on {head.Channel}", DeploymentTypes.Channel, (DeploymentProperties.Kind, kind), (DeploymentProperties.Name, name), (DeploymentProperties.Channel, head.Channel), (DeploymentProperties.Group, group),
                    (DeploymentProperties.Active, head.Active?.ToString(CultureInfo.InvariantCulture)), (DeploymentProperties.Previous, head.Previous?.ToString(CultureInfo.InvariantCulture)), (DeploymentProperties.Staged, head.Staged?.ToString(CultureInfo.InvariantCulture)),
                    (DeploymentProperties.LastEvent, last?.Action), (DeploymentProperties.LastBy, last?.ActorId), (DeploymentProperties.LastAt, last is null ? null : Time(last.At)), (DeploymentProperties.History, history));
                foreach (var (version, role) in new[] { (head.Active, "active"), (head.Previous, "previous"), (head.Staged, "staged") })
                    if (version is { } v) edges.Add(new LineageEdge(VersionNode(v), channelId, EdgeKind.Deploys, Granularity.Table, Confidence.Declared, role));

                foreach (var status in publisher.Status.List(kind, name, head.Channel))
                {
                    var instanceId = DeploymentIds.Instance(groupInstance, status.Instance);
                    if (!nodes.ContainsKey(instanceId))      // an instance that reported and is no longer registered
                    {
                        Put(instanceId, status.Instance, DeploymentTypes.Instance, (DeploymentProperties.InstanceId, status.Instance), (DeploymentProperties.Group, group), (DeploymentProperties.Live, "false"));
                        edges.Add(new LineageEdge(groupId, instanceId, EdgeKind.Deploys, Granularity.Table, Confidence.Observed, "member"));
                    }
                    edges.Add(new LineageEdge(channelId, instanceId, EdgeKind.Deploys, Granularity.Table, Confidence.Observed, new DeploymentDetail(status.Version, status.State, status.At, status.Error, status.Gone).Format()));
                }
            }

            // a run names the version it ran (its package_version): join it to that version
            foreach (var stored in runs.Read(new RunQuery(RunnerNames.EngineService, Package: name, Limit: runsPerPackage)))
            {
                if (!int.TryParse(stored.PackageVersion, NumberStyles.None, CultureInfo.InvariantCulture, out var version)) continue;
                var runId = DeploymentIds.Run(groupInstance, stored.Id.ToString());
                nodes[runId] = new LineageNode(runId, NodeKind.Job, stored.Run.JobId, false, new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    [DeploymentProperties.Type] = DeploymentTypes.Run, [DeploymentProperties.Name] = name, [DeploymentProperties.Version] = version.ToString(CultureInfo.InvariantCulture),
                    [DeploymentProperties.Channel] = stored.Channel ?? "", [DeploymentProperties.Outcome] = stored.Run.Outcome.ToString(), [DeploymentProperties.StartedAt] = Time(stored.Run.Started), [DeploymentProperties.Task] = stored.Run.JobId,
                });
                edges.Add(new LineageEdge(VersionNode(version), runId, EdgeKind.Runs, Granularity.Table, Confidence.Observed, stored.Channel));
            }
        }

        var problems = new List<string>();
        var taskLineage = Current(new TaskLineageStore(state).Read(), problems, key => TaskDeployments.Describe(state, key));
        var graph = OutsideSystems(new LineageGraph(nodes.Values, edges), taskLineage, groupInstance, kind, packages, problems);
        var (designed, definitions) = PackageDesigns(graph, state, publisher, groupInstance, kind, packages, connectionOf, problems);
        return (designed, problems, DesignRuns(designed, state, taskLineage, packages), definitions);
    }

    /// <summary>
    /// Lays beside <paramref name="graph"/> the design lineage each package's active versions carry (<see cref="PackageLineage"/>): one graph per channel that serves a version with the file, its slots named by what that channel binds them to.
    /// </summary>
    private static (LineageGraph Graph, IReadOnlyList<DependencyNode> Nodes) PackageDesigns(LineageGraph graph, StateDatabase state, DefinitionPublisher publisher, string groupInstance, string kind, IEnumerable<string> packages, Func<string, DbDataKit.Connections.ConnectionDefinition?>? connectionOf, List<string> problems)
    {
        var definitions = new List<DependencyNode>();
        foreach (var (name, channel, version, design, nodes) in ActiveDesigns(state, publisher, groupInstance, kind, packages, connectionOf, problems))
        {
            try { graph = LineageGraph.Merge([graph, design]); }
            catch (LineageGraphException ex) // recovery: a package whose graph would close a circle is left out of the group's graph and named in the problems
            {
                problems.Add($"The design lineage of {name} v{version} on {channel} is left out: {ex.Message}");
                continue;
            }
            definitions.AddRange(nodes);
        }
        return (graph, definitions);
    }

    /// <summary>
    /// The design lineage of each channel's active version of each of <paramref name="packages"/> that carries <see cref="PackageLineage.Path"/>, resolved in that channel (<see cref="ResolveDesign"/>). A file that does not read is named in
    /// <paramref name="problems"/> and left out.
    /// </summary>
    public static IEnumerable<(string Package, string Channel, int Version, LineageGraph Graph, IReadOnlyList<DependencyNode> Nodes)> ActiveDesigns(StateDatabase state, DefinitionPublisher publisher, string groupInstance, string kind,
        IEnumerable<string> packages, Func<string, DbDataKit.Connections.ConnectionDefinition?>? connectionOf, List<string> problems)
    {
        foreach (var name in packages.Order(StringComparer.Ordinal))
            foreach (var head in publisher.HeadsOf(kind, name).OrderBy(h => h.Channel, StringComparer.Ordinal))
            {
                if (head.Active is not { } version) continue;
                if (VersionDesign(state, publisher, groupInstance, kind, name, head.Channel, version, connectionOf, problems) is { } resolved)
                    yield return (name, head.Channel, version, resolved.Graph, resolved.Nodes);
            }
    }

    /// <summary>The design lineage of a stored version of a package as <paramref name="channel"/> would serve it; null when the version carries no <see cref="PackageLineage.Path"/> or it does not read (named in <paramref name="problems"/>).</summary>
    public static (LineageGraph Graph, IReadOnlyList<DependencyNode> Nodes)? VersionDesign(StateDatabase state, DefinitionPublisher publisher, string groupInstance, string kind, string name, string channel, int version,
        Func<string, DbDataKit.Connections.ConnectionDefinition?>? connectionOf, List<string> problems)
    {
        if (publisher.Artifacts(kind, name, version).FirstOrDefault(a => a.Path == PackageLineage.Path) is not { PayloadId: { } payload }) return null;
        var where = $"{name} v{version} on {channel}";
        string text;
        try
        {
            using var reader = new StreamReader(new PayloadStore(state).OpenRead(payload));
            text = reader.ReadToEnd();
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException) // recovery: a file that cannot be read is left out and named in the problems, as a file that does not read is
        {
            problems.Add($"The design lineage of {where} is left out: {ex.Message}");
            return null;
        }
        return ResolveDesign(state, publisher, groupInstance, kind, name, channel, new DefinitionStore(state).Get(kind, name, version)?.Content, text, where, connectionOf, problems);
    }

    /// <summary>
    /// The design lineage <paramref name="text"/> of a package whose manifest is <paramref name="manifest"/>, resolved as <paramref name="channel"/> serves it: a table of a slot is named by the connection the channel binds to the slot
    /// (<paramref name="connectionOf"/> finds the runner's connection by name; a read slot the channel leaves unbound is read through its production channel's binding, as a run does), and each node takes its id in the channel's implicit
    /// deployment. A file that does not read is null and named in <paramref name="problems"/>, with <paramref name="where"/>.
    /// </summary>
    public static (LineageGraph Graph, IReadOnlyList<DependencyNode> Nodes)? ResolveDesign(StateDatabase state, DefinitionPublisher publisher, string groupInstance, string kind, string name, string channel, string? manifest, string text, string where,
        Func<string, DbDataKit.Connections.ConnectionDefinition?>? connectionOf, List<string> problems)
    {
        try
        {
            var bound = publisher.Bindings(channel, kind, name).ToDictionary(b => b.Slot, b => b.BoundTo, StringComparer.Ordinal);
            // a read slot the channel leaves unbound is read through its production channel's binding, as a run of the version does
            if (manifest is not null)
                foreach (var slot in publisher.ResolveSlots(kind, name, channel, manifest).Where(r => r.Source == SlotSource.Inherited))
                    bound[slot.Slot] = slot.BoundTo!;
            var slotProblems = new List<string>();
            var (read, descriptions) = PackageLineage.ReadDocument(text, $"{PackageLineage.Path} of {where}");
            var (design, nodes) = PackageLineage.ResolveNodes(read, descriptions,
                slot => connectionOf is not null && bound.TryGetValue(slot, out var connection) ? Find(connectionOf, connection) : null, slotProblems, LineageIdentity.ImplicitDeployment(groupInstance, channel), name);
            problems.AddRange(slotProblems.Select(p => $"{where}: {p}"));
            return (design, nodes);
        }
        catch (Exception ex) when (ex is LineageGraphException or IOException or InvalidOperationException) // recovery: the caller's graph and check go on without this package's design, which the problems name
        {
            problems.Add($"The design lineage of {where} is left out: {ex.Message}");
            return null;
        }

        static DbDataKit.Connections.ConnectionDefinition? Find(Func<string, DbDataKit.Connections.ConnectionDefinition?> connectionOf, string connection)
        {
            try { return connectionOf(connection); }
            catch (InvalidDataException) { return null; } // recovery: a connection whose file does not read names no table, so the slot's tables keep its name
        }
    }

    /// <summary>The newest run of each task that reported writing a table of the graph, laid along the edges into it (<see cref="PackageLineage.Runs"/>); a run that has not ended is not laid.</summary>
    private static IReadOnlyList<EdgeRun> DesignRuns(LineageGraph graph, StateDatabase state, IReadOnlyList<TaskLineageRow> rows, IReadOnlySet<string> packages)
    {
        var runs = new RunStore(state, RunnerNames.EngineService);
        var ended = new Dictionary<Guid, (DateTimeOffset At, DbDataKit.Lineage.RunOutcome Outcome)?>();
        var written = new List<(string, DateTimeOffset, DbDataKit.Lineage.RunOutcome)>();
        foreach (var row in rows.Where(r => r.Direction == TaskLineageRow.Writes && r.LastRun is not null && packages.Contains(r.Package) && graph.Node(r.Name) is not null))
        {
            var id = row.LastRun!.Value;
            if (!ended.TryGetValue(id, out var run))
                ended[id] = run = runs.Get(id) is { Run.Finished: { } at } stored && stored.Run.Outcome != DbDataKit.Monitoring.RunOutcome.Running
                    ? (at, stored.Run.Outcome == DbDataKit.Monitoring.RunOutcome.Succeeded ? DbDataKit.Lineage.RunOutcome.Succeeded : DbDataKit.Lineage.RunOutcome.Failed)
                    : null;
            if (run is { } r) written.Add((row.Name, r.At, r.Outcome));
        }
        return PackageLineage.Runs(graph, written);
    }

    /// <summary>
    /// The kept task lineage without the records that name an id of the retired scheme <c>suite://</c>: each is refused, named in <paramref name="problems"/> by its package, task, the deployment (as <paramref name="describe"/> names it) and direction, and laid nowhere.
    /// </summary>
    public static IReadOnlyList<TaskLineageRow> Current(IReadOnlyList<TaskLineageRow> rows, List<string> problems, Func<string, string> describe)
    {
        var kept = new List<TaskLineageRow>(rows.Count);
        foreach (var row in rows)
        {
            if (DbDataKit.Dialect.LineageSchemes.IsRetired(row.Name))
                problems.Add(DbDataKit.Dialect.LineageSchemes.RetiredRefusal($"The task lineage record of task '{row.Package}/{row.Task}' in {describe(row.Deployment)} ({row.Direction})", row.Name) + " It is left out.");
            else kept.Add(row);
        }
        return kept;
    }

    /// <summary>The prefix of a lineage line that names an outside system: <c>external://&lt;kind&gt;/&lt;name&gt;</c> (<see cref="LineageIdentity.ExternalSystem"/>).</summary>
    public const string ExternalPrefix = "external://";

    /// <summary>
    /// Lays the outside systems the tasks reported beside <paramref name="deployment"/> (plan 27a IX12): for each task of a package that is still deployed, a job node (under its package, an edge <c>deploys</c> with the detail <c>task</c>) and
    /// an <c>external_system</c> node for every <c>external://kind/name</c> line it read from or wrote to (<see cref="ExternalSystemLineage"/>); a rerun names the same ids and adds nothing. Lines that are not outside systems (a task's own name for a table)
    /// are not nodes. A task whose systems would close a circle with the others is left out and named in <paramref name="problems"/>.
    /// </summary>
    public static LineageGraph OutsideSystems(LineageGraph deployment, IReadOnlyList<TaskLineageRow> rows, string groupInstance, string kind, IReadOnlySet<string> packages, List<string> problems)
    {
        var graph = deployment;
        foreach (var task in rows.Where(r => packages.Contains(r.Package)).GroupBy(r => (r.Package, r.Task)).OrderBy(g => g.Key.Package, StringComparer.Ordinal).ThenBy(g => g.Key.Task, StringComparer.Ordinal))
        {
            ExternalTouch? Parse(string name)
            {
                if (!name.StartsWith(ExternalPrefix, StringComparison.Ordinal)) return null;
                var rest = name[ExternalPrefix.Length..];
                var slash = rest.IndexOf('/');
                return slash > 0 && slash < rest.Length - 1 ? new ExternalTouch(rest[..slash], rest[(slash + 1)..]) : null;
            }

            var reads = task.Where(r => r.Direction == TaskLineageRow.Reads).Select(r => Parse(r.Name)).OfType<ExternalTouch>().Distinct().ToList();
            var writes = task.Where(r => r.Direction == TaskLineageRow.Writes).Select(r => Parse(r.Name)).OfType<ExternalTouch>().Distinct().ToList();
            if (reads.Count == 0 && writes.Count == 0) continue;
            var label = $"{task.Key.Package}/{task.Key.Task}";
            try
            {
                var systems = ExternalSystemLineage.Design(groupInstance, task.Key.Package, task.Key.Task, reads, writes);
                var jobId = ExternalSystemLineage.TaskId(groupInstance, task.Key.Package, task.Key.Task);
                var packageId = DeploymentIds.Package(groupInstance, kind, task.Key.Package);
                var attach = new LineageGraph([deployment.Node(packageId)!, systems.Node(jobId)!], [new LineageEdge(packageId, jobId, EdgeKind.Deploys, Granularity.Table, Confidence.Declared, "task")]);
                graph = LineageGraph.Merge([graph, systems, attach]);
            }
            catch (LineageGraphException ex)
            {
                problems.Add($"The outside systems of task '{label}' are left out: {ex.Message}");
            }
        }

        return graph;
    }
}
