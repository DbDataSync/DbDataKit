using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using DbDataKit.Host;

namespace DbDataKit.VmKeeper;

/// <summary>What a new VM is made of.</summary>
/// <param name="Name">The VM's name, also its host name.</param>
/// <param name="Os">The operating system (<see cref="OsSystems"/>).</param>
/// <param name="OsVersion">The pinned release of it to boot.</param>
/// <param name="Image">The vendor's image file of that release, checked against the pin.</param>
/// <param name="Release">The host's release: its version, its zip and its files (<c>images.json</c>, <c>SHA256SUMS</c>, <c>release.sigstore.json</c>).</param>
/// <param name="HostSettings">The first <c>host.yaml</c>, or null for one <c>dbdatakit settings init</c> writes from the release's images.</param>
/// <param name="ImageArchives">Image archives (<c>docker save</c>) the guest loads before the host starts, for a machine that pulls nothing.</param>
/// <param name="ExtraIgnition">An administrator's own Ignition configuration, merged into the keeper's, or null.</param>
public sealed record VmCreate(
    string Name, string Os, string OsVersion, string Image, HostRelease Release, string? HostSettings, IReadOnlyList<string> ImageArchives, string? ExtraIgnition)
{
    public int Cpus { get; init; } = 2;
    public int MemoryMib { get; init; } = 4096;
    public int DataGib { get; init; } = 40;
    public IReadOnlyList<PortForward> Ports { get; init; } = [];

    /// <summary>gVisor's own archive of the pinned release (<see cref="GvisorPin"/>), which the seed installs in the VM, or null for a VM whose sandboxed runs run on <c>runc</c>.</summary>
    public string? GvisorArchive { get; init; }

    /// <summary>
    /// Whether the machine is to join a console on another machine: the new VM's host starts no service until <see cref="VmKeeper.JoinAsync"/> has had
    /// it join.
    /// </summary>
    public bool JoinPending { get; init; }
}

/// <summary>
/// The host's release the keeper checks and the seed disk carries: the release's zip, which names its version and which the release's files list, and
/// those files (<c>images.json</c>, <c>SHA256SUMS</c>, <c>release.sigstore.json</c>). The seed carries the files, not the zip: the host in the VM runs
/// from the host image <c>images.json</c> names. <c>TrustedCommits</c> are the commits the host in the VM trusts a release of besides the suite's
/// own (<c>trusted_release_commits</c>).
/// </summary>
public sealed record HostRelease(string Version, string Zip, IReadOnlyList<string> Files, IReadOnlyList<string>? TrustedCommits = null)
{
    /// <summary>The host image the release's <c>images.json</c> names; a release without one is refused naming the file.</summary>
    public string HostImage()
    {
        var images = Files.FirstOrDefault(f => Path.GetFileName(f) == "images.json")
            ?? throw new VmKeeperException("The release's images.json is not among its files (--release-file images.json): it names the host image the VM runs.");
        try
        {
            return HostInstall.ReadImages(images).Host
                ?? throw new VmKeeperException($"{images} names no host image (`images.host`), which the VM runs the host from.");
        }
        catch (HostSettingsException e)
        {
            throw new VmKeeperException(e.Message, e);
        }
    }
}

/// <summary>The keeper's record of a VM (<c>vm.json</c> in the VM's folder, schema <c>vm/1</c>).</summary>
public sealed record VmRecord
{
    /// <summary>The schema the keeper reads; a record of another is refused naming both.</summary>
    public const string CurrentSchema = "vm/1";

    [JsonPropertyName("schema")] public string Schema { get; init; } = CurrentSchema;
    [JsonPropertyName("name")] public required string Name { get; init; }
    [JsonPropertyName("os")] public required string Os { get; init; }
    [JsonPropertyName("system")] public required VmSystem System { get; init; }
    [JsonPropertyName("previous")] public VmSystem? Previous { get; init; }
    [JsonPropertyName("cpus")] public required int Cpus { get; init; }
    [JsonPropertyName("memory_mib")] public required int MemoryMib { get; init; }
    [JsonPropertyName("data_gib")] public required int DataGib { get; init; }
    [JsonPropertyName("context_id")] public required uint ContextId { get; init; }
    [JsonPropertyName("ports")] public required IReadOnlyList<string> Ports { get; init; }
    [JsonPropertyName("release")] public required string Release { get; init; }

    /// <summary>
    /// The generation of the seed script the VM's Ignition configuration installed (<see cref="Ignition.SeedGeneration"/>); 0 in the record of a VM an
    /// earlier keeper made, whose script does not upgrade the host's release.
    /// </summary>
    [JsonPropertyName("seed_script")] public int SeedScript { get; init; }
}

/// <summary>A release of the operating system and the system disk that boots it.</summary>
public sealed record VmSystem([property: JsonPropertyName("version")] string Version, [property: JsonPropertyName("disk")] string Disk);

/// <summary>How a stop ended.</summary>
public enum VmStopped
{
    /// <summary>The guest shut down and the VM went off.</summary>
    ShutDown,

    /// <summary>The guest shut down and the platform did not turn the VM off within the grace, so the keeper did.</summary>
    TurnedOffAfterShutdown,

    /// <summary>The guest still ran and the keeper turned the VM off, as it was told to.</summary>
    TurnedOff,
}

/// <summary>
/// Keeps one VM in a folder of its own: makes its disks and its Ignition configuration, starts and stops it, upgrades it to another pinned release of
/// its operating system by booting a fresh system disk on that release's image while the data disk stays, goes back to the system disk of before, and
/// passes <c>dbdatakit</c> commands to the Linux host inside through the channel. The platform under it is <see cref="IVirtualMachines"/>.
/// Design: docs/vm-keeper.md
/// </summary>
public sealed class VmKeeper(string folder, IVirtualMachines platform, IReadOnlyList<OsImage>? pinned = null, GvisorPin? gvisorPin = null)
{
    private readonly IReadOnlyList<OsImage> images = pinned ?? OsImages.All;
    private readonly GvisorPin gvisor = gvisorPin ?? GvisorPin.Current;

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    /// <summary>The VM's folder.</summary>
    public string Folder { get; } = Path.GetFullPath(folder);

    /// <summary>The name of the keeper's record in a VM's folder.</summary>
    public const string RecordFileName = "vm.json";

    private string RecordFile => Path.Combine(Folder, RecordFileName);
    private string KeyFile => Path.Combine(Folder, "channel.key");
    private string IgnitionFile => Path.Combine(Folder, "ignition.json");
    private string DataDisk => Path.Combine(Folder, "data." + platform.DiskExtension);
    private string SeedArchive => Path.Combine(Folder, "seed.img");
    private string? SeedFile => platform.SeedDiskOf(SeedArchive) is var disk && File.Exists(disk) ? disk : null;
    private string ImagesFolder => Path.Combine(Folder, "images");

    // the seed disk of a release, with gVisor's archive when one is given (checked against the pin before anything changed)
    private string WriteSeed(HostRelease release, string hostImage, string? hostSettings, IReadOnlyList<string> imageArchives, string? gvisorArchive, bool joinPending = false) =>
        SeedDisk.Write(SeedArchive, release.Version, hostImage, release.Files, hostSettings, imageArchives, release.TrustedCommits,
            gvisorArchive is null ? null : (gvisorArchive, gvisor), joinPending);

    /// <summary>
    /// Makes the VM: checks the image against its pin and keeps a read-only copy, makes the system disk on it, an empty data disk, the seed disk and the
    /// Ignition configuration with a new channel key, and writes the record. A folder that holds a VM already is refused, and so is a gVisor archive
    /// that is not the pinned one.
    /// </summary>
    public async Task<VmRecord> CreateAsync(VmCreate create, CancellationToken ct)
    {
        if (File.Exists(RecordFile)) throw new VmKeeperException($"{Folder} holds the VM {Read().Name} already.");
        CheckName(create.Name);
        if (create.GvisorArchive is { } archive) GvisorFiles.Check(archive, gvisor);
        var image = OsImages.Find(images, create.Os, create.OsVersion, platform.ImagePlatform);
        Directory.CreateDirectory(Folder);
        RestrictToOwner(Folder, folder: true);
        var baseImage = await KeepImageAsync(image, create.Image, ct);

        var system = new VmSystem(create.OsVersion, $"system-{create.OsVersion}.{platform.DiskExtension}");
        var record = new VmRecord
        {
            Name = create.Name,
            Os = create.Os,
            System = system,
            Cpus = create.Cpus,
            MemoryMib = create.MemoryMib,
            DataGib = create.DataGib,
            ContextId = ContextIdOf(Folder),
            Ports = create.Ports.Select(p => p.ToString()).ToList(),
            Release = create.Release.Version,
            SeedScript = Ignition.SeedGeneration,
        };

        var key = RandomNumberGenerator.GetBytes(32);
        WriteOwnerOnly(KeyFile, Encoding.UTF8.GetBytes(Convert.ToBase64String(key)));
        var extra = create.ExtraIgnition is null ? null : await File.ReadAllTextAsync(create.ExtraIgnition, ct);
        var guest = platform.Guest(Machine(record));
        WriteOwnerOnly(IgnitionFile, Encoding.UTF8.GetBytes(Ignition.Write(create.Name, create.Os, key, extra, guest)));
        if (extra is not null) WriteOwnerOnly(Path.Combine(Folder, "ignition-extra.json"), Encoding.UTF8.GetBytes(extra));
        WriteSeed(create.Release, create.Release.HostImage(), create.HostSettings, create.ImageArchives, create.GvisorArchive, create.JoinPending);
        platform.MakeSeedDisk(SeedArchive);

        await platform.CreateOverlayAsync(baseImage, Path.Combine(Folder, system.Disk), ct);
        await platform.CreateDiskAsync(DataDisk, create.DataGib, ct);
        Write(record);
        return record;
    }

    /// <summary>Starts the VM.</summary>
    public async Task StartAsync(CancellationToken ct) => await platform.StartAsync(Machine(Read()), ct);

    /// <summary>
    /// Shuts the VM down: asks the guest to shut down and waits up to <paramref name="grace"/> for the VM to be off. A VM still not off then is turned
    /// off when the platform sees its guest down, or with <paramref name="force"/>, as pulling its power would; otherwise the VM is left running and
    /// the stop is refused, since turning off a guest that still runs can lose what it had not written to its disks.
    /// Design: docs/vm-keeper.md#stopping-the-vm
    /// </summary>
    public Task<VmStopped> StopAsync(TimeSpan grace, bool force, CancellationToken ct) => StopAsync(Machine(Read()), grace, force, ct);

    private async Task<VmStopped> StopAsync(VirtualMachine machine, TimeSpan grace, bool force, CancellationToken ct)
    {
        if (!await platform.IsRunningAsync(machine, ct)) return VmStopped.ShutDown;
        await platform.RequestShutdownAsync(machine, ct);
        var deadline = DateTime.UtcNow + grace;
        while (true)
        {
            if (!await platform.IsRunningAsync(machine, ct)) return VmStopped.ShutDown;
            if (DateTime.UtcNow >= deadline) break;
            await Task.Delay(PollInterval, ct);
        }
        if (await platform.GuestDownAsync(machine, ct))
        {
            await platform.TurnOffAsync(machine, ct);
            return VmStopped.TurnedOffAfterShutdown;
        }
        if (!force)
            throw new VmKeeperException($"The guest of the VM {machine.Name} did not shut down within {grace.TotalSeconds:0} s and still runs, so the keeper did not turn it off. " +
                "Look at its console for what holds the shutdown, and stop it again; `dbdatakit vm stop --force` turns it off as pulling its power would, which loses what the guest had not written to its disks.");
        await platform.TurnOffAsync(machine, ct);
        return VmStopped.TurnedOff;
    }

    // how often a stop looks whether the VM is off
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(1);

    /// <summary>The record and whether the VM runs.</summary>
    public async Task<(VmRecord Record, bool Running)> StatusAsync(CancellationToken ct)
    {
        var record = Read();
        return (record, await platform.IsRunningAsync(Machine(record), ct));
    }

    /// <summary>
    /// Upgrades the VM to the pinned release <paramref name="version"/> of its operating system: checks the image, shuts the VM down, makes a fresh system
    /// disk on the new image, keeps the system disk of before as the way back (dropping an older one), and starts the VM, whose first boot on the new disk
    /// applies the Ignition configuration again and mounts the same data disk. An image of another operating system, or the release the VM runs, is
    /// refused.
    /// </summary>
    public async Task<VmRecord> UpgradeAsync(string version, string imageFile, TimeSpan grace, CancellationToken ct)
    {
        var record = Read();
        if (version == record.System.Version) throw new VmKeeperException($"The VM {record.Name} runs {record.Os} {version} already.");
        var image = OsImages.Find(images, record.Os, version, platform.ImagePlatform);
        var baseImage = await KeepImageAsync(image, imageFile, ct);
        var machine = Machine(record);
        await StopAsync(machine, grace, force: false, ct);

        var system = new VmSystem(version, $"system-{version}.{platform.DiskExtension}");
        var disk = Path.Combine(Folder, system.Disk);
        File.Delete(disk);
        await platform.CreateOverlayAsync(baseImage, disk, ct);
        if (record.Previous is { } older && older.Disk != record.System.Disk) File.Delete(Path.Combine(Folder, older.Disk));
        var upgraded = record with { System = system, Previous = record.System };
        Write(upgraded);
        await platform.StartAsync(Machine(upgraded), ct);
        return upgraded;
    }

    /// <summary>
    /// Goes back to the system disk the VM ran before its last upgrade, as it was when the VM was shut down for the upgrade, and drops the newer one. The
    /// data disk is the same, so what the services wrote since the upgrade stays.
    /// </summary>
    public async Task<VmRecord> RollbackAsync(TimeSpan grace, CancellationToken ct)
    {
        var record = Read();
        var previous = record.Previous ?? throw new VmKeeperException($"The VM {record.Name} has no system disk of before an upgrade to go back to.");
        if (!File.Exists(Path.Combine(Folder, previous.Disk))) throw new VmKeeperException($"{Path.Combine(Folder, previous.Disk)}, the system disk of {record.Os} {previous.Version}, is not there.");
        await StopAsync(Machine(record), grace, force: false, ct);
        var back = record with { System = previous, Previous = null };
        Write(back);
        File.Delete(Path.Combine(Folder, record.System.Disk));
        await platform.StartAsync(Machine(back), ct);
        return back;
    }

    /// <summary>
    /// How long the keeper waits for the seed's work after a start that applies a seed: the seed loads its images, and the host applies the release by an
    /// upgrade and a handover once it is ready.
    /// </summary>
    public static readonly TimeSpan SeedWait = TimeSpan.FromMinutes(45);

    /// <summary>
    /// Moves the host in the VM to <paramref name="release"/>: shuts the VM down (never forcing it), writes a new seed disk with the release's files and
    /// <paramref name="imageArchives"/>, and gVisor's archive <paramref name="gvisorArchive"/> when given, and starts the VM, whose seed loads the
    /// images, puts gVisor in place and leaves the release for the host; the host applies it at its start by an upgrade with a way back and a handover
    /// to the release's host image. The keeper waits for the seed's report to settle. The VM is left running. A VM an earlier keeper made, the release
    /// it runs, or a gVisor archive that is not the pinned one is refused before anything changes; without an archive the VM keeps its gVisor.
    /// Design: docs/vm-keeper.md#upgrading-the-hosts-release
    /// </summary>
    public async Task<(VmRecord Record, SeedReport Report)> UpgradeReleaseAsync(HostRelease release, IReadOnlyList<string> imageArchives, TimeSpan grace, CancellationToken ct, string? gvisorArchive = null)
    {
        var record = ReadForRelease();
        if (release.Version == record.Release) throw new VmKeeperException($"The host in the VM {record.Name} runs release {release.Version} already.");
        var hostImage = release.HostImage();
        if (gvisorArchive is not null) GvisorFiles.Check(gvisorArchive, gvisor);
        await StopAsync(Machine(record), grace, force: false, ct);
        var seedId = WriteSeed(release, hostImage, null, imageArchives, gvisorArchive);
        platform.MakeSeedDisk(SeedArchive);
        await platform.StartAsync(Machine(record), ct);
        var report = await SettledReportAsync(ct, seedId);
        var now = record with { Release = report.Release ?? record.Release };
        Write(now);
        return (now, report);
    }

    /// <summary>
    /// Goes back from the host's last release upgrade in the VM: runs <c>dbdatakit upgrade rollback</c> with <paramref name="options"/> in the VM
    /// through the channel, which puts the way back of the services' state and host folders in place and hands the host back to the host image of
    /// before. The VM runs on; nothing restarts it. A rollback the guest refuses changes nothing.
    /// Design: docs/vm-keeper.md#upgrading-the-hosts-release
    /// </summary>
    /// <returns>The record, the seed's report after the rollback (null when the guest refused it), and the exit code of the guest's rollback.</returns>
    public async Task<(VmRecord Record, SeedReport? Report, int Code)> RollbackReleaseAsync(IReadOnlyList<string> options, Stream? input, Stream output, Stream error, CancellationToken ct)
    {
        var record = ReadForRelease();
        int code;
        SeedReport? settled = null;
        try
        {
            code = await RunAsync(["upgrade", "rollback", .. options], input, output, error, SeedWait, ct);
        }
        catch (VmKeeperException e) when (e.CommandEndUnknown)
        {
            // the host that ran the rollback hands over to the host of before and stops, and the channel it served can close before the exit code
            // came: the seed's report says whether the rollback happened
            var after = await SettledReportAsync(ct);
            if (after.Outcome != "rolled-back" || after.Release == record.Release)
                throw new VmKeeperException($"{e.Message} The seed in the VM says {after.Outcome}, and its host runs release {after.Release ?? "(none)"}: {after.Log.Trim()}", e);
            (code, settled) = (0, after);
        }
        if (code != 0) return (record, null, code);
        // the host that handed back runs now: its channel answers once the host of before has taken over
        var report = settled ?? await SettledReportAsync(ct);
        var now = record with { Release = report.Release ?? record.Release };
        Write(now);
        return (now, report, 0);
    }

    /// <summary>The guest's report of the last seed it applied (<c>dbdatakit seed show --json</c>), waiting for its channel as <see cref="SeedWait"/> says.</summary>
    public async Task<SeedReport> SeedReportAsync(CancellationToken ct)
    {
        using var said = new MemoryStream();
        using var problem = new MemoryStream();
        var code = await RunAsync(["seed", "show", "--json"], null, said, problem, SeedWait, ct);
        var text = Encoding.UTF8.GetString(said.ToArray());
        if (text.Trim().Length == 0)
            throw new VmKeeperException($"The host in the VM answered `seed show` with exit code {code} and no report: {Encoding.UTF8.GetString(problem.ToArray()).Trim()}");
        return SeedReport.Parse(text);
    }

    // the seed's report once the host has applied the seed or it failed, asked every five seconds within the seed's wait; with the id of a seed
    // disk the keeper just wrote, the report of an earlier seed is not this one's, so the keeper waits until the seed script has applied that disk
    private async Task<SeedReport> SettledReportAsync(CancellationToken ct, string? seedId = null)
    {
        var deadline = DateTime.UtcNow + SeedWait;
        while (true)
        {
            SeedReport report;
            try
            {
                report = await SeedReportAsync(ct);
            }
            catch (VmKeeperException) when (DateTime.UtcNow < deadline)
            {
                // a host hands over to the next one: the channel goes away for a moment
                await Task.Delay(TimeSpan.FromSeconds(5), ct);
                continue;
            }
            if (report.Settled && (seedId is null || report.Applied == seedId)) return report;
            if (DateTime.UtcNow >= deadline)
                throw new VmKeeperException($"The host in the VM has not applied the seed's release within {SeedWait.TotalMinutes:0} minutes (the seed says {report.Outcome}): {report.Log.Trim()}");
            await Task.Delay(TimeSpan.FromSeconds(5), ct);
        }
    }

    // the record of a VM whose seed script upgrades the host's release
    private VmRecord ReadForRelease()
    {
        var record = Read();
        if (record.SeedScript < Ignition.SeedGeneration)
            throw new VmKeeperException($"The VM {record.Name} in {Folder} was made by an earlier keeper, whose seed script does not upgrade the host's release, and the keeper does not change it. " +
                "Make the VM again with this release: export the master key from the host in it (`dbdatakit key export <file>`), move the folder aside, make the VM " +
                "(`dbdatakit service install` on Windows, `dbdatakit vm create` on Linux) and import the key (`dbdatakit key import <file>`). The services' state stays in the old VM.");
        return record;
    }

    /// <summary>
    /// Has the host of a new VM join a console on another machine, with <paramref name="words"/> (<c>join ...</c>) and <paramref name="input"/> as its
    /// standard input: starts the VM, waits until the host in its container is ready (it starts no service while the join is to make,
    /// <see cref="VmCreate.JoinPending"/>), and runs the command in it. Returns the command's exit code. A join that fails shuts the VM down again, so
    /// no service runs; the host still has the join to make, and takes it at the VM's next start.
    /// Design: docs/vm-keeper.md#a-machine-that-joins-a-console
    /// </summary>
    public async Task<int> JoinAsync(IReadOnlyList<string> words, Stream? input, Stream output, Stream error, TimeSpan grace, CancellationToken ct)
    {
        await StartAsync(ct);
        await HostReadyAsync(ct);
        var code = await RunAsync(words, input, output, error, TimeSpan.Zero, ct);
        if (code != 0) await StopAsync(grace, force: false, ct);
        return code;
    }

    // `container health` answers 0 once the host in its container is ready, which its first start makes some minutes after the VM's
    private async Task HostReadyAsync(CancellationToken ct)
    {
        var deadline = DateTime.UtcNow + SeedWait;
        while (true)
        {
            using var said = new MemoryStream();
            using var problem = new MemoryStream();
            var code = -1;
            try
            {
                code = await RunAsync(["container", "health"], null, said, problem, SeedWait, ct);
            }
            catch (VmKeeperException) when (DateTime.UtcNow < deadline)
            {
                // recovery: the channel is not up yet, or closed while the host starts; asked again
            }
            if (code == 0) return;
            if (DateTime.UtcNow >= deadline)
                throw new VmKeeperException($"The host in the VM {Read().Name} is not ready after {SeedWait.TotalMinutes:0} minutes, so it was not asked to join: " +
                    $"{Encoding.UTF8.GetString(problem.ToArray()).Trim()}");
            await Task.Delay(TimeSpan.FromSeconds(2), ct);
        }
    }

    /// <summary>
    /// Runs <c>dbdatakit</c> with <paramref name="args"/> in the VM through the channel and returns its exit code. With a <paramref name="wait"/>, a channel
    /// that does not answer yet is tried again until it does or the time is up.
    /// </summary>
    public async Task<int> RunAsync(IReadOnlyList<string> args, Stream? input, Stream output, Stream error, TimeSpan wait, CancellationToken ct)
    {
        var record = Read();
        var key = GuestChannel.ReadKey(KeyFile);
        var connector = platform.Channel(Machine(record), GuestLayout.ChannelPort);
        var deadline = DateTime.UtcNow + wait;
        while (true)
        {
            GuestConnection connection;
            try
            {
                connection = await connector.ConnectAsync(ct);
            }
            catch (VmKeeperException) when (DateTime.UtcNow < deadline)
            {
                await Task.Delay(TimeSpan.FromSeconds(2), ct);
                continue;
            }
            await using (connection)
                return await GuestChannel.RunAsync(connection.Stream, key, args, input, output, error, connection.EndSending, ct);
        }
    }

    /// <summary>The record in the folder; a folder without one, or a record of another schema, is refused.</summary>
    public VmRecord Read()
    {
        if (!File.Exists(RecordFile)) throw new VmKeeperException($"{Folder} holds no VM ({RecordFile} is not there): make one with `dbdatakit vm create`.");
        var record = JsonSerializer.Deserialize<VmRecord>(File.ReadAllText(RecordFile))
            ?? throw new VmKeeperException($"{RecordFile} is empty.");
        if (record.Schema != VmRecord.CurrentSchema) throw new VmKeeperException($"{RecordFile} is of the schema {record.Schema}; this keeper reads {VmRecord.CurrentSchema}.");
        return record;
    }

    /// <summary>The machine the platform starts for <paramref name="record"/>.</summary>
    public VirtualMachine Machine(VmRecord record) => new(
        record.Name, Folder, record.Cpus, record.MemoryMib, Path.Combine(Folder, record.System.Disk), DataDisk, SeedFile,
        IgnitionFile, OsSystems.IgnitionFirmwareItem, record.ContextId, record.Ports.Select(PortForward.Parse).ToList());

    // vsock context ids 0 to 2 are reserved; each folder gets its own, so two VMs on one machine never take the same
    internal static uint ContextIdOf(string folder) => 3 + (BitConverter.ToUInt32(SHA256.HashData(Encoding.UTF8.GetBytes(folder)), 0) % 0x7FFF0000u);

    private async Task<string> KeepImageAsync(OsImage image, string file, CancellationToken ct)
    {
        OsImages.Check(image, file);
        Directory.CreateDirectory(ImagesFolder);
        var kept = Path.Combine(ImagesFolder, image.FileName);
        if (Path.GetFullPath(file) != kept)
        {
            if (File.Exists(kept)) OsImages.Check(image, kept);
            else
            {
                var partial = kept + ".copying";
                await using (var from = File.OpenRead(file))
                await using (var to = File.Create(partial))
                    await from.CopyToAsync(to, ct);
                File.Move(partial, kept);
            }
        }
        // the vendor's image is never written: every VM's system disk only reads it
        if (OperatingSystem.IsWindows()) File.SetAttributes(kept, File.GetAttributes(kept) | FileAttributes.ReadOnly);
        else File.SetUnixFileMode(kept, UnixFileMode.UserRead | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
        return kept;
    }

    private void Write(VmRecord record)
    {
        var partial = RecordFile + ".writing";
        File.WriteAllText(partial, JsonSerializer.Serialize(record, Json));
        File.Move(partial, RecordFile, overwrite: true);
    }

    private static void CheckName(string name)
    {
        if (name.Length is 0 or > 63 || !char.IsAsciiLetterLower(name[0]) || name.Any(c => !(char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-')))
            throw new VmKeeperException($"'{name}' is not a VM name: 1 to 63 lower-case letters, digits and dashes, starting with a letter (it is also the VM's host name).");
    }

    // the key and the Ignition configuration that carries it are readable by the keeper's account alone
    private static void WriteOwnerOnly(string path, byte[] contents)
    {
        var partial = path + ".writing";
        using (var stream = new FileStream(partial, FileMode.Create, FileAccess.Write))
        {
            RestrictToOwner(partial, folder: false);
            stream.Write(contents);
        }
        File.Move(partial, path, overwrite: true);
    }

    private static void RestrictToOwner(string path, bool folder)
    {
        if (OperatingSystem.IsWindows())
        {
            WindowsAccess.RestrictToAdministrators(path, folder);
            return;
        }
        File.SetUnixFileMode(path, folder ? UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute : UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }
}
