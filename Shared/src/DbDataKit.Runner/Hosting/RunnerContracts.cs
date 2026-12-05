using DbDataKit.Runner;

namespace DbDataKit.Runner;

/// <summary>
/// The contracts this runner serves (plan 30 section 6.1, plan 28a DR4): compiled code depends on the .NET runtime, DbDataKit.Jobs and the runner protocol it was built against, so a publish whose manifest names others is refused,
/// naming both, and asks for a republish. Majors are compared: the runtime and DbDataKit.Jobs change their contract with a major version.
/// </summary>
public static class RunnerContracts
{
    /// <summary>The DbDataKit.Jobs contract's major version this runner serves.</summary>
    public const int JobsMajor = 1;

    public static string Dotnet { get; } = $"{Environment.Version.Major}.{Environment.Version.Minor}";

    public static string Protocol => RunnerProtocol.V1;

    /// <summary>
    /// The keys added to <c>package/1</c> after its first runners (<see cref="PackageManifest.NewerKeys"/>) that this runner reads: <c>launch.runtime</c>, <c>runtime</c> (plan 28c E04) and <c>platform</c> (a runtime package per platform). A runner without a key refuses a
    /// manifest that carries it, naming it: <see cref="CheckKeys"/>.
    /// </summary>
    public static IReadOnlyList<string> KnownNewerKeys { get; } = [PackageManifest.LaunchRuntimeKey, PackageManifest.RuntimeKey, PackageManifest.PlatformKey];

    /// <summary>What is wrong with the manifest for this runner, in words: a newer key it does not read, then the contracts it was built against; null when this runner can serve it.</summary>
    public static string? Check(PackageManifest manifest) => CheckKeys(manifest, KnownNewerKeys) ?? Check(manifest.BuiltAgainst);

    /// <summary>The refusal of a runner that reads only the newer keys in <paramref name="known"/> (an older runner reads none), naming the first key the manifest uses that is not among them; null when there is none.</summary>
    public static string? CheckKeys(PackageManifest manifest, IReadOnlyCollection<string> known) =>
        manifest.NewerKeys.FirstOrDefault(k => !known.Contains(k)) is { } key
            ? $"the manifest uses `{key}`, which this runner's package/1 does not have; upgrade the runner (or publish the package without `{key}`)."
            : null;

    /// <summary>What is wrong with the contracts a package was built against, in words naming both sides; null when this runner can serve it.</summary>
    public static string? Check(BuiltAgainst built)
    {
        if (built.Protocol is { } protocol && protocol != Protocol)
            return $"the package was built against the runner protocol '{protocol}' and this runner speaks '{Protocol}'; build it against a DbDataKit.Jobs version that speaks '{Protocol}' and publish it again.";
        if (built.Dotnet is { } dotnet && Major(dotnet) is { } major && major != Environment.Version.Major)
            return $"the package was built against .NET {dotnet} and this runner runs .NET {Dotnet}; build it for .NET {Dotnet} and publish it again.";
        if (built.Jobs is { } jobs && Major(jobs) is { } jobsMajor && jobsMajor != JobsMajor)
            return $"the package was built against DbDataKit.Jobs contract {jobs} and this runner serves DbDataKit.Jobs contract {JobsMajor}; build it against DbDataKit.Jobs {JobsMajor} and publish it again.";
        return null;
    }

    private static int? Major(string version)
    {
        var first = version.Split('.')[0];
        return int.TryParse(first, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var major) ? major : null;
    }
}
