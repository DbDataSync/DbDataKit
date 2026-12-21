using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DbDataKit.VmKeeper;

/// <summary>How the last seed the guest applied ended, as <c>dbdatakit seed show --json</c> prints it and the keeper reads it.</summary>
/// <param name="Outcome">
/// <c>installed</c>, <c>upgraded</c> (the services moved to the release's images, with a way back), <c>held</c>, <c>restored</c> (a rollback's program
/// of before is back) or <c>failed</c> (the release named stays installed); <c>none</c> before any seed was applied.
/// </param>
/// <param name="Release">The release of the host's program installed now.</param>
/// <param name="Previous">The release of the program the seed keeps for a rollback, or null when it keeps none.</param>
/// <param name="Log">What the seed script said when it applied the seed.</param>
public sealed record SeedReport(
    [property: JsonPropertyName("outcome")] string Outcome,
    [property: JsonPropertyName("release")] string? Release,
    [property: JsonPropertyName("previous")] string? Previous,
    [property: JsonPropertyName("log")] string Log)
{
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

/// <summary>What a rollback of the host's release in the VM does, from what the seed keeps and the way back the host keeps.</summary>
/// <param name="RollBackServices">Roll the services back with the host's way back (<c>dbdatakit upgrade rollback</c>).</param>
/// <param name="RestoreProgram">Leave the mark for the next boot, at which the seed puts the program of before back.</param>
/// <param name="DropCopy">The seed's copy of the program of before no longer fits the services' images, and is dropped.</param>
/// <param name="Refusal">Why nothing is rolled back, or null.</param>
public sealed record SeedRollbackPlan(bool RollBackServices, bool RestoreProgram, bool DropCopy, string? Refusal);

/// <summary>
/// The seed's files in the guest (<see cref="GuestLayout.SeedFolder"/>): the report of the last seed applied, the program of before an upgrade with the
/// digest of the way back that upgrade kept, and the mark a rollback leaves so the next boot puts that program back.
/// Design: docs/vm-keeper.md#upgrading-the-hosts-release
/// </summary>
public sealed class GuestSeed(string root = "")
{
    private string Folder => root + GuestLayout.SeedFolder;
    private string Previous => Path.Combine(Folder, "previous");

    /// <summary>How the last seed ended, and the releases installed and kept.</summary>
    public SeedReport Report()
    {
        var outcome = Read(Path.Combine(Folder, "outcome"))?.Split(' ', 2)[0] ?? "none";
        return new SeedReport(outcome, Read(root + GuestLayout.SeedVersionFile), PreviousRelease, Read(Path.Combine(Folder, "log"), trim: false) ?? "");
    }

    /// <summary>The release of the program the seed keeps from before its last upgrade, or null.</summary>
    public string? PreviousRelease => Directory.Exists(Path.Combine(Previous, "program")) ? Read(Path.Combine(Previous, "version")) : null;

    /// <summary>
    /// What a rollback does now, given the record of the way back the host keeps at <paramref name="wayBackRecord"/> (missing when it keeps none).
    /// </summary>
    public SeedRollbackPlan Plan(string wayBackRecord)
    {
        var pending = File.Exists(wayBackRecord) ? Digest(wayBackRecord) : null;
        return Plan(PreviousRelease, Read(Path.Combine(Previous, "way-back")), pending);
    }

    /// <summary>
    /// What a rollback does: <paramref name="previous"/> is the release of the program the seed keeps (null when it keeps none),
    /// <paramref name="recorded"/> the digest of the way back the seed's upgrade kept (null when that upgrade changed no image), and
    /// <paramref name="pending"/> the digest of the way back the host keeps now (null when it keeps none).
    /// </summary>
    public static SeedRollbackPlan Plan(string? previous, string? recorded, string? pending)
    {
        if (previous is null)
            return pending is null
                ? new(false, false, false, "There is no upgrade to roll back: the host in the VM keeps no way back, and the seed keeps no program of before.")
                : new(true, false, false, null);
        if (recorded is null)
            // the seed's upgrade changed no image: a way back there now is a later upgrade's, and the program of before still fits once it is rolled back
            return pending is null ? new(false, true, false, null) : new(true, false, false, null);
        if (pending == recorded) return new(true, true, false, null);
        if (pending is null)
            return new(false, false, false, $"The host in the VM keeps no way back of its upgrade to the images of the release after {previous}: the upgrade was kept, " +
                "or a later upgrade replaced its way back. Nothing changed.");
        // a later upgrade replaced the seed's way back: rolling it back returns to images the program of before may not run
        return new(true, false, true, null);
    }

    /// <summary>Leaves the mark at which the next boot puts the program of before back.</summary>
    public void MarkRestore() => File.WriteAllText(Path.Combine(Folder, "restore"), "");

    /// <summary>Drops the seed's copy of the program of before.</summary>
    public void DropCopy()
    {
        if (Directory.Exists(Previous)) Directory.Delete(Previous, recursive: true);
    }

    private static string Digest(string file)
    {
        using var stream = File.OpenRead(file);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    private static string? Read(string file, bool trim = true) =>
        File.Exists(file) ? (trim ? File.ReadAllText(file).Trim() : File.ReadAllText(file)) is { Length: > 0 } text ? text : null : null;
}
