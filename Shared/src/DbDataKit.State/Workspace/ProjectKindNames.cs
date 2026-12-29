namespace DbDataKit.State;

/// <summary>
/// The kinds of project a Workspace knows, as a project's row, a request and a kind's <c>Name</c> say them. Everything that names a kind uses these;
/// the screens read the same words from <c>projectKinds.ts</c> in <c>@dbdatakit/workspace</c>.
/// </summary>
public static class ProjectKindNames
{
    public const string App = "app";
    public const string Build = "build";
    public const string Store = "store";
    public const string Sync = "sync";
    public const string Integration = "integration";

    /// <summary>Every kind, in the order a list of them is shown.</summary>
    public static IReadOnlyList<string> All { get; } = [App, Build, Store, Sync, Integration];
}
