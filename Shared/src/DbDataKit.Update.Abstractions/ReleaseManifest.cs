using System.Text.Json;
using System.Text.Json.Serialization;

namespace DbDataKit.Update;

/// <summary>The kinds a release artifact has (<see cref="ReleaseArtifact.Kind"/>); <c>ManifestBuilder.InferKind</c> gives each file one.</summary>
public static class ArtifactKinds
{
    /// <summary>A service's program as a zip file, taken before a plain <see cref="Zip"/>.</summary>
    public const string ServiceZip = "service-zip";

    /// <summary>A zip file.</summary>
    public const string Zip = "zip";

    /// <summary>A tar file, with no compression or compressed with gzip, xz or zstd.</summary>
    public const string Tarball = "tarball";

    /// <summary>A Debian package.</summary>
    public const string Deb = "deb";

    /// <summary>A NuGet package.</summary>
    public const string Nupkg = "nupkg";

    /// <summary>An MCP bundle.</summary>
    public const string Mcpb = "mcpb";

    /// <summary>Any other file.</summary>
    public const string File = "file";

    /// <summary>The kinds the updater installs a release from: it takes the first artifact of the machine's rid with one of them, in the manifest's order, and unpacks it by its bytes.</summary>
    public static readonly string[] Installable = [ServiceZip, Zip, Tarball];
}

public sealed record ReleaseArtifact
{
    public string? Rid { get; init; }
    /// <summary>One of <see cref="ArtifactKinds"/>.</summary>
    public string Kind { get; init; } = ArtifactKinds.File;
    public string? Name { get; init; }
    public string Url { get; init; } = "";
    public string Sha256 { get; init; } = "";
    public long Size { get; init; }
    /// <summary>Optional per-artifact signature (informational; the manifest signature is the trust root).</summary>
    public string? Signature { get; init; }
}

/// <summary>The <c>dbdatakit-release/1</c> manifest. Trust comes from the detached signature over its exact bytes, never from parsing.</summary>
public sealed record ReleaseManifest
{
    public const string SchemaId = "dbdatakit-release/1";

    public string Schema { get; init; } = SchemaId;
    public string Product { get; init; } = "";
    public string Version { get; init; } = "";
    public string Channel { get; init; } = "stable";
    public DateTimeOffset? Published { get; init; }
    public string? MinUpdater { get; init; }
    public bool RequiresConfigMigration { get; init; }
    public Dictionary<string, int> SchemaVersions { get; init; } = new();
    public List<ReleaseArtifact> Artifacts { get; init; } = new();
    public List<string> Supersedes { get; init; } = new();
    public bool Revoked { get; init; }
    public string? MinimumSafeVersion { get; init; }
    public string? Notes { get; init; }

    public static JsonSerializerOptions JsonOptions { get; } = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Skip,
    };

    public ReleaseVersion ParsedVersion => ReleaseVersion.Parse(Version);

    public DbDataKit.Update.Channel ParsedChannel => Channel.ToLowerInvariant() switch
    {
        "stable" => DbDataKit.Update.Channel.Stable,
        "beta" => DbDataKit.Update.Channel.Beta,
        "snapshot" => DbDataKit.Update.Channel.Snapshot,
        _ => throw new FormatException($"Unknown channel '{Channel}'."),
    };

    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);

    /// <summary>
    /// Parse and structurally validate. Throws <see cref="FormatException"/> on any violation. <paramref name="source"/> is the file or address the
    /// bytes were read from, which a refusal of another schema names.
    /// </summary>
    public static ReleaseManifest Parse(ReadOnlySpan<byte> utf8, string? source = null)
    {
        ReleaseManifest? m;
        try { m = JsonSerializer.Deserialize<ReleaseManifest>(utf8, JsonOptions); }
        catch (JsonException ex) { throw new FormatException("Manifest is not valid JSON: " + ex.Message, ex); }
        if (m is null) throw new FormatException("Manifest is empty.");
        m.Validate(source);
        return m;
    }

    public void Validate(string? source = null)
    {
        if (Schema != SchemaId)
            throw new FormatException($"{(source is null ? "The manifest" : source + ":")} `schema` is '{Schema}', and this program reads {SchemaId}.");
        if (string.IsNullOrWhiteSpace(Product)) throw new FormatException("Manifest product is missing.");
        var v = ReleaseVersion.TryParse(Version, out var pv) ? pv : throw new FormatException($"Bad version '{Version}'.");
        var ch = ParsedChannel;
        if (v.Channel != ch) throw new FormatException($"Version '{Version}' does not belong on channel '{Channel}'.");
        if (MinimumSafeVersion is not null && !ReleaseVersion.TryParse(MinimumSafeVersion, out _))
            throw new FormatException($"Bad minimumSafeVersion '{MinimumSafeVersion}'.");
        foreach (var s in Supersedes)
            if (!ReleaseVersion.TryParse(s, out _)) throw new FormatException($"Bad supersedes entry '{s}'.");
        foreach (var a in Artifacts)
        {
            if (string.IsNullOrWhiteSpace(a.Url)) throw new FormatException("Artifact url is missing.");
            if (a.Sha256.Length != 64 || !a.Sha256.All(Uri.IsHexDigit)) throw new FormatException($"Artifact '{a.Url}' has a bad sha256.");
            if (a.Size < 0) throw new FormatException($"Artifact '{a.Url}' has a negative size.");
        }
    }

    public ReleaseArtifact? FindArtifact(string rid, params string[] kinds)
        => Artifacts.FirstOrDefault(a => string.Equals(a.Rid, rid, StringComparison.OrdinalIgnoreCase)
                                         && (kinds.Length == 0 || kinds.Contains(a.Kind, StringComparer.OrdinalIgnoreCase)));
}
