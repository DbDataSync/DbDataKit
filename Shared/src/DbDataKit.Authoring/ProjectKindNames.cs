namespace DbDataKit.Authoring;

/// <summary>
/// The names of the project kinds that code asks about: a kind's <c>Name</c>, and every comparison with a project's kind, uses these. It is not the
/// list of kinds, which is what the server registers (<c>StandardProjectKinds</c>). The screens read the same words from <c>projectKinds.ts</c> in
/// <c>@dbdatakit/workspace</c>.
/// </summary>
public static class ProjectKindNames
{
    public const string App = "app";
    public const string Build = "build";
    public const string Store = "store";
    public const string Sync = "sync";
    public const string Integration = "integration";
    public const string Agent = "agent";
}
