using DbDataKit.Apps;
using DbDataKit.Connections;
using DbDataKit.DataModel;
using DbDataKit.Lineage;
using DbDataKit.State;
using ReleaseChannelNames = DbDataKit.Dialect.ReleaseChannelNames;

namespace DbDataGateway.Server.Management;

/// <summary>The <c>lineage/design.json</c> (<see cref="PackageLineage.Path"/>) of a version a channel serves: its channel, kind, name, version and text.</summary>
public sealed record GatewayNodeFile(string Channel, string Kind, string Name, int Version, string Text);

/// <summary>
/// The nodes of the dependency graph that the Gateway group serves: the semantic models, pages (dashboards and reports) and apps published to it, each described by the Workspace's build in the <c>lineage/design.json</c> its version carries
/// (<see cref="GatewayNodes"/>). A node is named in its channel's implicit deployment, <c>dbdatakit://&lt;group&gt;~&lt;channel&gt;/&lt;kind&gt;/&lt;project&gt;/&lt;name&gt;</c>, as a Runner names the nodes of its packages.
/// Design: docs/lineage.md#nodes-of-what-a-gateway-serves
/// </summary>
public static class GatewayDefinitionNodes
{
    /// <summary>The kinds whose versions carry a node.</summary>
    public static IReadOnlyList<string> Kinds { get; } = [DefinitionKindNames.SemanticModel, DefinitionKindNames.Page, DefinitionKindNames.App];

    /// <summary>
    /// The files of the versions each channel serves. A semantic model's and a page's file is among the version's files; an app's version is one package of its manifest and files (<see cref="AppPackage"/>), and the file is one of them.
    /// A version without the file (published before its build wrote one) has no node.
    /// </summary>
    public static IReadOnlyList<GatewayNodeFile> Files(StateDatabase state)
    {
        var store = new DefinitionStore(state);
        var publisher = new DefinitionPublisher(state, null);
        var payloads = new PayloadStore(state);
        var files = new List<GatewayNodeFile>();
        foreach (var kind in Kinds)
            foreach (var channel in store.ChannelsOfKind(kind))
                foreach (var version in store.CurrentOfKind(kind, channel))
                {
                    string? text = null;
                    if (kind == DefinitionKindNames.App)
                    {
                        try { text = AppPackage.Parse(version.Content).Files.TryGetValue(PackageLineage.Path, out var bytes) ? System.Text.Encoding.UTF8.GetString(bytes) : null; }
                        catch (AppPackageException) { /* recovery: a damaged package is the app's own refusal where it is served; it has no node */ }
                    }
                    else if (publisher.Artifacts(kind, version.Name, version.Version).FirstOrDefault(a => a.Path == PackageLineage.Path) is { } artifact)
                    {
                        using var reader = new StreamReader(payloads.OpenRead(artifact.PayloadId));
                        text = reader.ReadToEnd();
                    }
                    if (text is not null) files.Add(new GatewayNodeFile(channel, kind, version.Name, version.Version, text));
                }
        return files;
    }

    /// <summary>
    /// The project and version of each semantic model <paramref name="channel"/> serves with a node, by the model's name: the Gateway's graph names the model it serves by that project (<see cref="LineageIdentity.SemanticModel"/>), so
    /// the graph and <c>definitions</c> give the model one id. A file that does not read gives no project here; <see cref="Resolve"/> says why.
    /// </summary>
    public static IReadOnlyDictionary<string, (int Version, string Project)> ServedProjects(IEnumerable<GatewayNodeFile> files, string channel)
    {
        var projects = new Dictionary<string, (int Version, string Project)>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in files.Where(f => f.Kind == DefinitionKindNames.SemanticModel && string.Equals(f.Channel, channel, StringComparison.Ordinal)))
        {
            try
            {
                var (_, nodes) = PackageLineage.ReadDocument(file.Text, $"{PackageLineage.Path} of the semantic model {file.Name} v{file.Version}");
                if (nodes.FirstOrDefault(n => n.Key.Kind == DefinitionKindNames.SemanticModel) is { } node) projects[file.Name] = (file.Version, node.Key.Project);
            }
            catch (LineageGraphException)
            {
                // recovery: the model is named without a project, and Resolve reports the file that does not read
            }
        }
        return projects;
    }

    /// <summary>
    /// The nodes <paramref name="files"/> describe as the Gateway group serves them: each slot is the data source of the same name (<see cref="ServingSlots.DataSourceOf"/>), named as the graph names that data source's tables
    /// (<see cref="GatewayLineageGraph.ConnectionOf"/>, with <paramref name="resolve"/> reading its connection string).
    /// </summary>
    public static IReadOnlyList<DependencyNode> Served(string group, IEnumerable<GatewayNodeFile> files, IReadOnlyDictionary<string, Configuration.DataSourceOptions> dataSources, Func<string, string, string> resolve, List<string> problems) =>
        Resolve(group, files, slot => ServingSlots.DataSourceOf(slot, dataSources.Keys) is { } source ? GatewayLineageGraph.ConnectionOf(dataSources, resolve, source) : null, problems);

    /// <summary>The scope a table of a slot the group has no data source for is named in (<see cref="PackageLineage.UnboundSlotHost"/>): the definition, <c>&lt;kind&gt;.&lt;name&gt;</c>, such as <c>semantic-model.sales</c>.</summary>
    public static string UnboundScope(string kind, string name) => $"{kind}.{name}";

    /// <summary>
    /// The nodes the files describe, named in <paramref name="group"/>'s implicit deployment of each file's channel. A table of a slot is named by the data source <paramref name="dataSourceOfSlot"/> gives for it (the one of the slot's
    /// name, <see cref="ServingSlots.DataSourceOf"/>). What a node reads of the Gateway by definition name (<see cref="GatewayNodes.DefinitionReference"/>) is named by the node it is: a semantic model by the model of that name in the same
    /// channel, whose name is unique there (<see cref="LineageIdentity.SemanticModel"/>, with no project when its version carries no node); an entity model by the node of its model package in production, where the Gateway serves entity models.
    /// A file that cannot be read is left out and said in <paramref name="problems"/>.
    /// </summary>
    public static IReadOnlyList<DependencyNode> Resolve(string group, IEnumerable<GatewayNodeFile> files, Func<string, ConnectionDefinition?> dataSourceOfSlot, List<string> problems)
    {
        var resolved = new List<(string Channel, DependencyNode Node)>();
        foreach (var file in files.OrderBy(f => f.Channel, StringComparer.Ordinal).ThenBy(f => f.Kind, StringComparer.Ordinal).ThenBy(f => f.Name, StringComparer.Ordinal))
        {
            var where = $"the {file.Kind} {file.Name} v{file.Version} on {file.Channel}";
            try
            {
                var (graph, descriptions) = PackageLineage.ReadDocument(file.Text, $"{PackageLineage.Path} of {where}");
                var slotProblems = new List<string>();
                var (_, nodes) = PackageLineage.ResolveNodes(graph, descriptions, dataSourceOfSlot, slotProblems, LineageIdentity.ImplicitDeployment(group, file.Channel), UnboundScope(file.Kind, file.Name));
                resolved.AddRange(nodes.Select(n => (file.Channel, n)));
                problems.AddRange(slotProblems.Select(p => $"{where}: {p}"));
            }
            catch (LineageGraphException ex)
            {
                // recovery: one version's file that does not read leaves that node out, says why, and the rest of the graph is served
                problems.Add($"The lineage of {where} is left out: {ex.Message}");
            }
        }

        var semanticModels = resolved.Where(r => r.Node.Node.Key.Kind == DefinitionKindNames.SemanticModel)
            .GroupBy(r => (r.Channel, r.Node.Node.Key.Name)).ToDictionary(g => g.Key, g => g.First().Node.Id);
        string Name(string channel, string reference)
        {
            if (!GatewayNodes.TryDefinitionReference(reference, out var kind, out var name)) return reference;
            return kind switch
            {
                DefinitionKindNames.SemanticModel => semanticModels.GetValueOrDefault((channel, name)) ?? LineageIdentity.SemanticModel(group, channel, null, name),
                DefinitionKindNames.EntityModel => LineageIdentity.SuiteObject(LineageIdentity.ImplicitDeployment(group, ReleaseChannelNames.Production), kind, ModelPackage.NameOf(name), name),
                _ => reference,
            };
        }
        return [.. resolved.Select(r => r.Node with
        {
            Node = r.Node.Node with
            {
                ReadsEntityModels = [.. r.Node.Node.EntityModelReads.Select(m => m with { Model = Name(r.Channel, m.Model) })],
                WritesEntityModels = [.. r.Node.Node.EntityModelWrites.Select(m => m with { Model = Name(r.Channel, m.Model) })],
            },
        })];
    }
}
