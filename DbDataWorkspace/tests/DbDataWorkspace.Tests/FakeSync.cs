using DbDataKit.Runner;
using DbDataKit.Scheduling;
using DbDataKit.State;

namespace DbDataWorkspace.Tests;

/// <summary>A small <c>package/1</c> manifest of one task, made with the manifest's own writer, for a stand-in program to write as the package it made.</summary>
internal static class FakeSync
{
    public const string Package = "orders-set";

    public static string Manifest(string package = Package) => PackageManifestWriter.Write(new PackageManifest(package, null, new PackageLaunch(LaunchKind.Assembly, Assembly: "x.dll"), new BuiltAgainst("10.0", null, "dbdatakit.runner.v1"),
        [new PackageTask("orders", new TaskEntry("T"), Schedule.Interval(TimeSpan.FromMinutes(15)), [], [], [], ProgressDeclaration.Empty, TaskLimits.None, [], [])]));
}
