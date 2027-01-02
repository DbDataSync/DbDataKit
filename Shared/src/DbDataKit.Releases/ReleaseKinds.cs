namespace DbDataKit.Releases;

/// <summary>
/// The values a release file takes under <c>kind:</c>. A target is a kind of service group, a parameter is a connection, and a need or an offer is a kind of node of
/// the dependency graph. A table is not a parameter of a release: a definition names its tables by logical name and the deployment gives their physical names.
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

    /// <summary>A Build model: one table or view a Build project builds.</summary>
    public const string BuildModel = "build-model";

    /// <summary>A Sync replication mapping: one source table copied into one target table.</summary>
    public const string SyncMapping = "sync-mapping";

    /// <summary>A Store entity model.</summary>
    public const string EntityModel = "entity-model";

    /// <summary>A semantic model: measures and dimensions the Gateway queries.</summary>
    public const string SemanticModel = "semantic-model";

    /// <summary>A task of an integration project.</summary>
    public const string IntegrationTask = "integration-task";

    /// <summary>An app.</summary>
    public const string App = "app";

    /// <summary>The kinds of a target: the service groups a deployment names.</summary>
    public static IReadOnlyList<string> Targets { get; } = [Gateway, Runner];

    /// <summary>The kinds of a parameter.</summary>
    public static IReadOnlyList<string> Parameters { get; } = [Connection];

    /// <summary>The kinds of a need, an offer and a node of the dependency graph.</summary>
    public static IReadOnlyList<string> Nodes { get; } = [BuildModel, SyncMapping, EntityModel, SemanticModel, IntegrationTask, App];
}
