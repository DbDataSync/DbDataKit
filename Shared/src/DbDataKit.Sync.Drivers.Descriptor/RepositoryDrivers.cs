using DbDataKit.Sync.Libraries;
using DbDataSync.Drivers.Descriptor;
using DbDataSync.Libraries;

namespace DbDataKit.Sync.Drivers.Descriptor;

/// <summary>One driver of a repository: a descriptor (<c>driver.yaml</c>, its library named) or a compiled driver (<c>driver.csx</c>, its packages named).</summary>
/// <param name="Kind"><c>descriptor</c> or <c>compiled</c>.</param>
/// <param name="Problem">Why the driver's file could not be read, when it could not; the other fields are then empty.</param>
public sealed record RepositoryDriver(string Id, string Kind, string? DisplayName, string? Library, IReadOnlyList<PackageRef> Packages, string? Problem = null);

/// <summary>What a driver install did: the file it wrote (relative to the repository) and the library it installed, or reused when one was there.</summary>
public sealed record DriverInstallResult(string Id, string Kind, string File, string? Library, bool LibraryReused);

/// <summary>
/// The drivers of a Sync configuration repository (<c>drivers/&lt;id&gt;/</c>): install, restore, list and remove them. A descriptor install writes a
/// <c>driver.yaml</c> (from a ready-made template or the minimal one) and installs the library it names; a compiled install restores one package into
/// the driver's store and writes the <c>driver.csx</c> that names it. None of these loads an assembly or compiles a script.
/// The command line's <c>driver</c> verbs and the Workspace's sync projects both call this.
/// </summary>
public static class RepositoryDrivers
{
    /// <summary>The file of a descriptor driver.</summary>
    public const string DescriptorFileName = "driver.yaml";

    public const string DescriptorKind = "descriptor";
    public const string CompiledKind = "compiled";

    public static string DriversDir(string repoRoot) => Path.Combine(repoRoot, "drivers");

    /// <summary>
    /// Installs a descriptor driver. <paramref name="template"/> names a ready-made descriptor (<see cref="KnownDrivers"/>), whose library is then the
    /// default; with none, the minimal descriptor is written, to be filled in. The library is installed at <paramref name="version"/> unless it is already there.
    /// </summary>
    public static async Task<DriverInstallResult> InstallDescriptorAsync(
        string repoRoot, string id, string? library, string? version, string? template = null, string? displayName = null, string? factoryType = null,
        string? source = null, CancellationToken cancellationToken = default, Func<HttpMessageHandler>? httpHandler = null)
    {
        RepositoryLibraries.RequireName(id, "driver");
        KnownDriverEntry? known = null;
        if (template is not null)
            known = KnownDrivers.TryGetById(template)
                ?? throw new RepositoryRequestException($"No ready-made driver named '{template}'. The ready-made drivers are: {string.Join(", ", KnownDrivers.All.Select(d => d.Id))}. Name none for a minimal descriptor.");
        var requested = library ?? known?.BoundLibraryId;
        if (requested is null || version is null)
            throw new RepositoryRequestException("A driver install needs the version of its library, and the library unless a ready-made driver names it.");

        var driverDir = Path.Combine(DriversDir(repoRoot), id);
        var yamlPath = Path.Combine(driverDir, DescriptorFileName);
        if (File.Exists(yamlPath) || File.Exists(Path.Combine(driverDir, CompiledDriverManifest.FileName)))
            throw new RepositoryRequestException($"Driver '{id}' is already installed: edit its file, or uninstall it first.");

        // a catalog id is shorthand for the package id; the library is keyed under the package id
        var catalog = KnownLibraries.TryGetById(requested);
        var libraryId = catalog?.PackageId ?? requested;
        RepositoryLibraries.RequireName(libraryId, "library");
        var reused = File.Exists(LibraryPaths.ManifestPath(LibraryPaths.LibraryDir(repoRoot, libraryId)));
        if (!reused)
        {
            var factory = factoryType ?? catalog?.FactoryType ?? KnownLibraries.TryGet(libraryId)
                ?? throw new RepositoryRequestException($"'{libraryId}' has no known DbProviderFactory type: name one, as \"Namespace.FactoryClass, AssemblyName\".");
            try { await LibraryInstaller.InstallAsync(repoRoot, libraryId, [new PackageRef(libraryId, version)], factory, source, cancellationToken, httpHandler); }
            catch (InvalidOperationException ex) { throw new RepositoryRequestException(ex.Message, ex); }
        }

        Directory.CreateDirectory(driverDir);
        var name = displayName ?? id;
        var yaml = known is not null ? KnownDrivers.Render(known, id, name, libraryId) : DriverTemplates.Minimal(id, name, libraryId);
        await File.WriteAllTextAsync(yamlPath, yaml, cancellationToken);
        return new DriverInstallResult(id, DescriptorKind, $"drivers/{id}/{DescriptorFileName}", libraryId, reused);
    }

    /// <summary>Installs a compiled driver: restores <paramref name="package"/> into the driver's own store and writes a <c>driver.csx</c> that ends with <c>new <paramref name="driverType"/>()</c>.</summary>
    public static async Task<DriverInstallResult> InstallCompiledAsync(
        string repoRoot, string id, PackageRef package, string driverType, string? source = null, CancellationToken cancellationToken = default, Func<HttpMessageHandler>? httpHandler = null)
    {
        RepositoryLibraries.RequireName(id, "driver");
        var driverDir = Path.Combine(DriversDir(repoRoot), id);
        var manifestPath = Path.Combine(driverDir, CompiledDriverManifest.FileName);
        if (File.Exists(manifestPath) || File.Exists(Path.Combine(driverDir, DescriptorFileName)))
            throw new RepositoryRequestException($"Driver '{id}' is already installed: uninstall it first to install it again.");
        var existed = Directory.Exists(driverDir);
        try
        {
            Directory.CreateDirectory(driverDir);
            await LibraryResolution.RestoreAsync(driverDir, [package], source, cancellationToken, lockFileName: CompiledDriverManifest.LockFileName, httpHandler: httpHandler);
        }
        catch (InvalidOperationException ex)
        {
            if (!existed) { try { Directory.Delete(driverDir, recursive: true); } catch (IOException) { } }
            throw new RepositoryRequestException(ex.Message, ex);
        }
        CompiledDriverManifest.ForPackage(id, package, driverType).Write(manifestPath);
        return new DriverInstallResult(id, CompiledKind, $"drivers/{id}/{CompiledDriverManifest.FileName}", null, false);
    }

    /// <summary>Restores a compiled driver's store from its <c>driver.csx</c>, afresh. A descriptor driver has no store of its own: its library is restored as a library.</summary>
    public static async Task SyncAsync(string repoRoot, string id, string? source = null, CancellationToken cancellationToken = default, Func<HttpMessageHandler>? httpHandler = null)
    {
        RepositoryLibraries.RequireName(id, "driver");
        var driverDir = Path.Combine(DriversDir(repoRoot), id);
        var manifestPath = Path.Combine(driverDir, CompiledDriverManifest.FileName);
        if (!File.Exists(manifestPath)) throw new RepositoryRequestException($"Driver '{id}' is not a compiled driver: there is no drivers/{id}/{CompiledDriverManifest.FileName}.");
        try
        {
            var manifest = CompiledDriverManifest.Read(manifestPath);
            var libDir = LibraryPaths.LibDir(driverDir);
            if (Directory.Exists(libDir)) Directory.Delete(libDir, recursive: true);
            await LibraryResolution.RestoreAsync(driverDir, manifest.Packages, source, cancellationToken, lockFileName: CompiledDriverManifest.LockFileName, httpHandler: httpHandler);
        }
        catch (Exception ex) when (ex is InvalidOperationException or InvalidDataException) { throw new RepositoryRequestException(ex.Message, ex); }
    }

    /// <summary>Every driver of the repository, by id. A driver whose file cannot be read is listed with its problem rather than stopping the list.</summary>
    public static IReadOnlyList<RepositoryDriver> List(string repoRoot)
    {
        var root = DriversDir(repoRoot);
        if (!Directory.Exists(root)) return [];
        var list = new List<RepositoryDriver>();
        foreach (var dir in Directory.EnumerateDirectories(root).Order(StringComparer.Ordinal))
        {
            var folder = Path.GetFileName(dir);
            var yamlPath = Path.Combine(dir, DescriptorFileName);
            var csxPath = Path.Combine(dir, CompiledDriverManifest.FileName);
            if (File.Exists(yamlPath))
            {
                try
                {
                    var descriptor = DriverDescriptors.Read(yamlPath);
                    list.Add(new RepositoryDriver(descriptor.Id, DescriptorKind, descriptor.DisplayName, descriptor.Library, []));
                }
                catch (Exception ex) when (ex is IOException or InvalidOperationException or YamlDotNet.Core.YamlException)
                {
                    list.Add(new RepositoryDriver(folder, DescriptorKind, null, null, [], ex.Message));
                }
            }
            else if (File.Exists(csxPath))
            {
                try
                {
                    var manifest = CompiledDriverManifest.Read(csxPath);
                    list.Add(new RepositoryDriver(manifest.Id, CompiledKind, null, null, manifest.Packages));
                }
                catch (Exception ex) when (ex is IOException or InvalidOperationException or InvalidDataException)
                {
                    list.Add(new RepositoryDriver(folder, CompiledKind, null, null, [], ex.Message));
                }
            }
        }
        return list;
    }

    /// <summary>Removes a driver's folder. Its library is left: other drivers may name it, and it is removed as a library.</summary>
    public static void Uninstall(string repoRoot, string id)
    {
        RepositoryLibraries.RequireName(id, "driver");
        var dir = Path.Combine(DriversDir(repoRoot), id);
        if (!Directory.Exists(dir)) throw new RepositoryRequestException($"Driver '{id}' is not installed.");
        Directory.Delete(dir, recursive: true);
    }
}
