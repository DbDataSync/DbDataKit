using DbDataKit.Lineage;
using DbDataKit.State;

namespace DbDataKit.Runner.Deployments;

/// <summary>
/// What the compatibility check found for one move of a package into a channel: the package's nodes as the channel serves them now (<see cref="Before"/>) and as they would serve after the move (<see cref="After"/>), the findings
/// against the nodes of every channel the group serves, and what could not be read. <see cref="Described"/> is false when the version that would serve carries no node description, so nothing was checked.
/// </summary>
public sealed record CompatibilityAnswer(IReadOnlyList<DependencyNode> Before, IReadOnlyList<DependencyNode> After, IReadOnlyList<CompatibilityFinding> Findings, IReadOnlyList<string> Problems, bool Described)
{
    public static readonly CompatibilityAnswer Nothing = new([], [], [], [], false);
}

/// <summary>
/// The compatibility check as a Runner group runs it (<see cref="CompatibilityCheck"/>): before a version of a package serves in a channel, its nodes are compared with the nodes of the version the channel serves now, and the readers are
/// the nodes of the active version of every package in every channel of the group, the package's own nodes in that channel left out. Every node is resolved as its channel serves it, so a reader meets the package's table only where
/// both name one resolved table id.
/// Design: docs/lineage.md#the-compatibility-check
/// </summary>
public static class RunnerCompatibility
{
    /// <summary>
    /// The check of <paramref name="name"/> moving into <paramref name="channel"/>, with the design lineage <paramref name="lineage"/> (the text of <see cref="PackageLineage.Path"/> of the version that would serve; null when it has none)
    /// and its manifest <paramref name="manifest"/>.
    /// </summary>
    public static CompatibilityAnswer Check(StateDatabase state, DefinitionPublisher publisher, string groupInstance, string name, string channel, string? manifest, string? lineage, string candidate,
        Func<string, DbDataKit.Connections.ConnectionDefinition?>? connectionOf)
    {
        ArgumentNullException.ThrowIfNull(publisher);
        var kind = RunnerPackages.Kind;
        var problems = new List<string>();
        if (lineage is null) return CompatibilityAnswer.Nothing;
        var after = RunnerDeploymentLineage.ResolveDesign(state, publisher, groupInstance, kind, name, channel, manifest, lineage, $"{name} {candidate} on {channel}", connectionOf, problems);
        if (after is null) return new([], [], [], problems, false);
        var before = publisher.HeadsOf(kind, name).FirstOrDefault(h => h.Channel == channel)?.Active is { } active
            ? RunnerDeploymentLineage.VersionDesign(state, publisher, groupInstance, kind, name, channel, active, connectionOf, problems)?.Nodes ?? []
            : [];
        if (before.Count == 0) return new(before, after.Value.Nodes, [], problems, true);
        var readers = RunnerDeploymentLineage.ActiveDesigns(state, publisher, groupInstance, kind, publisher.Names(kind), connectionOf, problems)
            .Where(d => !(d.Package == name && d.Channel == channel)).SelectMany(d => d.Nodes).ToList();
        return new(before, after.Value.Nodes, CompatibilityCheck.Check(before, after.Value.Nodes, readers), problems, true);
    }

    /// <summary>The check of a stored <paramref name="version"/> of <paramref name="name"/> moving into <paramref name="channel"/> (an activation, a switch, a rollback).</summary>
    public static CompatibilityAnswer CheckVersion(StateDatabase state, DefinitionPublisher publisher, string groupInstance, string name, string channel, int version, Func<string, DbDataKit.Connections.ConnectionDefinition?>? connectionOf)
    {
        ArgumentNullException.ThrowIfNull(publisher);
        var kind = RunnerPackages.Kind;
        if (publisher.Artifacts(kind, name, version).FirstOrDefault(a => a.Path == PackageLineage.Path) is not { } file) return CompatibilityAnswer.Nothing;
        string text;
        using (var reader = new StreamReader(new PayloadStore(state).OpenRead(file.PayloadId))) text = reader.ReadToEnd();
        return Check(state, publisher, groupInstance, name, channel, new DefinitionStore(state).Get(kind, name, version)?.Content, text, $"v{version}", connectionOf);
    }
}
