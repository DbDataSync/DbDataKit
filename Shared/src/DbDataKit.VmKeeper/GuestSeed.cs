using System.Text.Json;
using System.Text.Json.Serialization;

namespace DbDataKit.VmKeeper;

/// <summary>How the last seed the guest applied ended, as <c>dbdatakit seed show --json</c> prints it and the keeper reads it.</summary>
/// <param name="Outcome">
/// <c>installed</c>, <c>pending</c> (a newer seed's release waits for the host to apply it at its start), <c>applying</c> (the host applies it now),
/// <c>upgraded</c> (the host moved to the release by a handover, with a way back), <c>rolled-back</c> (an upgrade's way back is in place) or
/// <c>failed</c> (the release named stays); <c>none</c> before any seed was applied.
/// </param>
/// <param name="Release">The release the host runs now.</param>
/// <param name="Previous">The release a rollback goes back to, or null when there is no way back.</param>
/// <param name="Log">What the seed script and the host said while they applied the seed.</param>
/// <param name="Applied">The id of the last seed disk the seed script applied, which the keeper waits for after it wrote a new one.</param>
public sealed record SeedReport(
    [property: JsonPropertyName("outcome")] string Outcome,
    [property: JsonPropertyName("release")] string? Release,
    [property: JsonPropertyName("previous")] string? Previous,
    [property: JsonPropertyName("log")] string Log,
    [property: JsonPropertyName("applied")] string? Applied = null)
{
    /// <summary>Whether the seed's work has ended: the host applied it, or it failed.</summary>
    [JsonIgnore]
    public bool Settled => Outcome is not ("pending" or "applying");

    /// <summary>Whether the seed's work ended as it should.</summary>
    [JsonIgnore]
    public bool Ok => Outcome != "failed";

    /// <summary>The report as one line of JSON.</summary>
    public string ToJson() => JsonSerializer.Serialize(this);

    /// <summary>The report the guest printed; anything else is refused naming what came.</summary>
    public static SeedReport Parse(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<SeedReport>(json) is { Outcome: not null } report
                ? report
                : throw new VmKeeperException($"The host in the VM answered `seed show --json` with no outcome: {json.Trim()}");
        }
        catch (JsonException e)
        {
            throw new VmKeeperException($"The host in the VM answered `seed show --json` with something that is not its report: {json.Trim()}", e);
        }
    }
}

/// <summary>
/// The seed's files in the guest (<see cref="GuestLayout.SeedFolder"/>), in the host's folders, where the seed script and the host's container both
/// read and write them: the report of the last seed (<c>outcome</c>, <c>log</c>), the release the host runs (<c>version</c>) and the one a rollback
/// goes back to (<c>previous</c>), and the release a newer seed leaves for the host to apply at its start (<c>pending</c>).
/// Design: docs/vm-keeper.md#upgrading-the-hosts-release
/// </summary>
public sealed class GuestSeed(string root = "")
{
    private string Folder => root + GuestLayout.SeedFolder;
    private string Outcome => Path.Combine(Folder, "outcome");
    private string Log => Path.Combine(Folder, "log");
    private string Version => root + GuestLayout.SeedVersionFile;
    private string PreviousFile => Path.Combine(Folder, "previous");
    private string PendingFile => root + GuestLayout.SeedPendingFile;

    /// <summary>How the last seed ended, and the releases the host runs and goes back to.</summary>
    public SeedReport Report()
    {
        var outcome = Read(Outcome)?.Split(' ', 2)[0] ?? "none";
        return new SeedReport(outcome, Read(Version), Read(PreviousFile), Read(Log, trim: false) ?? "", Read(Path.Combine(Folder, "applied")));
    }

    /// <summary>The release a newer seed left for the host to apply, or null.</summary>
    public string? Pending => Read(PendingFile);

    /// <summary>The <c>images.json</c> of a release the seed put in the host's folders.</summary>
    public static string ImagesOf(string version) => $"{GuestLayout.ReleasesFolder}/{version}/images.json";

    /// <summary>
    /// Takes the pending release for the host to apply: the mark goes, so a host that starts later does not apply it again, and the outcome says
    /// the host applies it.
    /// </summary>
    public void Take(string version)
    {
        Write(Outcome, $"applying {version}");
        File.Delete(PendingFile);
    }

    /// <summary>Adds a line to the seed's log, which <c>dbdatakit seed show</c> prints.</summary>
    public void Say(string line) => File.AppendAllText(Log, line + "\n");

    /// <summary>Records that the host upgraded to <paramref name="version"/>: the release of before is the one a rollback goes back to.</summary>
    public void Upgraded(string version)
    {
        if (Read(Version) is { } before && before != version) Write(PreviousFile, before);
        Write(Version, version);
        Write(Outcome, $"upgraded {version}");
    }

    /// <summary>Records that the upgrade to <paramref name="version"/> failed: the release of before stays.</summary>
    public void Failed(string version) => Write(Outcome, $"failed {Read(Version) ?? version}");

    /// <summary>Records a rollback: the host runs the release of before again, and there is no way back left.</summary>
    public void RolledBack()
    {
        if (Read(PreviousFile) is not { } previous) return;
        Write(Version, previous);
        File.Delete(PreviousFile);
        Write(Outcome, $"rolled-back {previous}");
    }

    /// <summary>Records that the upgrade is kept: there is no way back left.</summary>
    public void Finished() => File.Delete(PreviousFile);

    /// <summary>Whether this machine is a VM the keeper keeps, whose seed this is.</summary>
    public bool InVm => Directory.Exists(Folder);

    private static void Write(string file, string text)
    {
        File.WriteAllText(file + ".new", text + "\n");
        File.Move(file + ".new", file, overwrite: true);
    }

    private static string? Read(string file, bool trim = true) =>
        File.Exists(file) ? (trim ? File.ReadAllText(file).Trim() : File.ReadAllText(file)) is { Length: > 0 } text ? text : null : null;
}
