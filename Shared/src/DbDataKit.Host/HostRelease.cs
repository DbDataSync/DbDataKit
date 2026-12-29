using System.Security.Cryptography;

namespace DbDataKit.Host;

/// <summary>
/// The checks the host makes of a release before it upgrades to it, by itself and whoever asked: the release's attestation
/// (<see cref="ReleaseTrust.BundleFile"/>, beside its <c>images.json</c>) must check against the suite's trust and name the SHA-256 of
/// <c>images.json</c> and of <c>SHA256SUMS</c>; the commit <c>images.json</c> records must be the commit the workflow ran at, as the attestation's
/// certificate says; <c>images.json</c> must be listed with its own hash in <c>SHA256SUMS</c>; and each image must be one
/// the attestation names by its digest, the one the platform holds after the pull. Anything that does not match stops the upgrade before a
/// container is stopped.
/// Design: docs/host-service.md#signed-releases
/// </summary>
public static class HostRelease
{
    /// <summary>The name of the release's list of hashes, beside its <c>images.json</c>.</summary>
    public const string SumsFile = "SHA256SUMS";

    /// <summary>
    /// Reads the release's <c>images.json</c> at <paramref name="path"/> after checking the release's attestation beside it against
    /// <paramref name="trust"/> (the suite's when null) and its hash against the <c>SHA256SUMS</c> in the same folder. A missing or failing
    /// attestation, a file it does not name, a missing list, a list that does not name the file, or another hash fails naming the file.
    /// </summary>
    public static ReleaseImages Read(string path, ReleaseTrust? trust = null)
    {
        trust ??= ReleaseTrust.Suite;
        var full = Path.GetFullPath(path);
        var name = Path.GetFileName(full);
        var folder = Path.GetDirectoryName(full)!;
        var sums = Path.Combine(folder, SumsFile);
        var bundle = Path.Combine(folder, ReleaseTrust.BundleFile);
        if (!File.Exists(full)) throw new HostSettingsException($"{full}: the release's image list is not there.");
        if (!File.Exists(bundle))
            throw new HostSettingsException($"{full}: the release's attestation {ReleaseTrust.BundleFile} is not beside it, so the host cannot tell that {trust.Describe()} made the release; put the release's {ReleaseTrust.BundleFile} in {folder}. The host upgrades nothing.");
        var attested = ReleaseAttestation.Verify(bundle, trust);
        var actual = Hash(full);
        if (!attested.Names(actual))
            throw new HostSettingsException($"{full} has the SHA-256 {actual}, which the release's attestation {bundle} does not name: the file is not the one {trust.Describe()} made. The host upgrades nothing.");
        if (!File.Exists(sums))
            throw new HostSettingsException($"{full}: the release's {SumsFile} is not beside it, so the host cannot check the file; put the release's {SumsFile} in {folder}.");
        var sumsHash = Hash(sums);
        if (!attested.Names(sumsHash))
            throw new HostSettingsException($"{sums} has the SHA-256 {sumsHash}, which the release's attestation {bundle} does not name: the file is not the one {trust.Describe()} made. The host upgrades nothing.");
        string? listed = null;
        foreach (var line in File.ReadAllLines(sums))
        {
            // sha256sum's lines: <64 hex> <space><space or *><file name>
            var parts = line.Split(' ', 2, StringSplitOptions.TrimEntries);
            if (parts.Length == 2 && parts[1].TrimStart('*') == name) listed = parts[0].ToLowerInvariant();
        }
        if (listed is null) throw new HostSettingsException($"{sums} does not list {name}, so the host cannot check it.");
        if (actual != listed)
            throw new HostSettingsException($"{full} has the SHA-256 {actual}, and the release's {SumsFile} lists {listed}: the file is not the release's. The host upgrades nothing.");
        var release = HostInstall.ReadImages(full);
        if (release.Commit != attested.Commit)
            throw new HostSettingsException($"{full} records the commit {release.Commit}, and its attestation {bundle} was signed by {attested.Identity} at the commit {attested.Commit}: " +
                "the release is not the one that run built. The host upgrades nothing.");
        return release with { Attested = Digests(attested), ByListedCommit = attested.ByListedCommit };
    }

    /// <summary>
    /// Checks the host's release zip <paramref name="zip"/> and the release's <paramref name="files"/> before anything copies them, as
    /// <c>install.sh</c> does: the attestation among the files (<see cref="ReleaseTrust.BundleFile"/>) checks against <paramref name="trust"/>, it names
    /// the zip and every other file, and the release's <see cref="SumsFile"/> among the files lists each of them with its hash. A missing file, a file
    /// the attestation does not name, or another hash fails naming the file. Returns what the attestation names.
    /// Design: docs/host-service.md#signed-releases
    /// </summary>
    public static AttestedSubjects CheckFiles(string zip, IReadOnlyList<string> files, ReleaseTrust trust)
    {
        string? Given(string name) => files.FirstOrDefault(f => string.Equals(Path.GetFileName(f), name, StringComparison.Ordinal));
        var bundle = Given(ReleaseTrust.BundleFile)
            ?? throw new HostSettingsException($"{zip}: the release's attestation {ReleaseTrust.BundleFile} is not among its files, so nothing shows that {trust.Describe()} made the release; " +
                $"give it with --release-file {ReleaseTrust.BundleFile}. Nothing was installed.");
        var sums = Given(SumsFile)
            ?? throw new HostSettingsException($"{zip}: the release's {SumsFile} is not among its files, so the zip cannot be checked; give it with --release-file {SumsFile}. Nothing was installed.");
        foreach (var file in files.Prepend(zip))
            if (!File.Exists(file)) throw new HostSettingsException($"{file} is not there. Nothing was installed.");
        var attested = ReleaseAttestation.Verify(bundle, trust);
        var listed = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in File.ReadAllLines(sums))
        {
            // sha256sum's lines: <64 hex> <space><space or *><file name>
            var parts = line.Split(' ', 2, StringSplitOptions.TrimEntries);
            if (parts.Length == 2) listed[parts[1].TrimStart('*')] = parts[0].ToLowerInvariant();
        }
        foreach (var file in files.Where(f => f != bundle).Prepend(zip))
        {
            var hash = Hash(file);
            if (!attested.Names(hash))
                throw new HostSettingsException($"{file} has the SHA-256 {hash}, which the release's attestation {bundle} does not name: the file is not the one {trust.Describe()} made. Nothing was installed.");
            if (file == sums) continue;
            var name = Path.GetFileName(file);
            if (!listed.TryGetValue(name, out var expected)) throw new HostSettingsException($"{sums} does not list {name}, so it cannot be checked. Nothing was installed.");
            if (expected != hash)
                throw new HostSettingsException($"{file} has the SHA-256 {hash}, and the release's {SumsFile} lists {expected}: the file is not the release's. Nothing was installed.");
        }
        return attested;
    }

    /// <summary>The digests (<c>sha256:&lt;hex&gt;</c>) an attestation names.</summary>
    public static IReadOnlySet<string> Digests(AttestedSubjects attested) =>
        attested.Subjects.Where(s => s.Sha256 is not null).Select(s => "sha256:" + s.Sha256).ToHashSet(StringComparer.Ordinal);

    /// <summary>Why the release's attestation does not cover <paramref name="image"/>, or null when it names the image's digest.</summary>
    public static string? Unattested(string image, IReadOnlySet<string> attested)
    {
        var at = image.IndexOf('@', StringComparison.Ordinal);
        var digest = at < 0 ? image : image[(at + 1)..];
        if (!digest.StartsWith("sha256:", StringComparison.Ordinal))
            return $"{image} names no digest, and the host pulls and runs only an image a release's attestation names by its digest";
        return attested.Contains(digest) ? null : $"{image} is not an image the release's attestation names, so the host neither pulls nor runs it";
    }

    private static string Hash(string file)
    {
        using var stream = File.OpenRead(file);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    /// <summary>
    /// Checks that <paramref name="attested"/>, the digests of the release's attestation, names <paramref name="image"/>; then pulls it when the
    /// platform does not hold it, and checks that what the platform holds is the image the release names: an image named by its digest
    /// (<c>&lt;name&gt;@sha256:&lt;digest&gt;</c>) must carry that digest for that name, and one named by its id (<c>sha256:&lt;id&gt;</c>, an image
    /// built on this machine) must have that id. Returns null when it is, or why it is not; an image the attestation does not name is never pulled.
    /// </summary>
    public static async Task<string?> CheckImageAsync(IServiceContainers platform, string image, IReadOnlySet<string> attested, CancellationToken cancel)
    {
        if (Unattested(image, attested) is { } unattested) return unattested;
        var held = await platform.ImageAsync(image, cancel);
        if (held is null)
        {
            try
            {
                await platform.PullAsync(image, cancel);
            }
            catch (InvalidOperationException e)
            {
                return $"pulling {image} failed: {e.Message}";
            }
            held = await platform.ImageAsync(image, cancel);
            if (held is null) return $"{image} is not on this machine after the pull";
        }
        var at = image.IndexOf('@', StringComparison.Ordinal);
        if (at < 0)
            return held.Id == image ? null : $"{platform.Name} holds the image {held.Id} for {image}, which is not that image";
        var name = Normalize(image[..at]);
        var digest = image[(at + 1)..];
        if (held.RepoDigests.Any(d => d.IndexOf('@', StringComparison.Ordinal) is var i and > 0 && Normalize(d[..i]) == name && d[(i + 1)..] == digest)) return null;
        return $"{platform.Name} holds an image for {image} whose digests are {(held.RepoDigests.Count == 0 ? "none" : string.Join(", ", held.RepoDigests))}, not {digest}";
    }

    // Docker Hub's names as a reference may write them and as the engine reports them: docker.io/library/postgres is postgres
    private static string Normalize(string name)
    {
        foreach (var prefix in new[] { "docker.io/library/", "index.docker.io/library/", "docker.io/", "index.docker.io/" })
            if (name.StartsWith(prefix, StringComparison.Ordinal)) return name[prefix.Length..];
        return name.StartsWith("library/", StringComparison.Ordinal) ? name["library/".Length..] : name;
    }
}

/// <summary>
/// The images the host service may pull as it starts the services, the state container and sandboxed runs: those the attestations of the releases it
/// holds name by their digest. The releases are in <c>&lt;folders&gt;/releases/&lt;version&gt;</c>: the one <c>install.sh</c> or the VM's seed put
/// there, and those the host fetched for an upgrade the console asked for. An image the platform already holds is not pulled and not checked, so an
/// administrator who means to run an image no release attests pulls it before the host starts it.
/// Design: docs/host-service.md#signed-releases
/// </summary>
public sealed class HostAttestedImages(ReleaseTrust trust, IReadOnlyList<string> releaseFolders)
{
    /// <summary>
    /// The releases a host with these settings holds, checked against <paramref name="trust"/> (the suite's by default) with the commits the
    /// settings list.
    /// </summary>
    public static HostAttestedImages For(HostSettings settings, ReleaseTrust? trust = null) =>
        new((trust ?? ReleaseTrust.Suite).For(settings), [Path.Combine(settings.Folders, DbDataKit.Hosting.Startup.HostFolderNames.ReleasesFolder)]);

    /// <summary>
    /// Throws an <see cref="InvalidOperationException"/>, naming the image and the attestations the host holds, when none of them names
    /// <paramref name="image"/>'s digest; the platform's pull is then not made.
    /// </summary>
    public Task CheckAsync(string image, CancellationToken cancel)
    {
        var digests = new HashSet<string>(StringComparer.Ordinal);
        var held = new List<string>();
        foreach (var bundle in Bundles())
        {
            cancel.ThrowIfCancellationRequested();
            try
            {
                digests.UnionWith(HostRelease.Digests(ReleaseAttestation.Verify(bundle, trust)));
                held.Add(bundle);
            }
            catch (HostSettingsException e)
            {
                held.Add($"{bundle} (refused: {e.Message})");
            }
        }
        if (HostRelease.Unattested(image, digests) is { } why)
            throw new InvalidOperationException(
                $"The host does not pull {image}: {why}. The attestations the host holds: {(held.Count == 0 ? "none" : string.Join("; ", held))}. " +
                $"To run an image no release of {trust.Describe()} attests, pull it yourself (`docker pull {image}`) before the host starts it.");
        return Task.CompletedTask;
    }

    /// <summary>
    /// The release the services of <paramref name="settings"/> run, among the releases the host holds whose attestation checks: the newest one that
    /// names every service's image, or for a host with no service the newest one that names its runtime and vault images. Null when none does.
    /// </summary>
    public ReleaseImages? Running(HostSettings settings) => Newest(release => settings.Services.Count > 0
        ? settings.Services.All(s => release.Images.GetValueOrDefault(s.Name) == s.Image)
        : release.Runtime == settings.Runtime && release.Vault == settings.VaultImage);

    /// <summary>
    /// The newest release the host holds that the machine runs anything of: as <see cref="Running"/>, and also a release that names the image of one
    /// service (each release builds its own images), so a machine with one image of its own is still as new as its other services.
    /// </summary>
    public ReleaseImages? NewestInUse(HostSettings settings) => settings.Services.Count > 0
        ? Newest(release => settings.Services.Any(s => release.Images.GetValueOrDefault(s.Name) == s.Image))
        : Running(settings);

    private ReleaseImages? Newest(Func<ReleaseImages, bool> runs)
    {
        ReleaseImages? newest = null;
        DbDataKit.Update.ReleaseVersion? version = null;
        foreach (var bundle in Bundles())
        {
            ReleaseImages release;
            try
            {
                release = HostRelease.Read(Path.Combine(Path.GetDirectoryName(bundle)!, "images.json"), trust);
            }
            catch (HostSettingsException)
            {
                // a release that does not check is no release the services run
                continue;
            }
            if (!runs(release) || !DbDataKit.Update.ReleaseVersion.TryParse(release.Version, out var read)) continue;
            if (version is null || read > version) (newest, version) = (release, read);
        }
        return newest;
    }

    /// <summary>
    /// Keeps the files of a release given by the path of its <c>images.json</c> in the releases folder of <paramref name="settings"/>, so the host
    /// holds the release it upgraded to wherever the files came from. A release already held is left as it is.
    /// </summary>
    public static void Keep(string images, ReleaseImages release, HostSettings settings)
    {
        if (!HostReleaseSource.IsVersion(release.Version)) return;
        var folder = Path.Combine(settings.Folders, DbDataKit.Hosting.Startup.HostFolderNames.ReleasesFolder, release.Version);
        var from = Path.GetDirectoryName(Path.GetFullPath(images))!;
        if (string.Equals(from, Path.GetFullPath(folder), StringComparison.Ordinal) || File.Exists(Path.Combine(folder, ReleaseTrust.BundleFile))) return;
        Directory.CreateDirectory(folder);
        // the attestation last: the folder counts as a held release once it is there
        foreach (var file in new[] { "images.json", HostRelease.SumsFile, ReleaseTrust.BundleFile })
            File.Copy(Path.Combine(from, file), Path.Combine(folder, file), overwrite: true);
    }

    /// <summary>
    /// Marks each running service whose image no attestation the host holds names: <see cref="ServiceStatus.Build"/> says it runs an unreleased
    /// build of that service (<c>unreleased Runner build</c>), such as an image an administrator built or pulled on the machine.
    /// </summary>
    public IReadOnlyList<ServiceStatus> Mark(IReadOnlyList<ServiceStatus> statuses)
    {
        var digests = new HashSet<string>(StringComparer.Ordinal);
        foreach (var bundle in Bundles())
        {
            try
            {
                digests.UnionWith(HostRelease.Digests(ReleaseAttestation.Verify(bundle, trust)));
            }
            catch (HostSettingsException)
            {
                // an attestation that does not check names no released image
            }
        }
        return [.. statuses.Select(s => s.State == ServiceContainerState.Running && s.Image is { } image && HostRelease.Unattested(image, digests) is not null
            ? s with { Build = UnreleasedBuild(s.Service) }
            : s)];
    }

    /// <summary>The words for a running image no release attests: <c>unreleased console build</c>, <c>unreleased Runner build</c>.</summary>
    public static string UnreleasedBuild(string service) =>
        $"unreleased {(HostedService.Find(service) is { } suite ? suite.Word : service == HostStateServer.Service ? HostStateServer.Word : service == GatewayNetwork.Service ? GatewayNetwork.Word : service)} build";

    private IEnumerable<string> Bundles()
    {
        foreach (var folder in releaseFolders)
        {
            var own = Path.Combine(folder, ReleaseTrust.BundleFile);
            if (File.Exists(own)) yield return own;
            if (!Directory.Exists(folder)) continue;
            // the fetched releases, one folder per version; a fetch still under way is in <version>.new
            foreach (var version in Directory.EnumerateDirectories(folder).Where(d => !d.EndsWith(".new", StringComparison.Ordinal)).Order(StringComparer.Ordinal))
                if (Path.Combine(version, ReleaseTrust.BundleFile) is var bundle && File.Exists(bundle)) yield return bundle;
        }
    }
}
