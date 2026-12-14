using System.Security.Cryptography;

namespace DbDataKit.Host;

/// <summary>
/// The checks the host makes of a release before it upgrades to it, by itself and whoever asked: the release's <c>images.json</c> must be listed with
/// its own hash in the release's <c>SHA256SUMS</c> beside it, and each image the platform holds after the pull must be the one the release names by
/// its digest. Anything that does not match stops the upgrade before a container is stopped.
/// Design: docs/host-service.md#upgrade-to-a-release
/// </summary>
public static class HostRelease
{
    /// <summary>The name of the release's list of hashes, beside its <c>images.json</c>.</summary>
    public const string SumsFile = "SHA256SUMS";

    /// <summary>
    /// Reads the release's <c>images.json</c> at <paramref name="path"/> after checking its hash against the <c>SHA256SUMS</c> in the same folder. A
    /// missing list, a list that does not name the file, or another hash fails naming both files.
    /// </summary>
    public static ReleaseImages Read(string path)
    {
        var full = Path.GetFullPath(path);
        var name = Path.GetFileName(full);
        var sums = Path.Combine(Path.GetDirectoryName(full)!, SumsFile);
        if (!File.Exists(full)) throw new HostSettingsException($"{full}: the release's image list is not there.");
        if (!File.Exists(sums))
            throw new HostSettingsException($"{full}: the release's {SumsFile} is not beside it, so the host cannot check the file; put the release's {SumsFile} in {Path.GetDirectoryName(full)}.");
        string? listed = null;
        foreach (var line in File.ReadAllLines(sums))
        {
            // sha256sum's lines: <64 hex> <space><space or *><file name>
            var parts = line.Split(' ', 2, StringSplitOptions.TrimEntries);
            if (parts.Length == 2 && parts[1].TrimStart('*') == name) listed = parts[0].ToLowerInvariant();
        }
        if (listed is null) throw new HostSettingsException($"{sums} does not list {name}, so the host cannot check it.");
        string actual;
        using (var stream = File.OpenRead(full)) actual = Convert.ToHexStringLower(SHA256.HashData(stream));
        if (actual != listed)
            throw new HostSettingsException($"{full} has the SHA-256 {actual}, and the release's {SumsFile} lists {listed}: the file is not the release's. The host upgrades nothing.");
        return HostInstall.ReadImages(full);
    }

    /// <summary>
    /// Pulls <paramref name="image"/> when the platform does not hold it, then checks that what the platform holds is the image the release names: an
    /// image named by its digest (<c>&lt;name&gt;@sha256:&lt;digest&gt;</c>) must carry that digest for that name, and one named by its id
    /// (<c>sha256:&lt;id&gt;</c>, an image built on this machine) must have that id. Returns null when it is, or why it is not.
    /// </summary>
    public static async Task<string?> CheckImageAsync(IServiceContainers platform, string image, CancellationToken cancel)
    {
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
