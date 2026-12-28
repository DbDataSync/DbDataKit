using System.Security.Cryptography;
using DbDataKit.Files;
using NuGet.Packaging.Core;
using NuGet.Versioning;

namespace DbDataKit.Scripting;

/// <summary>A package was not what it was recorded or pinned to be, or was built to write outside its own folder.</summary>
public sealed class PackageIntegrityException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// A global-packages-style cache: <c>root/&lt;id lower&gt;/&lt;version&gt;/</c> holds the extracted package, the .nupkg and its SHA-512. A folder appears only by an atomic rename of a fully extracted temp folder, so a crashed
/// download never leaves half a package and two processes racing for one package lose gracefully. Nothing is ever extracted outside the package's own folder.
/// </summary>
public sealed class PackageStore(string root)
{
    public string Root { get; } = Path.GetFullPath(root);

    /// <summary>Where a service keeps its cache by default: under the product's data directory (<c>ProgramData</c> on Windows), never <c>%TEMP%</c> and never a user profile, which a service account may not have.</summary>
    public static string DefaultRoot(string product) => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), product, "packages");

    public string DirectoryOf(string id, NuGetVersion version) => Path.Combine(Root, id.ToLowerInvariant(), version.ToNormalizedString().ToLowerInvariant());

    public IEnumerable<NuGetVersion> CachedVersions(string id)
    {
        var dir = Path.Combine(Root, id.ToLowerInvariant());
        if (!Directory.Exists(dir)) yield break;
        foreach (var sub in Directory.EnumerateDirectories(dir))
            if (NuGetVersion.TryParse(Path.GetFileName(sub), out var v) && File.Exists(Path.Combine(sub, FileName(id, v) + ".sha512"))) yield return v;
    }

    private static string FileName(string id, NuGetVersion v) => $"{id.ToLowerInvariant()}.{v.ToNormalizedString().ToLowerInvariant()}.nupkg";

    /// <summary>Re-hashes the stored .nupkg and compares it with the recorded hash (and with a pinned one, if given). Returns the hash.</summary>
    public string Verify(string id, NuGetVersion version, string? pinnedHash, string? lockName = null)
    {
        var nupkg = Path.Combine(DirectoryOf(id, version), FileName(id, version));
        var recorded = File.ReadAllText(nupkg + ".sha512").Trim();
        var actual = HashOf(nupkg);
        if (actual != recorded) throw new PackageIntegrityException($"{id} {version}: the cached package does not match its recorded SHA-512, so it was changed after it was stored");
        if (pinnedHash is not null && pinnedHash != actual) throw new PackageIntegrityException(PinMismatch(id, version, "the stored package", lockName));
        return actual;
    }

    /// <summary>Stores a downloaded .nupkg (already written to <paramref name="downloaded"/>) and extracts it. Returns its hash.</summary>
    public string Add(PackageIdentity identity, string downloaded, string? pinnedHash, string? lockName = null)
    {
        var (id, version) = (identity.Id, identity.Version);
        var hash = HashOf(downloaded);
        if (pinnedHash is not null && pinnedHash != hash) throw new PackageIntegrityException(PinMismatch(id, version, "the downloaded package", lockName));
        var final = DirectoryOf(id, version);
        var temp = final + ".tmp-" + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(temp);
        try
        {
            Extract(downloaded, temp);
            File.Copy(downloaded, Path.Combine(temp, FileName(id, version)));
            File.WriteAllText(Path.Combine(temp, FileName(id, version) + ".sha512"), hash);
            Directory.CreateDirectory(Path.GetDirectoryName(final)!);
            try { Directory.Move(temp, final); }
            catch (IOException) when (Directory.Exists(final)) { /* another process won the race; its copy is equivalent */ }
        }
        finally
        {
            if (Directory.Exists(temp)) Directory.Delete(temp, recursive: true);
        }
        return hash;
    }

    private static string PinMismatch(string id, NuGetVersion version, string what, string? lockName) =>
        $"{id} {version}: the SHA-512 of {what} is not the one pinned in {(string.IsNullOrEmpty(lockName) ? "the lock file" : lockName)}, so the package is not the one that was first used. " +
        $"If the change is expected, delete that package's line from {(string.IsNullOrEmpty(lockName) ? "the lock file" : lockName)} and resolve again.";

    public static string HashOf(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToBase64String(SHA512.HashData(stream));
    }

    /// <summary>The most a package may unpack to; nuget.org takes packages of up to 250 MB, compressed.</summary>
    private const long MaxPackageBytes = 2L << 30;

    /// <summary>
    /// Unpacks a .nupkg with <see cref="ArchiveUnpacker"/>, so an entry that would land outside the package's folder, a link that leaves the package and a package that unpacks to
    /// more than <see cref="MaxPackageBytes"/> are refused before anything is stored. Entry names in a .nupkg are URL-encoded, and are decoded before they are checked; the OPC
    /// bookkeeping files are not package content and are skipped.
    /// </summary>
    private static void Extract(string nupkg, string target)
    {
        static string? Content(string entry)
        {
            var name = Uri.UnescapeDataString(entry);
            return name.StartsWith("_rels/", StringComparison.Ordinal) || name.StartsWith("package/", StringComparison.Ordinal) || name == "[Content_Types].xml" ? null : name;
        }

        try { ArchiveUnpacker.Unpack(nupkg, ArchiveKind.Zip, target, new UnpackLimits(MaxPackageBytes), Content); }
        catch (ArchiveRefusedException ex)
        {
            throw new PackageIntegrityException($"The package is refused and nothing of it is stored, because a package unpacks only into plain files and never outside the package's own folder: {Printable(ex.Message)}", ex);
        }
        catch (InvalidDataException ex) { throw new PackageIntegrityException($"The package is not a zip file: {ex.Message}", ex); }
    }

    /// <summary>A message that names an entry, with the control characters a hostile name may carry shown as <c>?</c>.</summary>
    private static string Printable(string s) => string.Concat(s.Select(c => char.IsControl(c) ? '?' : c));
}
