namespace DbDataKit.State;

/// <summary>
/// The names of the definition kinds the registry holds (<see cref="DefinitionKind.Name"/>). Every part that registers, stores, compares or lists a kind
/// uses these, and a library that names its own kind (<c>PackageManifest.DefinitionKind</c>, <c>AgentDefinition.Kind</c>) takes its value from here.
/// The console's and Gateway's screens read the same words from <c>definitionKinds.ts</c> in <c>@dbdatakit/shell</c>.
/// </summary>
public static class DefinitionKindNames
{
    /// <summary>A Runner's package.</summary>
    public const string Integration = "integration";

    public const string Agent = "agent";
    public const string Skill = "skill";
    public const string AgentPolicy = "agent-policy";
    public const string SemanticModel = "semantic-model";
    public const string DataSource = "data-source";
    public const string EntityModel = "entity-model";
    /// <summary>A dashboard or a report: a page, whose own <c>kind</c> says which.</summary>
    public const string Page = "page";
    public const string ReportCatalog = "report-catalog";
    public const string App = "app";
    public const string AppInstance = "app-instance";
    public const string AppNavigation = "app-nav";
    public const string AppApproval = "app-approval";
    public const string KnowledgeProject = "knowledge-project";
    public const string BuildMetadata = "build-metadata";
    public const string EmbeddingModel = "embedding-model";
    /// <summary>An action an app, an agent or a person calls: trusted code, approved version by version.</summary>
    public const string Action = "action";
}
