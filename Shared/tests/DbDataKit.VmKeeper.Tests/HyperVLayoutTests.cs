using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;

namespace DbDataKit.VmKeeper.Tests;

/// <summary>
/// What the Hyper-V backend works out without Hyper-V: the seed disk's VHD footer, the Ignition configuration cut into key-value pairs, the VM's name,
/// address and MAC from its folder, and the guest's files that name its disks and set its network, with the data disk formatted by a unit of its own.
/// </summary>
public sealed class HyperVLayoutTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("vm-hyperv-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    private static VirtualMachine Machine(uint contextId = 0x1234_5678) =>
        new("dbdatakit", "/vm", 2, 4096, "/vm/system.vhdx", "/vm/data.vhdx", "/vm/seed.vhd", "/vm/ignition.json", "opt/dbdatakit/config", contextId, []);

    [Fact]
    public void A_fixed_vhd_is_the_raw_disk_unchanged_and_a_footer_whose_checksum_size_and_geometry_follow_the_specification()
    {
        var raw = Path.Combine(root, "seed.img");
        var bytes = Enumerable.Range(0, 4 << 20).Select(i => (byte)i).ToArray();
        File.WriteAllBytes(raw, bytes);
        var vhd = Path.Combine(root, "seed.vhd");
        var id = Guid.Parse("00112233-4455-6677-8899-aabbccddeeff");
        FixedVhd.Make(raw, vhd, new DateTime(2000, 1, 2, 0, 0, 0, DateTimeKind.Utc), id);

        Assert.False(File.Exists(raw));
        var all = File.ReadAllBytes(vhd);
        Assert.Equal(bytes.Length + FixedVhd.FooterSize, all.Length);
        Assert.True(all.AsSpan(0, bytes.Length).SequenceEqual(bytes));
        var footer = all.AsSpan(bytes.Length);
        Assert.Equal("conectix", Encoding.ASCII.GetString(footer[..8]));
        Assert.Equal(86400u, BinaryPrimitives.ReadUInt32BigEndian(footer[24..]));
        Assert.Equal((ulong)bytes.Length, BinaryPrimitives.ReadUInt64BigEndian(footer[40..]));
        Assert.Equal((ulong)bytes.Length, BinaryPrimitives.ReadUInt64BigEndian(footer[48..]));
        // 8192 sectors: 17 sectors a track and 4 heads give 120 cylinders, as the specification's appendix computes it
        Assert.Equal((ushort)120, BinaryPrimitives.ReadUInt16BigEndian(footer[56..]));
        Assert.Equal((4, 17), (footer[58], footer[59]));
        Assert.Equal(2u, BinaryPrimitives.ReadUInt32BigEndian(footer[60..]));
        Assert.Equal("00112233445566778899aabbccddeeff", Convert.ToHexStringLower(footer[68..84]));
        var copy = footer.ToArray();
        var checksum = BinaryPrimitives.ReadUInt32BigEndian(copy.AsSpan(64));
        copy.AsSpan(64, 4).Clear();
        uint sum = 0;
        foreach (var b in copy) sum += b;
        Assert.Equal(~sum, checksum);
    }

    [Fact]
    public void A_raw_disk_that_is_not_whole_sectors_is_refused()
    {
        var raw = Path.Combine(root, "odd.img");
        File.WriteAllBytes(raw, new byte[1000]);
        var error = Assert.Throws<VmKeeperException>(() => FixedVhd.Make(raw, Path.Combine(root, "odd.vhd")));
        Assert.Contains("not a whole number of 512-byte sectors", error.Message);
        Assert.True(File.Exists(raw));
    }

    [Fact]
    public void Ignition_reaches_the_vm_as_numbered_pairs_of_a_gzipped_configuration_that_replaces_itself_with_the_keepers()
    {
        var ignition = Ignition.Write("dbdatakit", OsSystems.Flatcar, new byte[32], guest: HyperVLayout.GuestOf(Machine(), ["10.0.0.53"]));
        var pairs = HyperVLayout.IgnitionPairs(ignition);

        Assert.True(pairs.Count > 1, "a configuration this size is cut in more than one pair");
        Assert.Equal(Enumerable.Range(0, pairs.Count).Select(i => $"ignition.config.{i}"), pairs.Select(p => p.Key));
        Assert.All(pairs.SkipLast(1), p => Assert.Equal(HyperVLayout.IgnitionChunk, p.Value.Length));
        var wrapper = JsonNode.Parse(string.Concat(pairs.Select(p => p.Value)))!;
        Assert.Equal(Ignition.SpecVersion, wrapper["ignition"]!["version"]!.GetValue<string>());
        var replace = wrapper["ignition"]!["config"]!["replace"]!;
        Assert.Equal("gzip", replace["compression"]!.GetValue<string>());
        var gzipped = Convert.FromBase64String(replace["source"]!.GetValue<string>()["data:;base64,".Length..]);
        using var gzip = new GZipStream(new MemoryStream(gzipped), CompressionMode.Decompress);
        Assert.Equal(ignition, new StreamReader(gzip).ReadToEnd());
    }

    [Fact]
    public void The_vms_name_address_mac_console_and_channel_come_from_its_folder()
    {
        var machine = Machine();
        Assert.Equal("dbdatakit-dbdatakit-12345678", HyperVLayout.ElementName(machine));
        Assert.Equal($"10.78.70.{10 + 0x1234_5678 % 240}", HyperVLayout.AddressOf(machine));
        Assert.StartsWith("00155D", HyperVLayout.Mac(machine));
        Assert.Equal(12, HyperVLayout.Mac(machine).Length);
        Assert.Equal(HyperVLayout.Mac(machine), HyperVLayout.Mac(Machine()));
        Assert.NotEqual(HyperVLayout.Mac(machine), HyperVLayout.Mac(Machine(7)));
        Assert.Equal(@"\\.\pipe\dbdatakit-dbdatakit-12345678-console", HyperVLayout.ConsolePipe(machine));
        Assert.Equal(Guid.Parse("00000400-facb-11e6-bd58-64006a7986d3"), HyperVLayout.ServiceId(1024));
    }

    [Fact]
    public void The_guest_names_its_disks_by_scsi_location_sets_its_address_for_both_systems_and_formats_the_data_disk_in_a_unit_of_its_own()
    {
        var machine = Machine();
        var guest = HyperVLayout.GuestOf(machine, ["10.0.0.53", "10.0.0.54"]);
        var config = JsonNode.Parse(Ignition.Write("dbdatakit", OsSystems.Flatcar, new byte[32], guest: guest))!;

        Assert.Null(config["storage"]!["filesystems"]);
        string FileText(string path)
        {
            var file = config["storage"]!["files"]!.AsArray().Single(f => f!["path"]!.GetValue<string>() == path)!;
            return Encoding.UTF8.GetString(Convert.FromBase64String(file["contents"]!["source"]!.GetValue<string>()["data:;base64,".Length..]));
        }
        Assert.Contains("ENV{ID_PATH}==\"*-lun-1\", SYMLINK+=\"disk/dbdatakit/data\"", FileText("/etc/udev/rules.d/90-dbdatakit-disks.rules"));
        var network = FileText("/etc/systemd/network/00-dbdatakit.network");
        Assert.Contains($"MACAddress={HyperVLayout.Mac(machine, ":")}\n", network);
        Assert.Contains($"Address={HyperVLayout.AddressOf(machine)}/24\n", network);
        Assert.Contains("Gateway=10.78.70.1\n", network);
        Assert.Contains("DNS=10.0.0.53\nDNS=10.0.0.54\n", network);
        var connection = FileText("/etc/NetworkManager/system-connections/dbdatakit.nmconnection");
        Assert.Contains($"mac-address={HyperVLayout.Mac(machine, ":")}\n", connection);
        Assert.Contains($"address1={HyperVLayout.AddressOf(machine)}/24,10.78.70.1\n", connection);
        Assert.Contains("dns=10.0.0.53;10.0.0.54;\n", connection);
        var connectionFile = config["storage"]!["files"]!.AsArray().Single(f => f!["path"]!.GetValue<string>().EndsWith(".nmconnection", StringComparison.Ordinal))!;
        Assert.Equal(0x180, connectionFile["mode"]!.GetValue<int>());
        Assert.Equal("hv_sock\n", FileText("/etc/modules-load.d/dbdatakit.conf"));
        Assert.Contains("blacklist vmw_vsock_vmci_transport\n", FileText("/etc/modprobe.d/dbdatakit-vsock.conf"));
        Assert.Contains("mkfs.ext4 -q -L dbdatakit-data /dev/disk/dbdatakit/data", FileText(GuestLayout.FormatScript));
        Assert.Contains("/dev/disk/dbdatakit/seed", FileText(GuestLayout.SeedScript));

        var units = config["systemd"]!["units"]!.AsArray().Select(u => u!.AsObject()).ToList();
        var format = units.Single(u => u["name"]!.GetValue<string>() == Ignition.FormatUnit)["contents"]!.GetValue<string>();
        Assert.Contains("Before=var-lib-dbdatakit.mount", format);
        var mount = units.Single(u => u["name"]!.GetValue<string>() == "var-lib-dbdatakit.mount")["contents"]!.GetValue<string>();
        Assert.Contains($"Requires={Ignition.FormatUnit}", mount);
    }
}
