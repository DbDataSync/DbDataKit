using System.Diagnostics;
using System.Formats.Tar;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace DbDataKit.VmKeeper.Tests;

/// <summary>
/// gVisor on its way to the VM: the pin built into the library is the one install-gvisor.sh reads; an archive of another hash is refused naming both;
/// the seed carries gVisor's own archive with the list of the files the VM keeps and runsc's options; a unit registers runsc with Docker at each boot
/// before Docker starts, with the options of <c>runtime-args</c> and <c>--systemd-cgroup</c> on cgroup v2, and registers nothing when a file does not
/// match.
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

    private static string RepositoryFile(string path)
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
            if (File.Exists(Path.Combine(folder.FullName, "DbDataKit.slnx"))) return Path.Combine(folder.FullName, path);
        throw new InvalidOperationException("the repository's root is not above the tests");
    }

    [Fact]
    public void The_pin_built_into_the_library_is_the_one_install_gvisor_reads()
    {
        var pin = GvisorPin.Current;
        Assert.Equal(GvisorPin.Parse(File.ReadAllText(RepositoryFile("DbDataSandbox/src/DbDataSandbox/gvisor.pin")), "gvisor.pin"), pin, new PinComparer());
        Assert.Equal("gvisor.tar.bz2", pin.ArchiveName);
        Assert.StartsWith("https://storage.googleapis.com/gvisor/releases/release/" + pin.Release + "/x86_64/", pin.Url);
        Assert.Equal(Args, pin.RuntimeArgs);
        Assert.Contains(pin.Files, f => f.Path == "runsc");
        Assert.Contains(pin.Files, f => f.Path == "gvisor-bin/gvisor_sentry");
        Assert.Equal(string.Concat(pin.Files.Select(f => $"{f.Sha512}  {f.Path}\n")), GvisorFiles.Sums(pin));
    }

    private sealed class PinComparer : IEqualityComparer<GvisorPin>
    {
        public bool Equals(GvisorPin? x, GvisorPin? y) => x is not null && y is not null && x.Release == y.Release && x.Url == y.Url && x.Sha512 == y.Sha512
            && x.RuntimeArgs == y.RuntimeArgs && x.Files.SequenceEqual(y.Files);

        public int GetHashCode(GvisorPin obj) => obj.Url.GetHashCode(StringComparison.Ordinal);
    }

    [Fact]
    public void A_pin_without_a_part_or_with_a_path_out_of_the_archive_is_refused_naming_it()
    {
        var sha = new string('a', 128);
        var whole = $"release=1\nruntime_args={Args}\nx86_64.url=https://example.invalid/gvisor.tar.bz2\nx86_64.sha512={sha}\nx86_64.file.runsc={sha}\n";
        Assert.Equal("1", GvisorPin.Parse(whole, "pin").Release);
        Assert.Contains("pin has no runtime_args", Assert.Throws<VmKeeperException>(() => GvisorPin.Parse(whole.Replace($"runtime_args={Args}\n", ""), "pin")).Message);
        Assert.Contains("pin lists no x86_64.file.<path>", Assert.Throws<VmKeeperException>(() => GvisorPin.Parse(whole.Replace($"x86_64.file.runsc={sha}\n", ""), "pin")).Message);
        Assert.Contains("is not 'x86_64.file.<path>=<sha512>'", Assert.Throws<VmKeeperException>(() => GvisorPin.Parse(whole + $"x86_64.file.../runsc={sha}\n", "pin")).Message);
        Assert.Contains("which is not a sha512", Assert.Throws<VmKeeperException>(() => GvisorPin.Parse(whole.Replace($"x86_64.sha512={sha}", "x86_64.sha512=abc"), "pin")).Message);
    }

    private (string Archive, GvisorPin Pin) Archive(string text = "archive")
    {
        var archive = Path.Combine(root, "gvisor.tar.bz2");
        File.WriteAllText(archive, text);
        var pin = new GvisorPin("20261116", "https://example.invalid/gvisor.tar.bz2", Sha512("archive"),
            [("runsc", Sha512("runsc")), ("gvisor-bin/gvisor_sentry", Sha512("sentry"))], Args);
        return (archive, pin);
    }

    [Fact]
    public void An_archive_of_another_hash_or_none_is_refused_naming_the_pinned_one()
    {
        var (archive, pin) = Archive();
        GvisorFiles.Check(archive, pin);

        (archive, pin) = Archive("another archive");
        var e = Assert.Throws<VmKeeperException>(() => GvisorFiles.Check(archive, pin));
        Assert.Contains($"{archive} has the sha512 {Sha512("another archive")}, not the {pin.Sha512} of gVisor 20261116 that gvisor.pin pins (https://example.invalid/gvisor.tar.bz2)", e.Message);

        e = Assert.Throws<VmKeeperException>(() => GvisorFiles.Check(Path.Combine(root, "none.tar.bz2"), pin));
        Assert.Contains("is not there: give the archive of gVisor 20261116", e.Message);
    }

    [Fact]
    public void The_seed_carries_gvisors_archive_with_the_list_of_the_files_the_vm_keeps_and_the_options_of_runsc()
    {
        var (archive, pin) = Archive();
        var images = Path.Combine(root, "images.json");
        File.WriteAllText(images, "{}");
        var seed = Path.Combine(root, "seed.img");
        SeedDisk.Write(seed, "1.2.3", HostImage, [images], null, [], null, (archive, pin));

        var entries = new Dictionary<string, (TarEntryType Type, string Text)>();
        using (var stream = File.OpenRead(seed))
        using (var reader = new TarReader(stream))
        {
            while (reader.GetNextEntry() is { } entry)
                entries[entry.Name] = (entry.EntryType, entry.DataStream is null ? "" : new StreamReader(entry.DataStream).ReadToEnd());
        }
        Assert.Equal(TarEntryType.Directory, entries["gvisor"].Type);
        Assert.Equal("archive", entries["gvisor/gvisor.tar.bz2"].Text);
        Assert.Equal($"{Sha512("runsc")}  runsc\n{Sha512("sentry")}  gvisor-bin/gvisor_sentry\n", entries["gvisor/SHA512SUMS"].Text);
        Assert.Equal(Args + "\n", entries["gvisor/runtime-args"].Text);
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

    // the data disk's gVisor as the seed leaves it: the files, their list and the options
    private string Guest(bool cgroup2)
    {
        var guest = Path.Combine(root, "guest");
        var folder = guest + GuestLayout.GvisorFolder;
        Directory.CreateDirectory(Path.Combine(folder, "gvisor-bin"));
        var files = new Dictionary<string, string> { ["runsc"] = FakeRunsc, ["gvisor-bin/gvisor_sentry"] = "sentry" };
        foreach (var (path, text) in files) File.WriteAllText(Path.Combine(folder, path), text);
        File.WriteAllText(Path.Combine(folder, GvisorFiles.SumsFile), string.Concat(files.Select(f => $"{Sha512(f.Value)}  {f.Key}\n")));
        File.WriteAllText(Path.Combine(folder, GvisorFiles.ArgsFile), Args + "\n");
        File.SetUnixFileMode(Path.Combine(folder, "runsc"), (UnixFileMode)0x1ED);
        if (cgroup2)
        {
            Directory.CreateDirectory(guest + "/sys/fs/cgroup");
            File.WriteAllText(guest + "/sys/fs/cgroup/cgroup.controllers", "cpu memory pids\n");
        }
        return guest;
    }

    [Fact]
    public void The_script_registers_runsc_with_the_options_of_the_pin_and_the_systemd_cgroup_driver_on_cgroup_v2()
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
