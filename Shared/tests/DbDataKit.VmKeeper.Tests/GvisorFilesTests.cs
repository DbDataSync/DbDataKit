using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace DbDataKit.VmKeeper.Tests;

/// <summary>
/// gVisor's files on their way to the VM: taken out of the release zip only as its <c>gvisor/SHA512SUMS</c> lists them, a zip without them giving no
/// gVisor; put on the seed disk with runsc executable; registered with Docker at each boot by a unit that runs before Docker, with the options of
/// <c>runtime-args</c> and <c>--systemd-cgroup</c> on cgroup v2, and not registered when a file does not match.
/// </summary>
public sealed class GvisorFilesTests : IDisposable
{
    private const string HostImage = "ghcr.io/example/dbdatakit-host@sha256:0000000000000000000000000000000000000000000000000000000000000000";
    private const string Args = "--platform=ptrace --network=none --host-uds=open";
    private readonly string root = Directory.CreateTempSubdirectory("vm-gvisor-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    // a runsc that records how it was called, in the file the test root names
    private const string FakeRunsc = "#!/bin/bash\necho \"runsc $*\" >> \"$GVISOR_TEST_ROOT/calls\"\n";

    private static string Sha512(string text) => Convert.ToHexStringLower(SHA512.HashData(Encoding.UTF8.GetBytes(text)));

    /// <summary>The release zip, with gVisor's files when <paramref name="files"/> is given, listed in its SHA512SUMS as <paramref name="listed"/> says.</summary>
    private string Zip(IReadOnlyDictionary<string, string>? files = null, IReadOnlyDictionary<string, string>? listed = null, bool args = true)
    {
        var zip = Path.Combine(root, $"dbdatakit-v1-linux-x64-{Guid.NewGuid():N}.zip");
        using var archive = ZipFile.Open(zip, ZipArchiveMode.Create);
        void Add(string name, string text)
        {
            using var writer = new StreamWriter(archive.CreateEntry(name).Open());
            writer.Write(text);
        }
        Add("dbdatakit", "program");
        if (files is null) return zip;
        foreach (var (path, text) in files) Add($"gvisor/{path}", text);
        Add("gvisor/SHA512SUMS", string.Concat((listed ?? files.ToDictionary(f => f.Key, f => Sha512(f.Value))).Select(l => $"{l.Value}  {l.Key}\n")));
        if (args) Add("gvisor/runtime-args", Args + "\n");
        Add("gvisor/LICENSE", "Apache License");
        return zip;
    }

    private static Dictionary<string, string> Files => new() { ["runsc"] = FakeRunsc, ["gvisor-bin/gvisor_sentry"] = "sentry" };

    [Fact]
    public void The_files_the_zips_list_names_are_taken_out_with_the_list_and_the_options_and_a_zip_without_them_gives_none()
    {
        var into = Path.Combine(root, "out");
        Assert.True(GvisorFiles.Extract(Zip(Files), into));
        Assert.Equal(FakeRunsc, File.ReadAllText(Path.Combine(into, "runsc")));
        Assert.Equal("sentry", File.ReadAllText(Path.Combine(into, "gvisor-bin", "gvisor_sentry")));
        Assert.Equal(Args + "\n", File.ReadAllText(Path.Combine(into, GvisorFiles.ArgsFile)));
        // what the list does not name stays in the zip
        Assert.False(File.Exists(Path.Combine(into, "LICENSE")));
        Assert.Equal([GvisorFiles.SumsFile, GvisorFiles.ArgsFile, "runsc", "gvisor-bin/gvisor_sentry"], GvisorFiles.Files(into));

        var none = Path.Combine(root, "none");
        Assert.False(GvisorFiles.Extract(Zip(), none));
        Assert.False(Directory.Exists(none));
    }

    [Fact]
    public void A_file_of_another_hash_a_missing_one_a_path_out_of_the_folder_and_no_options_are_refused_naming_them()
    {
        var changed = Files;
        var listed = changed.ToDictionary(f => f.Key, f => Sha512(f.Value));
        changed["runsc"] = "another runsc";
        Assert.Contains("carries gvisor/runsc with the sha512", Assert.Throws<VmKeeperException>(() => GvisorFiles.Extract(Zip(changed, listed), Path.Combine(root, "a"))).Message);

        var missing = new Dictionary<string, string>(listed) { ["gvisor-bin/checkpointgofer"] = new string('0', 128) };
        Assert.Contains("lists gvisor/gvisor-bin/checkpointgofer in gvisor/SHA512SUMS and does not carry it",
            Assert.Throws<VmKeeperException>(() => GvisorFiles.Extract(Zip(Files, missing), Path.Combine(root, "b"))).Message);

        var outside = new Dictionary<string, string> { ["../runsc"] = new string('0', 128) };
        Assert.Contains("is not '<sha512>  <file>'", Assert.Throws<VmKeeperException>(() => GvisorFiles.Extract(Zip(Files, outside), Path.Combine(root, "c"))).Message);

        Assert.Contains("has no gvisor/runtime-args", Assert.Throws<VmKeeperException>(() => GvisorFiles.Extract(Zip(Files, args: false), Path.Combine(root, "d"))).Message);

        var notZip = Path.Combine(root, "not.zip");
        File.WriteAllText(notZip, "program");
        Assert.Contains("is not a zip archive", Assert.Throws<VmKeeperException>(() => GvisorFiles.Extract(notZip, Path.Combine(root, "e"))).Message);
    }

    [Fact]
    public void The_seed_carries_gvisors_files_in_gvisor_with_runsc_and_its_helpers_executable()
    {
        var into = Path.Combine(root, "out");
        GvisorFiles.Extract(Zip(Files), into);
        var images = Path.Combine(root, "images.json");
        File.WriteAllText(images, "{}");
        var seed = Path.Combine(root, "seed.img");
        SeedDisk.Write(seed, "1.2.3", HostImage, [images], null, [], null, into);

        var entries = new Dictionary<string, (TarEntryType Type, UnixFileMode Mode)>();
        using (var stream = File.OpenRead(seed))
        using (var reader = new TarReader(stream))
        {
            while (reader.GetNextEntry() is { } entry) entries[entry.Name] = (entry.EntryType, entry.Mode);
        }
        Assert.Equal(TarEntryType.Directory, entries["gvisor"].Type);
        Assert.Equal(TarEntryType.Directory, entries["gvisor/gvisor-bin"].Type);
        Assert.Equal((UnixFileMode)0x1ED, entries["gvisor/runsc"].Mode);
        Assert.Equal((UnixFileMode)0x1ED, entries["gvisor/gvisor-bin/gvisor_sentry"].Mode);
        Assert.Equal((UnixFileMode)0x1A4, entries["gvisor/SHA512SUMS"].Mode);
        Assert.Equal((UnixFileMode)0x1A4, entries["gvisor/runtime-args"].Mode);
    }

    [Fact]
    public void A_unit_registers_runsc_at_each_boot_before_docker_starts_when_the_data_disk_has_gvisor()
    {
        var config = JsonNode.Parse(Ignition.Write("dbdatakit", OsSystems.FedoraCoreOs, new byte[32]))!;
        var unit = config["systemd"]!["units"]!.AsArray().Single(u => u!["name"]!.GetValue<string>() == Ignition.GvisorUnit)!;
        var contents = unit["contents"]!.GetValue<string>();
        Assert.True(unit["enabled"]!.GetValue<bool>());
        Assert.Contains("Before=docker.service", contents);
        Assert.Contains($"ConditionPathExists={GuestLayout.GvisorFolder}/{GvisorFiles.SumsFile}", contents);
        Assert.Contains($"ExecStart=/bin/bash {GuestLayout.GvisorScript}", contents);
        Assert.Contains("WantedBy=multi-user.target docker.service", contents);
        var file = config["storage"]!["files"]!.AsArray().Single(f => f!["path"]!.GetValue<string>() == GuestLayout.GvisorScript)!;
        var source = file["contents"]!["source"]!.GetValue<string>();
        Assert.Equal(Ignition.GvisorScript(), Encoding.UTF8.GetString(Convert.FromBase64String(source["data:;base64,".Length..])));
    }

    private (int Code, string Output) Register(string guest)
    {
        var script = Path.Combine(root, "gvisor.sh");
        File.WriteAllText(script, Ignition.GvisorScript());
        var start = new ProcessStartInfo("bash", [script, guest]) { RedirectStandardOutput = true, RedirectStandardError = true };
        start.Environment["GVISOR_TEST_ROOT"] = guest;
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        Assert.True(process.WaitForExit(60_000), "the gVisor script did not end within a minute");
        return (process.ExitCode, output.Result + error.Result);
    }

    private string Guest(bool cgroup2)
    {
        var guest = Path.Combine(root, "guest");
        var folder = guest + GuestLayout.GvisorFolder;
        Directory.CreateDirectory(Path.GetDirectoryName(folder)!);
        GvisorFiles.Extract(Zip(Files), folder);
        File.SetUnixFileMode(Path.Combine(folder, "runsc"), (UnixFileMode)0x1ED);
        if (cgroup2)
        {
            Directory.CreateDirectory(guest + "/sys/fs/cgroup");
            File.WriteAllText(guest + "/sys/fs/cgroup/cgroup.controllers", "cpu memory pids\n");
        }
        return guest;
    }

    [Fact]
    public void The_script_registers_runsc_with_the_options_of_the_release_and_the_systemd_cgroup_driver_on_cgroup_v2()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the script runs in a Linux VM");
        var guest = Guest(cgroup2: true);
        var (code, output) = Register(guest);
        Assert.True(code == 0, output);
        Assert.Equal($"runsc install --config_file {guest}/etc/docker/daemon.json --runtime runsc -- {Args} --systemd-cgroup\n", File.ReadAllText(Path.Combine(guest, "calls")));
        Assert.True(Directory.Exists(guest + "/etc/docker"));
    }

    [Fact]
    public void Without_gvisor_on_the_data_disk_the_script_does_nothing_and_with_a_changed_file_it_registers_nothing()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the script runs in a Linux VM");
        var empty = Path.Combine(root, "empty");
        Directory.CreateDirectory(empty);
        var (code, output) = Register(empty);
        Assert.True(code == 0, output);
        Assert.Contains("no gVisor on the data disk", output);

        var guest = Guest(cgroup2: false);
        File.WriteAllText(guest + GuestLayout.GvisorFolder + "/gvisor-bin/gvisor_sentry", "changed");
        (code, output) = Register(guest);
        Assert.Equal(1, code);
        Assert.Contains("do not match their SHA512SUMS: runsc is not registered", output);
        Assert.False(File.Exists(Path.Combine(guest, "calls")));
    }
}
