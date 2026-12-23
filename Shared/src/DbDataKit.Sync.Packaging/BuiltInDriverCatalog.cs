using DbDataKit.State;
using DbDataKit.Sync.Core.Config;
using DbDataKit.Sync.Libraries;

namespace DbDataKit.Sync.Packaging;

/// <summary>The catalog library each built-in driver needs, by the driver's type: the Microsoft SQL Server and PostgreSQL drivers take theirs from the repository's <c>libraries/</c> at first touch.</summary>
public static class BuiltInDriverCatalog
{
    /// <summary>The library id each built-in driver type with a required library loads.</summary>
    public static readonly IReadOnlyDictionary<string, string> LibraryIds = new Dictionary<string, string>
    {
        [DriverIds.MsSql] = MsSqlStateDialect.LibraryId,
        [DriverIds.Postgres] = PostgresStateDialect.LibraryId,
    };

    /// <summary>
    /// The catalog libraries (<see cref="KnownLibraries"/>, at their pinned versions) the built-in drivers of <paramref name="driverTypes"/> need, as manifests: what a publish restores into the package's driver-libraries part when the
    /// repository holds none of its own, so a runner's read-only view has them and no run tries to seed one.
    /// </summary>
    public static IReadOnlyList<LibraryManifest> ManifestsFor(IEnumerable<string> driverTypes) =>
        [.. driverTypes.Select(t => LibraryIds.GetValueOrDefault(t)).OfType<string>().Distinct(StringComparer.Ordinal)
            .Select(id => KnownLibraries.TryGetById(id)!)
            .Select(entry => new LibraryManifest(entry.Id, entry.FactoryType, [new PackageRef(entry.PackageId, entry.PinnedVersion)]))];
}
