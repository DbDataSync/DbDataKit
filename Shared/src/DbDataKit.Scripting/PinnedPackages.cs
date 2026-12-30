namespace DbDataKit.Scripting;

/// <summary>Where the packages an author's <c>.csx</c> names are resolved from and kept.</summary>
/// <param name="Store">The folder of the package store.</param>
/// <param name="Source">The feed they come from; null: nuget.org.</param>
/// <param name="HttpHandler">Makes the handler a download goes through: a server's outbound gate's, so it follows the server's outbound list; null: NuGet's own.</param>
/// <param name="Offline">Take packages only from the store and ask no source.</param>
public sealed record PinnedPackageSettings(string Store, string? Source = null, Func<HttpMessageHandler>? HttpHandler = null, bool Offline = false);

/// <summary>
/// The one way the packages of an authored <c>.csx</c> are pinned, for a Sync script and an action alike: each is resolved at its exact version and compared with the hashes in the <c>.lock</c> file beside the
/// script, so a package whose bytes differ is refused naming that file. Resolving only reads the lock file; <see cref="Lock"/> is what it should hold afterwards, for the caller to write.
/// </summary>
/// <param name="Closure">The packages to compile against.</param>
/// <param name="Lock">The lock file's text; null when the script names no packages.</param>
public sealed record PinnedPackages(Closure Closure, string? Lock)
{
    /// <summary>
    /// Resolves <paramref name="requests"/> (<see cref="ScriptDirectives.Extract"/>) against the pins of the lock file at <paramref name="lockPath"/>, named <paramref name="lockName"/> in a message; a null
    /// path, or a file that is not there, pins nothing yet, so the first download is what the returned <see cref="Lock"/> records.
    /// </summary>
    public static PinnedPackages Resolve(IReadOnlyList<PackageRequest> requests, string? lockPath, string lockName, PinnedPackageSettings settings)
    {
        ArgumentNullException.ThrowIfNull(requests);
        ArgumentNullException.ThrowIfNull(settings);
        if (requests.Count == 0) return new(new Closure(), null);
        var pins = lockPath is null ? new LockFile() : LockFile.Read(lockPath, lockName);
        var options = new PackageResolverOptions
        {
            Store = new PackageStore(settings.Store),
            Sources = [new PackageSource(settings.Source ?? PackageSource.NuGetOrg)],
            HostProvides = n => Platform.FrameworkAssemblies().ContainsKey(n),
            Lock = pins,
            HttpHandler = settings.HttpHandler,
            Offline = settings.Offline,
        };
        using var resolver = new PackageResolver(options);
        var closure = resolver.ResolveAsync(requests).GetAwaiter().GetResult();
        pins.Replace(closure.Packages);
        return new(closure, pins.ToJson());
    }
}
