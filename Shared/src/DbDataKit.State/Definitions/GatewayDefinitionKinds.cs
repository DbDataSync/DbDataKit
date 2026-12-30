namespace DbDataKit.State;

/// <summary>
/// The kinds a Gateway's registry accepts through the shared publish API. The Gateway's registry holds exactly these (its tests compare them), and what
/// a release promotes between Gateway groups is read from here, so a kind added to the Gateway is promoted without a change to the console.
/// </summary>
public static class GatewayDefinitionKinds
{
    public static IReadOnlyList<string> All { get; } =
    [
        DefinitionKindNames.SemanticModel, DefinitionKindNames.DataSource, DefinitionKindNames.EntityModel, DefinitionKindNames.Page,
        DefinitionKindNames.App, DefinitionKindNames.AppInstance, DefinitionKindNames.AppNavigation, DefinitionKindNames.AppApproval,
        DefinitionKindNames.KnowledgeProject, DefinitionKindNames.EmbeddingModel, DefinitionKindNames.Action,
    ];

    /// <summary>The kinds of trusted code: an administrator approves a version before it can become active, so a release that moves one approves it on the target.</summary>
    public static IReadOnlyList<string> Trusted { get; } = [DefinitionKindNames.Action];

    /// <summary>What a group keeps as its own and a release does not move: an app instance (its host names and clients belong to one group) and an app approval.</summary>
    public static IReadOnlyList<string> KeptPerGroup { get; } = [DefinitionKindNames.AppInstance, DefinitionKindNames.AppApproval];

    /// <summary>The kinds a release promotes.</summary>
    public static IReadOnlyList<string> Promoted { get; } = [.. All.Except(KeptPerGroup)];
}
