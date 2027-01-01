using DbDataKit.Sync.Core.Config;
using System.Reflection;
using DbDataKit.Sync.Drivers.Abstractions;
using DbDataKit.Sync.Drivers.Descriptor;
using DbDataKit.Sync.Drivers.Generic;
using DbDataKit.Sync.Libraries;

namespace DbDataKit.Sync.Drivers.Descriptor;

/// <summary>Parses <c>driver.yaml</c> and stands up the <see cref="IDriver"/> it describes. Reading a descriptor is <see cref="DriverDescriptors"/>, a
/// shared library, so a tool that reads only a descriptor's dialect, type map and capabilities loads no library; standing the driver up is here, beside
/// the library registry that holds its provider.</summary>
public static class DriverDescriptorReader
{
    private const string JdbcAssembly = "DbDataKit.Sync.Drivers.Jdbc";
    private const string JdbcDriverTypeName = JdbcAssembly + ".JdbcGenericDriver, " + JdbcAssembly;

    /// <summary>Whether <paramref name="baseName"/> names a type of the JDBC driver in a build that was made without it.</summary>
    private static bool IsJdbcLeftOut(string baseName) =>
        baseName.Split(',') is [_, var assembly, ..] && assembly.Trim() == JdbcAssembly && Type.GetType(JdbcDriverTypeName) is null;

    public static DriverDescriptorYaml Read(string path) => DriverDescriptors.Read(path);

    public static DriverDescriptorYaml Deserialize(string yaml) => DriverDescriptors.Deserialize(yaml);

    /// <summary>
    /// <see cref="DriverDescriptorYaml.Base"/> omitted (the common case) builds a
    /// <see cref="GenericDriver"/> the existing way, through <paramref name="libraries"/> and a
    /// <see cref="System.Data.Common.DbProviderFactory"/> — every <c>driver.yaml</c> without a
    /// <c>base</c> builds this way. A named <c>base</c> is resolved via reflection to a public static
    /// <c>FromDescriptor(DriverDescriptorYaml, string)</c> on the type it names — the same
    /// assembly-qualified-name shape <c>library.json</c>'s own <c>factoryType</c> already uses — so a
    /// third kind never needs this method to change, only a new <c>driver.yaml</c> naming it.
    /// <para>
    /// The second parameter is <paramref name="repoRoot"/> — added to the convention because
    /// <c>JdbcGenericDriver.FromDescriptor</c> needs it to resolve <c>jdbc.driverJarPaths</c> against
    /// <c>&lt;repo&gt;/files/</c> (<c>DbDataKit.Sync.Libraries.FilesPaths</c>). No back-compat cost: it is
    /// still the only <c>base</c> kind that exists, so this changes one call site
    /// (<c>JdbcGenericDriver.FromDescriptor</c>'s own signature), not a convention already in use by two
    /// different implementations that would now disagree.
    /// </para>
    /// </summary>
    public static IDriver BuildDriver(DriverDescriptorYaml descriptor, LibraryRegistry libraries, string repoRoot)
    {
        if (descriptor.Base is null)
            return new GenericDriver(DriverDescriptors.ToSpec(descriptor, libraries.GetFactory(descriptor.Library)));

        var type = Type.GetType(descriptor.Base);
        if (type is null && IsJdbcLeftOut(descriptor.Base))
            throw new NotSupportedException(
                $"Driver '{descriptor.Id}': the JDBC driver is not in this build. JDBC sources are off by default; " +
                "build with -p:SkipJdbc=false (or DBDATAKIT_TEST_SKIP_JDBC=false) to include them.");
        if (type is null)
            throw new NotSupportedException(
                $"Driver '{descriptor.Id}': base '{descriptor.Base}' could not be resolved to a type. " +
                (RenamedNamespaces.RenameTypeName(descriptor.Base) is { } renamed
                    ? $"Its namespace was renamed: write '{renamed}'."
                    : $"Use an assembly-qualified name, e.g. '{JdbcDriverTypeName}'."));

        var method = type.GetMethod(
                "FromDescriptor", BindingFlags.Public | BindingFlags.Static, [typeof(DriverDescriptorYaml), typeof(string)])
            ?? throw new NotSupportedException(
                $"Driver '{descriptor.Id}': base '{descriptor.Base}' has no public static " +
                "FromDescriptor(DriverDescriptorYaml, string) method.");

        return (IDriver)method.Invoke(null, [descriptor, repoRoot])!;
    }

    /// <inheritdoc cref="DriverDescriptors.ToSpec"/>
    public static GenericDriverSpec ToSpec(DriverDescriptorYaml descriptor, System.Data.Common.DbProviderFactory factory) =>
        DriverDescriptors.ToSpec(descriptor, factory);
}
