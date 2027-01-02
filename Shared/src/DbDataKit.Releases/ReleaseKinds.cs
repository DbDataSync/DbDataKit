using DbDataKit.Lineage;

namespace DbDataKit.Releases;

/// <summary>
/// The values a release file takes under <c>kind:</c>. A target is a kind of service group, a parameter is a connection, and a need or an offer is a kind of node of
/// the dependency graph (<see cref="NodeKinds"/>). A table is not a parameter of a release: a definition names its tables by logical name and the deployment gives their physical names.
/// Design: DbDataWorkspace/README.md#releases
/// </summary>
public static class ReleaseKinds
{
    /// <summary>A Gateway group.</summary>
    public const string Gateway = "gateway";

    /// <summary>A Runner group.</summary>
    public const string Runner = "runner";

    /// <summary>A database connection a deployment names.</summary>
    public const string Connection = "connection";

    /// <summary>The kinds of a target: the service groups a deployment names.</summary>
    public static IReadOnlyList<string> Targets { get; } = [Gateway, Runner];

    /// <summary>The kinds of a parameter.</summary>
    public static IReadOnlyList<string> Parameters { get; } = [Connection];

    /// <summary>The kinds of a need and an offer: the kinds of definition a node of the dependency graph is (<see cref="NodeKinds.Definitions"/>).</summary>
    public static IReadOnlyList<string> Nodes => NodeKinds.Definitions;
}
