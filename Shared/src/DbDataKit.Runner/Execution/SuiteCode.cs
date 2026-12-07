namespace DbDataKit.Runner.Execution;

/// <summary>
/// Which runs are code the suite ships, and which are author code (<see cref="TaskRunRequest.Code"/>). Suite code: a package run by a runtime package (<c>launch.runtime</c>: Sync, Build, a data model), the built-in
/// packages, and an executable whose command is a program of the suite on the Runner (<c>dbdatakit-console</c>, <c>dbdatakit-gateway</c>) rather than a file of the package. Every other package is author code: an assembly run
/// through the task host, or an executable that is a file of the package or another program.
/// Design: docs/integrations.md#how-a-package-runs
/// </summary>
public static class SuiteCode
{
    /// <summary>The programs of the suite a package may launch as its command.</summary>
    public static IReadOnlyList<string> Programs { get; } = ["dbdatakit-console", "dbdatakit-gateway", "dbdatakit-runner", "dbdatasync", "dbdatabuild", "dbdatastore", "dbdatakit-workspace"];

    /// <summary>The built-in packages a Runner installs from its own folder.</summary>
    public static IReadOnlyList<string> BuiltInPackages { get; } = [MetadataPackage.Name];

    /// <summary>Whose code a run of <paramref name="package"/> is. <paramref name="isPackageFile"/> says whether a path is a file of the package's version.</summary>
    public static RunCode Of(string package, PackageLaunch launch, bool runByRuntime, Func<string, bool> isPackageFile)
    {
        ArgumentNullException.ThrowIfNull(launch);
        ArgumentNullException.ThrowIfNull(isPackageFile);
        if (runByRuntime || launch.Runtime is not null || BuiltInPackages.Contains(package, StringComparer.Ordinal)) return RunCode.Suite;
        if (launch.Kind == LaunchKind.Executable && launch.Command is { Length: > 0 } command && !isPackageFile(command)
            && Programs.Contains(Path.GetFileNameWithoutExtension(command), StringComparer.OrdinalIgnoreCase) && Path.GetFileName(command) == command)
            return RunCode.Suite;
        return RunCode.Author;
    }
}
