using System.Security.Cryptography;
using System.Text;
using DbDataKit.Files;

namespace DbDataKit.Update;

public sealed record ManifestBuildOptions
{
    public string Product { get; init; } = "";
    public string Version { get; init; } = "";
    public string Channel { get; init; } = "";
    /// <summary>Artifact URLs are BaseUrl + "/" + file name.</summary>
    public string BaseUrl { get; init; } = "";
    public string? MinUpdater { get; init; }
    public bool RequiresConfigMigration { get; init; }
    public Dictionary<string, int> SchemaVersions { get; init; } = new();
    public List<string> Supersedes { get; init; } = new();
    public string? MinimumSafeVersion { get; init; }
    public bool Revoked { get; init; }
    public string? Notes { get; init; }
    public DateTimeOffset? Published { get; init; }
}

/// <summary>Builds a release manifest from a directory of artifacts (the rid inferred from the file name, the kind from the file's bytes and name).</summary>
public static class ManifestBuilder
{
    private static readonly string[] Rids = ["win-x64", "win-x86", "win-arm64", "linux-x64", "linux-arm64", "linux-musl-x64", "osx-x64", "osx-arm64"];
    private static readonly HashSet<string> Skip = new(StringComparer.OrdinalIgnoreCase) { "release.json", "release.json.sig", "SHA256SUMS", "SHA256SUMS.txt" };

    /// <summary>
    /// The kind of an artifact by its name: <c>.zip</c>; <c>.tar</c>, <c>.tar.gz</c>, <c>.tgz</c>, <c>.tar.xz</c>, <c>.txz</c>, <c>.tar.zst</c> and <c>.tzst</c> (a tarball);
    /// <c>.deb</c>; <c>.nupkg</c>; <c>.mcpb</c>; else a file.
    /// </summary>
    public static string InferKind(string fileName)
    {
        var n = fileName.ToLowerInvariant();
        if (n.EndsWith(".nupkg")) return ArtifactKinds.Nupkg;
        if (n.EndsWith(".mcpb")) return ArtifactKinds.Mcpb;
        if (n.EndsWith(".zip")) return ArtifactKinds.Zip;
        if (TarSuffixes.Any(n.EndsWith)) return ArtifactKinds.Tarball;
        if (n.EndsWith(".deb")) return ArtifactKinds.Deb;
        return ArtifactKinds.File;
    }

    private static readonly string[] TarSuffixes = [".tar", ".tar.gz", ".tgz", ".tar.xz", ".txz", ".tar.zst", ".tzst"];

    /// <summary>
    /// The kind of the artifact <paramref name="path"/>, read from its first bytes (<see cref="ArchiveUnpacker.Detect"/>), so a file whose name does not say what it holds gets the
    /// kind of its content. The name still decides where the bytes cannot: a <c>.nupkg</c> and an <c>.mcpb</c> file are zip files with a kind of their own, an <c>ar</c> file is a
    /// <c>.deb</c> only when it is named one (a static library is an <c>ar</c> file too), and a file whose bytes are no archive keeps the kind of its name.
    /// </summary>
    public static string InferKind(string fileName, string path)
    {
        var byName = InferKind(fileName);
        if (byName is ArtifactKinds.Nupkg or ArtifactKinds.Mcpb) return byName;
        return ArchiveUnpacker.Detect(path) switch
        {
            ArchiveKind.Zip => ArtifactKinds.Zip,
            ArchiveKind.Tar or ArchiveKind.TarGz or ArchiveKind.TarXz or ArchiveKind.TarZst => ArtifactKinds.Tarball,
            ArchiveKind.Deb when byName == ArtifactKinds.Deb => ArtifactKinds.Deb,
            ArchiveKind.Deb => ArtifactKinds.File,
            _ => byName,
        };
    }

    public static string? InferRid(string fileName)
        => Rids.OrderByDescending(r => r.Length).FirstOrDefault(r => fileName.Contains(r, StringComparison.OrdinalIgnoreCase));

    public static ReleaseManifest Build(ManifestBuildOptions o, string artifactsDir)
    {
        var channel = string.IsNullOrEmpty(o.Channel)
            ? ReleaseVersion.Parse(o.Version).Channel.ToString().ToLowerInvariant()
            : o.Channel.ToLowerInvariant();
        var artifacts = Directory.EnumerateFiles(artifactsDir)
            .Where(f => !Skip.Contains(Path.GetFileName(f)))
            .OrderBy(f => Path.GetFileName(f), StringComparer.Ordinal)
            .Select(f =>
            {
                var name = Path.GetFileName(f);
                using var fs = File.OpenRead(f);
                return new ReleaseArtifact
                {
                    Rid = InferRid(name), Kind = InferKind(name, f), Name = name,
                    Url = o.BaseUrl.TrimEnd('/') + "/" + Uri.EscapeDataString(name),
                    Sha256 = Convert.ToHexStringLower(SHA256.HashData(fs)), Size = new FileInfo(f).Length,
                };
            }).ToList();
        var m = new ReleaseManifest
        {
            Product = o.Product, Version = ReleaseVersion.Parse(o.Version).ToString(), Channel = channel,
            Published = o.Published ?? DateTimeOffset.UtcNow, MinUpdater = o.MinUpdater,
            RequiresConfigMigration = o.RequiresConfigMigration, SchemaVersions = o.SchemaVersions, Artifacts = artifacts,
            Supersedes = o.Supersedes, Revoked = o.Revoked, MinimumSafeVersion = o.MinimumSafeVersion, Notes = o.Notes,
        };
        m.Validate();
        return m;
    }

    public static byte[] ToBytes(ReleaseManifest m) => new UTF8Encoding(false).GetBytes(m.ToJson() + "\n");
}
