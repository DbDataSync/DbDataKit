namespace DbDataKit.Runner;

/// <summary>
/// The packages a runner ships with its program (<c>builtin/&lt;name&gt;/</c> beside it) and installs in a channel itself. Their names are the runner's own: a publish of a package under one of them is refused, so a version of one is
/// always the runner's install (published by <see cref="Installer"/>). A run of one is the suite's code, and only a run of the built-in <see cref="AgentsPackage"/> keeps an evaluation score.
/// Design: docs/agent-tools.md#evaluation-on-a-runner
/// </summary>
public static class BuiltInPackageNames
{
    /// <summary>Every built-in package's name.</summary>
    public static IReadOnlyList<string> All { get; } = [MetadataPackage.Name, AgentsPackage.Name];

    /// <summary>Who a version the runner installed from its own program is published by.</summary>
    public const string Installer = "runner";

    /// <summary>Whether <paramref name="package"/> is the name of a built-in package.</summary>
    public static bool Contains(string package) => All.Contains(package, StringComparer.Ordinal);
}
