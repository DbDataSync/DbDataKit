namespace DbDataKit.Apps;

/// <summary>
/// The segments under an instance's address that the apps host keeps for itself: <c>&lt;prefix&gt;/&lt;instance&gt;/api/v1/...</c> (the calls of the shell page and the app's frame), <c>.../about</c> and <c>.../views/&lt;name&gt;</c>
/// (pages). A portal cannot mount an instance at one of them. Design: docs/apps.md#addresses
/// </summary>
public static class AppInstancePaths
{
    /// <summary>The segment the instance's calls are under, with their version after it (<c>api/v1</c>).</summary>
    public const string Api = "api";

    /// <summary>The instance's about page: what the app can reach and who approved it.</summary>
    public const string About = "about";

    /// <summary>The instance's custom pages, <c>views/&lt;name&gt;</c>.</summary>
    public const string Views = "views";

    /// <summary>Every segment above.</summary>
    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal) { Api, About, Views };
}
