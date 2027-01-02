using DbDataKit.State;

namespace DbDataKit.Lineage;

/// <summary>
/// The kinds of a node of the dependency graph (<see cref="PackageNodeKey.Kind"/>). Each kind's build names its nodes with these, a release file takes its needs' and offers' kinds from <see cref="Definitions"/>, and a kind the
/// registry also holds (a semantic model, an entity model, an app, a page) has the registry's name from <see cref="DefinitionKindNames"/>.
/// Design: docs/lineage.md#the-node-description
/// </summary>
public static class NodeKinds
{
    /// <summary>A Build model: one table or view a Build project builds.</summary>
    public const string BuildModel = "build-model";

    /// <summary>A Sync replication mapping, named <c>&lt;replication&gt;/&lt;mapping&gt;</c>: one source table copied into its target tables.</summary>
    public const string SyncMapping = "sync-mapping";

    /// <summary>A Store entity model.</summary>
    public const string EntityModel = DefinitionKindNames.EntityModel;

    /// <summary>A semantic model: measures and attributes the Gateway serves.</summary>
    public const string SemanticModel = DefinitionKindNames.SemanticModel;

    /// <summary>A task of an integration project.</summary>
    public const string IntegrationTask = "integration-task";

    /// <summary>An app.</summary>
    public const string App = DefinitionKindNames.App;

    /// <summary>A dashboard or a report published to a Gateway.</summary>
    public const string Page = DefinitionKindNames.Page;

    /// <summary>The kinds of a definition a release needs or offers: every kind but a page, which nothing reads.</summary>
    public static IReadOnlyList<string> Definitions { get; } = [BuildModel, SyncMapping, EntityModel, SemanticModel, IntegrationTask, App];
}
