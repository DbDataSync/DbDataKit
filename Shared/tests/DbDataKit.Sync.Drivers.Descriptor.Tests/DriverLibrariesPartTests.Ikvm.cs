using DbDataKit.Sync.Libraries;
using Xunit;

namespace DbDataKit.Sync.Drivers.Descriptor.Tests;

/// <summary>The part with the IKVM runtime. It restores the IKVM packages, so it is compiled only when JDBC is on (the project file).</summary>
public sealed partial class DriverLibrariesPartTests
{
    [Fact]
    public async Task TheIkvmRuntimeOfAJdbcDriverIsRestoredIntoThePartAndLoadsFromAReadOnlyView()
    {
        var ikvm = KnownLibraries.TryGetById("ikvm")!;
        WriteLibrary("ikvm", ikvm.PackageId, ikvm.PinnedVersion);

        // IKVM's closure needs packages the machine's folder may not have: the public feed, as `library install` uses
        var index = await DriverLibrariesPart.BuildAsync(Repo, Part, Platform);

        Assert.Contains(index.Entries.Single().Packages, p => p.StartsWith("IKVM ", StringComparison.Ordinal));
        Assert.Contains(index.Entries.Single().Packages, p => p.StartsWith("IKVM.Image.Runtime." + Platform, StringComparison.OrdinalIgnoreCase));
        var view = ViewOf(Part);
        var before = DriverLibrariesPart.Snapshot(view);

        var libraries = new LibraryRegistry(view).LoadAll();

        Assert.Empty(libraries.NotRestored);
        Assert.Contains("ikvm", libraries.Installed.Keys);
        Assert.Equal(before, DriverLibrariesPart.Snapshot(view));
    }
}
