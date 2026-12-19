using System.Security.Cryptography;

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

    private HostRelease Release()
    {
        var zip = Path.Combine(root, "dbdatakit-v7-linux-x64.zip");
        if (File.Exists(zip)) return new HostRelease("7", zip, []);
        using (var archive = System.IO.Compression.ZipFile.Open(zip, System.IO.Compression.ZipArchiveMode.Create))
        using (var writer = new StreamWriter(archive.CreateEntry("dbdatakit").Open()))
            writer.Write("program");
        return new HostRelease("7", zip, []);
    }

    private (VmKeeper Keeper, FakePlatform Platform, Dictionary<string, (string File, OsImage Pin)> Images) Keeper()
    {
        var images = new Dictionary<string, (string, OsImage)>
        {
            ["1"] = Image(OsSystems.Flatcar, "1"),
            ["2"] = Image(OsSystems.Flatcar, "2"),
            ["3"] = Image(OsSystems.Flatcar, "3"),
            ["c"] = Image(OsSystems.FedoraCoreOs, "c"),
        };
        var platform = new FakePlatform();
        return (new VmKeeper(Path.Combine(root, "vm"), platform, images.Values.Select(i => i.Item2).ToList()), platform, images);
    }

    [Fact]
    public async Task An_upgrade_boots_a_fresh_system_disk_on_the_new_image_keeps_the_old_one_as_the_way_back_and_a_rollback_boots_it_again()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the keeper keeps its VMs on Linux so far");
        var (keeper, platform, images) = Keeper();
        var made = await keeper.CreateAsync(new VmCreate("suite", OsSystems.Flatcar, "1", images["1"].File, Release(), null, [], null)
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
    public async Task Another_systems_release_the_release_it_runs_and_an_image_whose_hash_differs_are_refused()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the keeper keeps its VMs on Linux so far");
        var (keeper, _, images) = Keeper();
        await keeper.CreateAsync(new VmCreate("suite", OsSystems.Flatcar, "1", images["1"].File, Release(), null, [], null), Cancel);
        Assert.Contains("is not a pinned image", (await Assert.ThrowsAsync<VmKeeperException>(() => keeper.UpgradeAsync("c", images["c"].File, TimeSpan.Zero, Cancel))).Message);
        Assert.Contains("runs flatcar 1 already", (await Assert.ThrowsAsync<VmKeeperException>(() => keeper.UpgradeAsync("1", images["1"].File, TimeSpan.Zero, Cancel))).Message);
        var wrong = await Assert.ThrowsAsync<VmKeeperException>(() => keeper.UpgradeAsync("2", images["3"].File, TimeSpan.Zero, Cancel));
        Assert.Contains("is not the pinned image of flatcar 2", wrong.Message);
        Assert.Equal("1", keeper.Read().System.Version);
        Assert.Contains("holds the VM suite already",
            (await Assert.ThrowsAsync<VmKeeperException>(() => keeper.CreateAsync(new VmCreate("other", OsSystems.Flatcar, "1", images["1"].File, Release(), null, [], null), Cancel))).Message);
    }

    [Fact]
    public async Task A_record_of_another_schema_is_refused_naming_both()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the keeper keeps its VMs on Linux so far");
        var (keeper, _, images) = Keeper();
        await keeper.CreateAsync(new VmCreate("suite", OsSystems.Flatcar, "1", images["1"].File, Release(), null, [], null), Cancel);
        var file = Path.Combine(keeper.Folder, "vm.json");
        File.WriteAllText(file, File.ReadAllText(file).Replace("vm/1", "vm/9"));
        Assert.Contains("of the schema vm/9; this keeper reads vm/1", Assert.Throws<VmKeeperException>(keeper.Read).Message);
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
            OsSystems.IgnitionFirmwareItem(OsSystems.Flatcar), 77, [PortForward.Parse("7800"), PortForward.Parse("2222:22")]);
        var args = string.Join(' ', new QemuVirtualMachines().Arguments(machine));
        Assert.Contains("-machine q35,accel=kvm -cpu host", args);
        Assert.Contains("virtio-blk-pci,drive=data,serial=dbdatakit-data", args);
        Assert.Contains("file=/vm/seed.img,format=raw,readonly=on", args);
        Assert.Contains("-fw_cfg name=opt/org.flatcar-linux/config,file=/vm/ignition.json", args);
        Assert.Contains("vhost-vsock-pci,guest-cid=77", args);
        Assert.Contains("hostfwd=tcp:127.0.0.1:7800-:7800,hostfwd=tcp:127.0.0.1:2222-:22", args);
        Assert.Contains("opt/com.coreos/config", OsSystems.IgnitionFirmwareItem(OsSystems.FedoraCoreOs));
    }

    [Fact]
    public void A_comma_in_a_folder_is_doubled_so_qemu_reads_it_as_part_of_the_path_and_the_console_log_is_appended()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the QEMU backend runs on Linux, with Linux paths");
        var machine = new VirtualMachine("suite", "/a,b", 2, 4096, "/a,b/system-1.qcow2", "/a,b/data.qcow2", null, "/a,b/ignition.json",
            OsSystems.IgnitionFirmwareItem(OsSystems.Flatcar), 77, []);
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

        public Task<bool> StopAsync(VirtualMachine machine, TimeSpan grace, CancellationToken ct)
        {
            Running = false;
            return Task.FromResult(true);
        }

        public Task<bool> IsRunningAsync(VirtualMachine machine, CancellationToken ct) => Task.FromResult(Running);

        public IGuestConnector Channel(VirtualMachine machine, uint port) => throw new NotSupportedException();
    }
}
