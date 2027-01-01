using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace DbDataKit.VmKeeper.Tests;

/// <summary>
/// The keeper over a stand-in platform: a VM is made from a pinned image whose hash is checked, upgraded to another release of its system with the
/// system disk of before kept as the way back and the data disk untouched, and rolled back to that disk; the mismatches (another system's release, the
/// release it runs, an image whose hash differs, a second VM in a folder, a record of another schema) are refused in words.
/// </summary>
public sealed class VmKeeperTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("vm-keeper-").FullName;
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public void Dispose() => Directory.Delete(root, recursive: true);

    private (string File, OsImage Pin) Image(string os, string version)
    {
        var file = Path.Combine(root, $"{os}-{version}.download");
        File.WriteAllText(file, $"the image of {os} {version}");
        using var stream = File.OpenRead(file);
        return (file, new OsImage(os, version, "qemu", $"https://example.invalid/{os}/{version}", Convert.ToHexStringLower(SHA256.HashData(stream)), null, null));
    }

    // a release whose images.json names the host image the seed carries
    private HostRelease Release(string version = "7")
    {
        var zip = Path.Combine(root, $"dbdatakit-v{version}-linux-x64.zip");
        var images = Path.Combine(root, "images.json");
        if (!File.Exists(zip)) File.WriteAllText(zip, "program");
        var digest = "@sha256:" + new string('4', 64);
        var names = string.Join(",", new[] { "console", "gateway", "runner", "workspace", "runtime", "egress", "state", "host" }
            .Select(n => $"\"{n}\":\"ghcr.io/example/dbdatakit-{n}{digest}\""));
        File.WriteAllText(images, $"{{\"schema\":\"dbdatakit-release-images/3\",\"version\":\"2026.12.20.900\",\"commit\":\"{new string('a', 40)}\",\"images\":{{{names}}}}}");
        return new HostRelease(version, zip, [images]);
    }

    // gVisor's pin the keepers of these tests check against: an archive whose text is "gvisor"
    private static readonly GvisorPin Gvisor = new("1", "https://example.invalid/gvisor.tar.bz2", Convert.ToHexStringLower(SHA512.HashData("gvisor"u8)),
        [("runsc", new string('0', 128))], "--platform=ptrace --network=none --host-uds=open");

    private string GvisorArchive(string text = "gvisor")
    {
        var archive = Path.Combine(root, $"gvisor-{Guid.NewGuid():N}.tar.bz2");
        File.WriteAllText(archive, text);
        return archive;
    }

    private (VmKeeper Keeper, FakePlatform Platform, Dictionary<string, (string File, OsImage Pin)> Images) Keeper()
    {
        var images = new Dictionary<string, (string, OsImage)>
        {
            ["1"] = Image(OsSystems.FedoraCoreOs, "1"),
            ["2"] = Image(OsSystems.FedoraCoreOs, "2"),
            ["3"] = Image(OsSystems.FedoraCoreOs, "3"),
            ["c"] = Image("another-system", "c"),
        };
        var platform = new FakePlatform();
        return (new VmKeeper(Path.Combine(root, "vm"), platform, images.Values.Select(i => i.Item2).ToList(), Gvisor), platform, images);
    }

    [Fact]
    public async Task An_upgrade_boots_a_fresh_system_disk_on_the_new_image_keeps_the_old_one_as_the_way_back_and_a_rollback_boots_it_again()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the keeper keeps its VMs on Linux so far");
        var (keeper, platform, images) = Keeper();
        var made = await keeper.CreateAsync(new VmCreate("suite", OsSystems.FedoraCoreOs, "1", images["1"].File, Release(), null, [], null)
        {
            Ports = [PortForward.Parse("7800")],
        }, Cancel);
        Assert.Equal(("1", "system-1.qcow2", (VmSystem?)null), (made.System.Version, made.System.Disk, made.Previous));
        Assert.Equal(VmRecord.CurrentSchema, made.Schema);
        Assert.Contains(("overlay", Path.Combine(keeper.Folder, "images", images["1"].Pin.FileName), Path.Combine(keeper.Folder, "system-1.qcow2")), platform.Calls);
        Assert.Contains(platform.Calls, c => c.Kind == "disk" && c.B == Path.Combine(keeper.Folder, "data.qcow2"));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(Path.Combine(keeper.Folder, "channel.key")));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(Path.Combine(keeper.Folder, "ignition.json")));
        Assert.False(File.GetUnixFileMode(Path.Combine(keeper.Folder, "images", images["1"].Pin.FileName)).HasFlag(UnixFileMode.UserWrite));
        await keeper.StartAsync(Cancel);

        var upgraded = await keeper.UpgradeAsync("2", images["2"].File, TimeSpan.FromSeconds(1), Cancel);
        Assert.Equal(("2", "1"), (upgraded.System.Version, upgraded.Previous!.Version));
        Assert.True(File.Exists(Path.Combine(keeper.Folder, "system-1.qcow2")));
        Assert.True(platform.Running);
        Assert.Equal(Path.Combine(keeper.Folder, "system-2.qcow2"), platform.Started!.SystemDisk);
        Assert.Equal(Path.Combine(keeper.Folder, "data.qcow2"), platform.Started.DataDisk);

        // a second upgrade drops the disk of two releases back
        var again = await keeper.UpgradeAsync("3", images["3"].File, TimeSpan.FromSeconds(1), Cancel);
        Assert.Equal(("3", "2"), (again.System.Version, again.Previous!.Version));
        Assert.False(File.Exists(Path.Combine(keeper.Folder, "system-1.qcow2")));

        var back = await keeper.RollbackAsync(TimeSpan.FromSeconds(1), Cancel);
        Assert.Equal(("2", (VmSystem?)null), (back.System.Version, back.Previous));
        Assert.Equal(Path.Combine(keeper.Folder, "system-2.qcow2"), platform.Started!.SystemDisk);
        Assert.False(File.Exists(Path.Combine(keeper.Folder, "system-3.qcow2")));
        var refused = await Assert.ThrowsAsync<VmKeeperException>(() => keeper.RollbackAsync(TimeSpan.FromSeconds(1), Cancel));
        Assert.Contains("no system disk of before an upgrade", refused.Message);
    }

    [Fact]
    public async Task A_new_vm_joins_a_console_once_its_host_is_ready_and_a_refused_join_shuts_it_down()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the keeper keeps its VMs on Linux so far");
        var (keeper, platform, images) = Keeper();
        await keeper.CreateAsync(new VmCreate("suite", OsSystems.FedoraCoreOs, "1", images["1"].File, Release(), null, [], null) { JoinPending = true }, Cancel);
        // not ready once, then ready, then the join
        platform.Answers.Enqueue(Answer("not ready", 1));
        platform.Answers.Enqueue(Answer("ready", 0));
        platform.Answers.Enqueue(Answer("joined", 0));
        var output = new MemoryStream();
        Assert.Equal(0, await keeper.JoinAsync(["join"], null, output, Stream.Null, TimeSpan.FromSeconds(1), Cancel));
        Assert.Equal("joined", Encoding.UTF8.GetString(output.ToArray()));
        Assert.True(platform.Running);

        await keeper.StopAsync(TimeSpan.FromSeconds(1), force: false, Cancel);
        platform.Answers.Enqueue(Answer("ready", 0));
        platform.Answers.Enqueue(Answer("refused", 1));
        Assert.Equal(1, await keeper.JoinAsync(["join"], null, output, Stream.Null, TimeSpan.FromSeconds(1), Cancel));
        Assert.False(platform.Running);
    }

    [Fact]
    public async Task Another_systems_release_the_release_it_runs_and_an_image_whose_hash_differs_are_refused()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the keeper keeps its VMs on Linux so far");
        var (keeper, _, images) = Keeper();
        await keeper.CreateAsync(new VmCreate("suite", OsSystems.FedoraCoreOs, "1", images["1"].File, Release(), null, [], null), Cancel);
        Assert.Contains("is not a pinned image", (await Assert.ThrowsAsync<VmKeeperException>(() => keeper.UpgradeAsync("c", images["c"].File, TimeSpan.Zero, Cancel))).Message);
        Assert.Contains("runs fedora-coreos 1 already", (await Assert.ThrowsAsync<VmKeeperException>(() => keeper.UpgradeAsync("1", images["1"].File, TimeSpan.Zero, Cancel))).Message);
        var wrong = await Assert.ThrowsAsync<VmKeeperException>(() => keeper.UpgradeAsync("2", images["3"].File, TimeSpan.Zero, Cancel));
        Assert.Contains("is not the pinned image of fedora-coreos 2", wrong.Message);
        Assert.Equal("1", keeper.Read().System.Version);
        Assert.Contains("holds the VM suite already",
            (await Assert.ThrowsAsync<VmKeeperException>(() => keeper.CreateAsync(new VmCreate("other", OsSystems.FedoraCoreOs, "1", images["1"].File, Release(), null, [], null), Cancel))).Message);
    }

    [Fact]
    public async Task A_record_of_another_schema_is_refused_naming_both()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the keeper keeps its VMs on Linux so far");
        var (keeper, _, images) = Keeper();
        await keeper.CreateAsync(new VmCreate("suite", OsSystems.FedoraCoreOs, "1", images["1"].File, Release(), null, [], null), Cancel);
        var file = Path.Combine(keeper.Folder, "vm.json");
        File.WriteAllText(file, File.ReadAllText(file).Replace("vm/1", "vm/9"));
        Assert.Contains("of the schema vm/9; this keeper reads vm/1", Assert.Throws<VmKeeperException>(keeper.Read).Message);
    }

    [Fact]
    public async Task A_vm_given_gvisors_archive_gets_a_seed_with_it_one_without_gets_a_seed_without_and_another_archive_is_refused_before_anything_is_made()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the keeper keeps its VMs on Linux so far");
        var (keeper, _, images) = Keeper();
        await keeper.CreateAsync(new VmCreate("suite", OsSystems.FedoraCoreOs, "1", images["1"].File, Release(), null, [], null) { GvisorArchive = GvisorArchive() }, Cancel);
        var seed = Path.Combine(keeper.Folder, "seed.img");
        Assert.Equal(["gvisor/SHA512SUMS", "gvisor/gvisor.tar.bz2", "gvisor/runtime-args"], SeedEntries(seed).Where(e => e.StartsWith("gvisor/", StringComparison.Ordinal)).Order(StringComparer.Ordinal));

        var other = new VmKeeper(Path.Combine(root, "vm-runc"), new FakePlatform(), images.Values.Select(i => i.Pin).ToList(), Gvisor);
        await other.CreateAsync(new VmCreate("suite", OsSystems.FedoraCoreOs, "1", images["1"].File, Release("8"), null, [], null), Cancel);
        Assert.DoesNotContain(SeedEntries(Path.Combine(other.Folder, "seed.img")), e => e.StartsWith("gvisor", StringComparison.Ordinal));

        var refused = new VmKeeper(Path.Combine(root, "vm-refused"), new FakePlatform(), images.Values.Select(i => i.Pin).ToList(), Gvisor);
        var e = await Assert.ThrowsAsync<VmKeeperException>(() => refused.CreateAsync(
            new VmCreate("suite", OsSystems.FedoraCoreOs, "1", images["1"].File, Release("9"), null, [], null) { GvisorArchive = GvisorArchive("another") }, Cancel));
        Assert.Contains("that gvisor.pin pins", e.Message);
        Assert.False(Directory.Exists(refused.Folder));
    }

    private static List<string> SeedEntries(string seed)
    {
        using var stream = File.OpenRead(seed);
        using var reader = new System.Formats.Tar.TarReader(stream);
        var names = new List<string>();
        while (reader.GetNextEntry() is { } entry) names.Add(entry.Name);
        return names;
    }

    [Fact]
    public async Task A_vm_an_earlier_keeper_made_is_refused_a_release_upgrade_naming_how_to_make_it_again_and_the_release_it_runs_is_refused()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the keeper keeps its VMs on Linux so far");
        var (keeper, platform, images) = Keeper();
        var made = await keeper.CreateAsync(new VmCreate("suite", OsSystems.FedoraCoreOs, "1", images["1"].File, Release(), null, [], null), Cancel);
        Assert.Equal(Ignition.SeedGeneration, made.SeedScript);
        Assert.Contains("runs release 7 already", (await Assert.ThrowsAsync<VmKeeperException>(() => keeper.UpgradeReleaseAsync(Release(), [], TimeSpan.Zero, Cancel))).Message);
        // a gVisor archive that is not the pinned one is refused before the VM is stopped
        Assert.Contains("that gvisor.pin pins", (await Assert.ThrowsAsync<VmKeeperException>(() =>
            keeper.UpgradeReleaseAsync(Release("8"), [], TimeSpan.Zero, Cancel, GvisorArchive("another")))).Message);

        var file = Path.Combine(keeper.Folder, "vm.json");
        var record = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(file))!.AsObject();
        Assert.True(record.Remove("seed_script"));
        File.WriteAllText(file, record.ToJsonString());
        var release = Release("8");
        var refused = await Assert.ThrowsAsync<VmKeeperException>(() => keeper.UpgradeReleaseAsync(release, [], TimeSpan.Zero, Cancel));
        Assert.Contains("made by an earlier keeper", refused.Message);
        Assert.Contains("Make the VM again", refused.Message);
        Assert.Contains("dbdatakit key export", refused.Message);
        var rollback = await Assert.ThrowsAsync<VmKeeperException>(() => keeper.RollbackReleaseAsync([], null, Stream.Null, Stream.Null, Cancel));
        Assert.Contains("made by an earlier keeper", rollback.Message);
        Assert.DoesNotContain(platform.Calls, c => c.Kind == "shutdown");
        Assert.Equal("7", keeper.Read().Release);
    }

    [Fact]
    public async Task A_rollback_whose_channel_closes_at_the_handover_reads_the_seeds_report_and_follows_it()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the keeper keeps its VMs on Linux so far");
        var (keeper, platform, images) = Keeper();
        await keeper.CreateAsync(new VmCreate("suite", OsSystems.FedoraCoreOs, "1", images["1"].File, Release("8"), null, [], null), Cancel);

        // the host that rolled back handed over and stopped before the exit code came; the seed says the host of before runs release 7
        platform.Answers.Enqueue(Answer("Rolled back the upgrade to release 8.\n", null));
        platform.Answers.Enqueue(Answer(new SeedReport("rolled-back", "7", null, "").ToJson(), 0));
        var output = new MemoryStream();
        var (record, report, code) = await keeper.RollbackReleaseAsync([], null, output, Stream.Null, Cancel);
        Assert.Equal((0, "7", "rolled-back"), (code, record.Release, report!.Outcome));
        Assert.Equal("7", keeper.Read().Release);
        Assert.Contains("Rolled back the upgrade", Encoding.UTF8.GetString(output.ToArray()));

        // a channel that closes while the seed still says the upgrade runs: the rollback's end is not known, and the keeper says so
        platform.Answers.Enqueue(Answer("", null));
        platform.Answers.Enqueue(Answer(new SeedReport("upgraded", "7", "6", "upgraded to 7").ToJson(), 0));
        var unknown = await Assert.ThrowsAsync<VmKeeperException>(() => keeper.RollbackReleaseAsync([], null, Stream.Null, Stream.Null, Cancel));
        Assert.Contains("The channel closed before the command's exit code came. The seed in the VM says upgraded, and its host runs release 7", unknown.Message);
        Assert.True(Assert.IsType<VmKeeperException>(unknown.InnerException).CommandEndUnknown);
    }

    [Theory]
    [InlineData("7800", "127.0.0.1:7800:7800")]
    [InlineData("2222:22", "127.0.0.1:2222:22")]
    [InlineData("0.0.0.0:7821", "0.0.0.0:7821:7821")]
    [InlineData("10.0.0.1:8443:443", "10.0.0.1:8443:443")]
    public void A_forwarded_port_reads_with_loopback_and_the_same_port_unless_given(string text, string forward) => Assert.Equal(forward, PortForward.Parse(text).ToString());

    [Fact]
    public void The_qemu_command_line_has_the_disks_by_serial_the_seed_read_only_the_ignition_item_the_vsock_id_and_the_forwards()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the QEMU backend runs on Linux, with Linux paths");
        var machine = new VirtualMachine("suite", "/vm", 2, 4096, "/vm/system-1.qcow2", "/vm/data.qcow2", "/vm/seed.img", "/vm/ignition.json",
            OsSystems.IgnitionFirmwareItem, 77, [PortForward.Parse("7800"), PortForward.Parse("2222:22")]);
        var args = string.Join(' ', new QemuVirtualMachines().Arguments(machine));
        Assert.Contains("-machine q35,accel=kvm -cpu host", args);
        Assert.Contains("virtio-blk-pci,drive=data,serial=dbdatakit-data", args);
        Assert.Contains("file=/vm/seed.img,format=raw,readonly=on", args);
        Assert.Contains("-fw_cfg name=opt/com.coreos/config,file=/vm/ignition.json", args);
        Assert.Contains("vhost-vsock-pci,guest-cid=77", args);
        Assert.Contains("hostfwd=tcp:127.0.0.1:7800-:7800,hostfwd=tcp:127.0.0.1:2222-:22", args);
    }

    [Fact]
    public void A_comma_in_a_folder_is_doubled_so_qemu_reads_it_as_part_of_the_path_and_the_console_log_is_appended()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the QEMU backend runs on Linux, with Linux paths");
        var machine = new VirtualMachine("suite", "/a,b", 2, 4096, "/a,b/system-1.qcow2", "/a,b/data.qcow2", null, "/a,b/ignition.json",
            OsSystems.IgnitionFirmwareItem, 77, []);
        var args = string.Join(' ', new QemuVirtualMachines().Arguments(machine));
        Assert.Contains("file=/a,,b/system-1.qcow2,format=qcow2", args);
        Assert.Contains("file,id=serial0,path=/a,,b/console.log,append=on", args);
        Assert.Contains("unix:/a,,b/qmp.sock,server=on", args);
        Assert.Contains("file=/a,,b/ignition.json", args);
    }

    [Fact]
    public void Each_pinned_image_is_https_with_a_sha256_and_each_system_has_two_releases_to_upgrade_between()
    {
        foreach (var image in OsImages.All)
        {
            Assert.StartsWith("https://", image.Url);
            Assert.Matches("^[0-9a-f]{64}$", image.Sha256);
            if (image.Compression is not null) Assert.Matches("^[0-9a-f]{64}$", image.DownloadSha256!);
        }
        foreach (var os in OsSystems.All) Assert.True(OsImages.All.Count(i => i.Os == os) >= 2, $"{os} has fewer than two pinned releases");
    }

    [Fact]
    public async Task A_stop_turns_the_VM_off_only_once_the_guest_is_down_or_when_forced()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the keeper keeps its VMs on Linux so far");
        var (keeper, platform, images) = Keeper();
        await keeper.CreateAsync(new VmCreate("suite", OsSystems.FedoraCoreOs, "1", images["1"].File, Release(), null, [], null), Cancel);

        await keeper.StartAsync(Cancel);
        Assert.Equal(VmStopped.ShutDown, await keeper.StopAsync(TimeSpan.Zero, force: false, Cancel));
        Assert.DoesNotContain(platform.Calls, c => c.Kind == "turn off");

        // the guest shut down and the VM is not off after the grace: the keeper turns it off
        platform.Answer = "shuts down";
        await keeper.StartAsync(Cancel);
        Assert.Equal(VmStopped.TurnedOffAfterShutdown, await keeper.StopAsync(TimeSpan.Zero, force: false, Cancel));
        Assert.Equal(("turn off", "suite", "guest down"), platform.Calls.Last());

        // the guest still runs: the keeper leaves it running and says how to turn it off
        platform.Answer = "keeps running";
        await keeper.StartAsync(Cancel);
        var refused = await Assert.ThrowsAsync<VmKeeperException>(() => keeper.StopAsync(TimeSpan.Zero, force: false, Cancel));
        Assert.Contains("did not shut down within 0 s and still runs, so the keeper did not turn it off", refused.Message);
        Assert.Contains("`dbdatakit vm stop --force`", refused.Message);
        Assert.True(platform.Running);
        Assert.Equal("shutdown", platform.Calls.Last().Kind);

        // an upgrade never forces it
        await Assert.ThrowsAsync<VmKeeperException>(() => keeper.UpgradeAsync("2", images["2"].File, TimeSpan.Zero, Cancel));
        Assert.True(platform.Running);
        Assert.Equal("1", keeper.Read().System.Version);

        Assert.Equal(VmStopped.TurnedOff, await keeper.StopAsync(TimeSpan.Zero, force: true, Cancel));
        Assert.Equal(("turn off", "suite", "guest running"), platform.Calls.Last());
        Assert.False(platform.Running);
    }

    private sealed class FakePlatform : IVirtualMachines
    {
        public List<(string Kind, string A, string B)> Calls { get; } = [];
        public bool Running { get; private set; }
        public VirtualMachine? Started { get; private set; }
        public string Platform => "fake";
        public string ImagePlatform => OsImagePlatforms.Qemu;
        public string DiskExtension => "qcow2";
        public string SeedDiskOf(string archive) => archive;
        public void MakeSeedDisk(string archive) { }
        public GuestPlatform Guest(VirtualMachine machine) => GuestPlatform.Virtio;
        public string? Address(VirtualMachine machine) => null;
        public string Console(VirtualMachine machine) => Path.Combine(machine.Folder, "console.log");

        public Task CreateDiskAsync(string path, int sizeGib, CancellationToken ct)
        {
            File.WriteAllText(path, "data");
            Calls.Add(("disk", sizeGib.ToString(System.Globalization.CultureInfo.InvariantCulture), path));
            return Task.CompletedTask;
        }

        public Task CreateOverlayAsync(string baseImage, string path, CancellationToken ct)
        {
            File.WriteAllText(path, "overlay of " + baseImage);
            Calls.Add(("overlay", baseImage, path));
            return Task.CompletedTask;
        }

        public Task StartAsync(VirtualMachine machine, CancellationToken ct)
        {
            Assert.False(Running, "a VM that runs was started again");
            Assert.True(File.Exists(machine.SystemDisk), "the system disk to start from is not there");
            (Running, Started) = (true, machine);
            return Task.CompletedTask;
        }

        // how the guest answers a request to shut down: it goes off, it shuts down while the platform does not turn the VM off, or it keeps running
        public string Answer { get; set; } = "goes off";

        public bool GuestDown { get; private set; }

        public Task RequestShutdownAsync(VirtualMachine machine, CancellationToken ct)
        {
            Calls.Add(("shutdown", machine.Name, ""));
            if (Answer == "goes off") Running = false;
            GuestDown = Answer is "goes off" or "shuts down";
            return Task.CompletedTask;
        }

        public Task<bool> GuestDownAsync(VirtualMachine machine, CancellationToken ct) => Task.FromResult(GuestDown);

        public Task TurnOffAsync(VirtualMachine machine, CancellationToken ct)
        {
            Calls.Add(("turn off", machine.Name, GuestDown ? "guest down" : "guest running"));
            Running = false;
            return Task.CompletedTask;
        }

        public Task<bool> IsRunningAsync(VirtualMachine machine, CancellationToken ct) => Task.FromResult(Running);

        // what the guest's channel answers, one connection after the other: the bytes the host in the VM sends back
        public Queue<byte[]> Answers { get; } = new();

        public IGuestConnector Channel(VirtualMachine machine, uint port) => new Answering(Answers);
    }

    private sealed class Answering(Queue<byte[]> answers) : IGuestConnector
    {
        public Task<GuestConnection> ConnectAsync(CancellationToken ct) =>
            Task.FromResult(new GuestConnection(new AnsweredStream(answers.Dequeue()), () => { }));
    }

    // a connection whose guest sends the bytes given and then closes; what the keeper sends is dropped
    private sealed class AnsweredStream(byte[] answer) : MemoryStream(answer)
    {
        public override void Write(ReadOnlySpan<byte> buffer) { }
        public override void Write(byte[] buffer, int offset, int count) { }
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default) => ValueTask.CompletedTask;
        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken ct) => Task.CompletedTask;
    }

    private static byte[] Frame(byte kind, byte[] payload)
    {
        var frame = new byte[5 + payload.Length];
        frame[0] = kind;
        BinaryPrimitives.WriteInt32BigEndian(frame.AsSpan(1), payload.Length);
        payload.CopyTo(frame, 5);
        return frame;
    }

    // the channel's answer to a command that printed text and ended with the exit code given, or with none when the channel closed first
    private static byte[] Answer(string text, int? code)
    {
        var exit = new byte[4];
        if (code is { } value) BinaryPrimitives.WriteInt32BigEndian(exit, value);
        return [.. Frame(GuestChannel.Out, Encoding.UTF8.GetBytes(text)), .. code is null ? [] : Frame(GuestChannel.Exit, exit)];
    }
}
