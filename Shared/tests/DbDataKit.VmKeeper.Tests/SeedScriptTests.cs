using System.Diagnostics;
using DbDataKit.Host;

namespace DbDataKit.VmKeeper.Tests;

/// <summary>
/// The seed script as the guest runs it at each boot, run here with bash under a folder taken as the root of every path, with a <c>docker</c> that only
/// records what it is asked and answers <c>settings init</c> and <c>container wrapper</c> as the host image does: a new VM gets its settings with the
/// keeper's channel, the machine's command and the host's container; a seed of the release the host runs changes nothing; a newer release is left
/// for the host to apply; a seed is applied once; an image archive that does not load changes nothing; the machine's command comes back at each boot;
/// gVisor's files are taken out of its archive onto the data disk and runsc is registered before the host's container is made, and files that do not
/// match change nothing.
/// </summary>
public sealed class SeedScriptTests : IDisposable
{
    private const string HostImage = "ghcr.io/example/dbdatakit-host@sha256:0000000000000000000000000000000000000000000000000000000000000000";
    private readonly string root = Directory.CreateTempSubdirectory("vm-seed-script-").FullName;
    private readonly string work = Directory.CreateTempSubdirectory("vm-seed-input-").FullName;
    private const string Device = "/dev/disk/dbdatakit/seed";

    public void Dispose()
    {
        Directory.Delete(root, recursive: true);
        Directory.Delete(work, recursive: true);
    }

    private string Path_(string guestPath) => root + guestPath;

    private string Calls => File.Exists(Path_("/calls")) ? File.ReadAllText(Path_("/calls")) : "";

    private string Seed(string version, bool images = false, string? settings = null, IReadOnlyList<string>? trusted = null, (string Archive, GvisorPin Pin)? gvisor = null, bool joinPending = false)
    {
        var device = Path_(Device);
        Directory.CreateDirectory(Path.GetDirectoryName(device)!);
        var imagesJson = Path.Combine(work, "images.json");
        File.WriteAllText(imagesJson, "{}");
        var archives = new List<string>();
        if (images)
        {
            archives.Add(Path.Combine(work, "services.tar"));
            File.WriteAllText(archives[0], "images");
        }
        string? hostYaml = null;
        if (settings is not null) File.WriteAllText(hostYaml = Path.Combine(work, "host.yaml"), settings);
        return SeedDisk.Write(device, version, HostImage, [imagesJson], hostYaml, archives, trusted, gvisor, joinPending);
    }

    private (int Code, string Output) Boot(string? channelFrom = null)
    {
        var script = Path.Combine(work, "seed.sh");
        File.WriteAllText(script, Ignition.SeedScript(Device, channelFrom));
        Directory.CreateDirectory(Path.GetDirectoryName(Path_(GuestLayout.GvisorScript))!);
        File.WriteAllText(Path_(GuestLayout.GvisorScript), Ignition.GvisorScript());
        var bin = Path.Combine(work, "bin");
        Directory.CreateDirectory(bin);
        // systemctl records what it is asked; Docker lists runsc among its runtimes once it is registered
        File.WriteAllText(Path.Combine(bin, "systemctl"), "#!/bin/bash\necho \"systemctl $*\" >> \"$SEED_TEST_ROOT/calls\"\n");
        File.SetUnixFileMode(Path.Combine(bin, "systemctl"), (UnixFileMode)0x1ED);
        var docker = Path.Combine(bin, "docker");
        // `settings init` writes the settings it is given; `container wrapper` prints a command that records its words
        File.WriteAllText(docker, """
            #!/bin/bash
            echo "docker $*" >> "$SEED_TEST_ROOT/calls"
            [[ $1 == load && -f $SEED_TEST_ROOT/load-fails ]] && exit 1
            words=" $* "
            if [[ $words == *" settings init "* ]]; then
              for ((i = 1; i <= $#; i++)); do if [[ ${!i} == --settings ]]; then j=$((i + 1)); mkdir -p "$(dirname "$SEED_TEST_ROOT${!j}")"; echo "schema: host/1" > "$SEED_TEST_ROOT${!j}"; fi; done
            fi
            if [[ $1 == info ]]; then
              if grep -q '^runsc install' "$SEED_TEST_ROOT/calls" 2> /dev/null; then echo "runc runsc"; else echo "runc"; fi
            fi
            if [[ $words == *" container wrapper "* ]]; then
              printf '#!/bin/bash\necho "command $*" >> "$SEED_TEST_ROOT/calls"\n'
            fi
            exit 0

            """.Replace("\r\n", "\n"));
        File.SetUnixFileMode(docker, (UnixFileMode)0x1ED);
        var start = new ProcessStartInfo("bash", [script, root]) { RedirectStandardOutput = true, RedirectStandardError = true };
        start.Environment["SEED_TEST_ROOT"] = root;
        start.Environment["PATH"] = bin + ":" + Environment.GetEnvironmentVariable("PATH");
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        Assert.True(process.WaitForExit(60_000), "the seed script did not end within a minute");
        return (process.ExitCode, output.Result + error.Result);
    }

    private string Installed => File.ReadAllText(Path_(GuestLayout.SeedVersionFile)).Trim();
    private string SettingsText => File.ReadAllText(Path_(HostSettingsFile.DefaultPath));
    private GuestSeed Guest => new(root);

    private void Skip() => Assert.SkipUnless(OperatingSystem.IsLinux(), "the seed script runs in a Linux VM");

    [Fact]
    public void A_new_vm_gets_its_settings_with_the_channel_the_machines_command_and_the_hosts_container()
    {
        Skip();
        var id = Seed("1.0.0");
        var (code, output) = Boot();

        Assert.True(code == 0, output);
        Assert.Equal("1.0.0", Installed);
        Assert.Contains($"--security-opt label=disable --volume /etc/dbdatakit:/etc/dbdatakit {HostImage} settings init --images {GuestLayout.ReleasesFolder}/1.0.0/images.json", Calls);
        Assert.True(File.Exists(Path_(GuestLayout.ReleasesFolder + "/1.0.0/images.json")));
        Assert.EndsWith("channel:\n  listen: vsock\n", SettingsText);
        Assert.Contains($"{HostImage} container wrapper --image {HostImage}", Calls);
        Assert.True(File.Exists(Path_(GuestLayout.Command)));
        Assert.Contains("command container install --wait 0", Calls);
        Assert.Equal(new SeedReport("installed", "1.0.0", null, Guest.Report().Log, id), Guest.Report());
        Assert.Null(Guest.Pending);
    }

    [Fact]
    public void A_new_vm_that_is_to_join_a_console_has_the_mark_before_the_hosts_container_is_made()
    {
        Skip();
        Seed("1.0.0", joinPending: true);
        var (code, output) = Boot();

        Assert.True(code == 0, output);
        Assert.True(File.Exists(Path_(HostSettingsFile.DefaultFolders + "/join-pending")), output);
    }

    [Fact]
    public void A_new_vm_with_no_join_to_make_has_no_mark()
    {
        Skip();
        Seed("1.0.0");
        var (code, output) = Boot();

        Assert.True(code == 0, output);
        Assert.False(File.Exists(Path_(HostSettingsFile.DefaultFolders + "/join-pending")));
    }

    [Fact]
    public void The_seeds_own_settings_are_written_and_get_a_tcp_channel_from_the_keepers_address()
    {
        Skip();
        Seed("1.0.0", settings: "schema: host/1\nservices: {}\n");
        var (code, output) = Boot("10.78.70.1");

        Assert.True(code == 0, output);
        Assert.Equal("schema: host/1\nservices: {}\nchannel:\n  listen: tcp\n  from: 10.78.70.1\n", SettingsText);
        Assert.DoesNotContain("settings init", Calls);
    }

    [Fact]
    public void The_commits_a_seed_lists_go_into_the_new_settings_and_into_the_settings_before_the_host_applies_a_newer_release()
    {
        Skip();
        const string first = "26d16513386ffaa790b1c32f927544f1322e4194";
        const string second = "0123456789abcdef0123456789abcdef01234567";
        Seed("1.0.0", trusted: [first]);
        var (code, output) = Boot();
        Assert.True(code == 0, output);
        Assert.Contains($"{HostImage} settings trust --settings {HostSettingsFile.DefaultPath} {first}", Calls);
        Assert.True(Calls.IndexOf("settings init", StringComparison.Ordinal) < Calls.IndexOf("settings trust", StringComparison.Ordinal));
        File.Delete(Path_("/calls"));

        Seed("1.1.0", trusted: [first, second]);
        (code, output) = Boot();
        Assert.True(code == 0, output);
        // the trust is in the settings before the host takes the release the seed leaves it
        Assert.Contains($"{HostImage} settings trust --settings {HostSettingsFile.DefaultPath} {first} {second}", Calls);
        Assert.Equal("1.1.0", Guest.Pending);
        File.Delete(Path_("/calls"));

        // a seed that lists no commit trusts none
        Seed("1.2.0");
        (code, output) = Boot();
        Assert.True(code == 0, output);
        Assert.DoesNotContain("settings trust", Calls);
    }

    [Fact]
    public void A_seed_is_applied_once_and_a_seed_of_the_release_the_host_runs_changes_nothing()
    {
        Skip();
        Seed("1.0.0");
        Boot();
        File.Delete(Path_("/calls"));

        var (code, output) = Boot();
        Assert.True(code == 0, output);
        Assert.Contains("applied already", output);
        Assert.Equal("", Calls);

        Seed("1.0.0");
        (code, output) = Boot();
        Assert.True(code == 0, output);
        Assert.Equal("", Calls);
        Assert.Equal("installed", Guest.Report().Outcome);
    }

    [Fact]
    public void A_newer_release_loads_its_images_and_is_left_for_the_host_to_apply()
    {
        Skip();
        Seed("1.0.0");
        Boot();
        File.Delete(Path_("/calls"));
        Seed("2.0.0", images: true);
        var (code, output) = Boot();

        Assert.True(code == 0, output);
        Assert.Contains("docker load -i", Calls);
        Assert.DoesNotContain("container install", Calls);
        Assert.Equal("1.0.0", Installed);
        Assert.Equal("2.0.0", Guest.Pending);
        Assert.True(File.Exists(Path_(GuestLayout.ReleasesFolder + "/2.0.0/images.json")));
        Assert.False(Guest.Report().Settled);
        Assert.Contains("the host applies release 2.0.0 at its start", Guest.Report().Log);
    }

    [Fact]
    public void An_image_archive_that_does_not_load_leaves_the_host_as_it_was()
    {
        Skip();
        Seed("1.0.0");
        Boot();
        File.WriteAllText(Path_("/load-fails"), "");
        Seed("2.0.0", images: true);
        var (code, output) = Boot();

        Assert.True(code == 0, output);
        Assert.Equal("1.0.0", Installed);
        Assert.Null(Guest.Pending);
        Assert.Equal(("failed", "1.0.0"), (Guest.Report().Outcome, Guest.Report().Release));
    }

    [Fact]
    public void The_machines_command_comes_back_at_each_boot_since_an_upgrade_boots_a_fresh_system_disk()
    {
        Skip();
        Seed("1.0.0");
        Boot();
        File.Delete(Path_(GuestLayout.Command));
        var (code, output) = Boot();

        Assert.True(code == 0, output);
        Assert.True(File.Exists(Path_(GuestLayout.Command)));
    }

    // gVisor's archive as gVisor publishes it (bzip2), with a runsc that records how it was called, a helper, and a file the VM does not keep; the pin
    // lists runsc and the helper, the helper's sha512 being the one of sentry, so an archive with another helper does not match it
    private (string Archive, GvisorPin Pin) Gvisor(string sentry = "sentry")
    {
        var folder = Path.Combine(work, "gvisor-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(folder, "gvisor-bin"));
        var files = new Dictionary<string, string>
        {
            ["runsc"] = "#!/bin/bash\necho \"runsc $*\" >> \"$SEED_TEST_ROOT/calls\"\n",
            ["gvisor-bin/gvisor_sentry"] = sentry,
            ["containerd-shim-runsc-v1"] = "shim",
        };
        foreach (var (path, text) in files) File.WriteAllText(Path.Combine(folder, path), text);
        File.SetUnixFileMode(Path.Combine(folder, "runsc"), (UnixFileMode)0x1ED);
        var archive = folder + ".tar.bz2";
        var tar = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("tar", ["-cjf", archive, "-C", folder, "runsc", "gvisor-bin", "containerd-shim-runsc-v1"]))!;
        Assert.True(tar.WaitForExit(60_000) && tar.ExitCode == 0, "tar did not make the archive");
        static string Sha(string text) => Convert.ToHexStringLower(System.Security.Cryptography.SHA512.HashData(System.Text.Encoding.UTF8.GetBytes(text)));
        string archiveSha;
        using (var stream = File.OpenRead(archive)) archiveSha = Convert.ToHexStringLower(System.Security.Cryptography.SHA512.HashData(stream));
        return (archive, new GvisorPin("1", "https://example.invalid/gvisor.tar.bz2", archiveSha,
            [("runsc", Sha(files["runsc"])), ("gvisor-bin/gvisor_sentry", Sha("sentry"))], "--platform=ptrace --network=none --host-uds=open"));
    }

    [Fact]
    public void A_seed_with_gvisor_puts_its_files_on_the_data_disk_and_registers_runsc_before_the_hosts_container_is_made()
    {
        Skip();
        Seed("1.0.0", gvisor: Gvisor());
        var (code, output) = Boot();

        Assert.True(code == 0, output);
        Assert.Equal("sentry", File.ReadAllText(Path_(GuestLayout.GvisorFolder + "/gvisor-bin/gvisor_sentry")));
        // only the files the list names are taken out of the archive, with the list and the options
        Assert.Equal(["SHA512SUMS", "gvisor-bin", "runsc", "runtime-args"], Directory.GetFileSystemEntries(Path_(GuestLayout.GvisorFolder)).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.Contains($"runsc install --config_file {root}/etc/docker/daemon.json --runtime runsc -- --platform=ptrace --network=none --host-uds=open", Calls);
        // Docker reads its runtimes again without stopping a container, and lists runsc before the host's container is made
        Assert.Contains("systemctl kill --kill-whom=main --signal=HUP docker.service", Calls);
        Assert.True(Calls.IndexOf("docker info", StringComparison.Ordinal) < Calls.IndexOf("command container install", StringComparison.Ordinal));
        Assert.True(Calls.IndexOf("runsc install", StringComparison.Ordinal) < Calls.IndexOf("command container install", StringComparison.Ordinal));
        Assert.Equal("1.0.0", Installed);
        File.Delete(Path_("/calls"));

        // a newer release's files take the place of those of before, and runsc is registered again for the runs that start from then on
        Seed("1.1.0", gvisor: Gvisor());
        (code, output) = Boot();
        Assert.True(code == 0, output);
        Assert.Contains("runsc install", Calls);
        Assert.False(Directory.Exists(Path_(GuestLayout.GvisorFolder + ".old")));
        Assert.Equal("1.1.0", Guest.Pending);
    }

    [Fact]
    public void Gvisors_files_that_do_not_match_their_list_change_nothing()
    {
        Skip();
        Seed("1.0.0", gvisor: Gvisor(sentry: "changed"));
        var (code, output) = Boot();

        Assert.Equal(1, code);
        Assert.Contains("gVisor's files from the archive on the seed of release 1.0.0 do not match their SHA512SUMS", output);
        Assert.False(Directory.Exists(Path_(GuestLayout.GvisorFolder)));
        Assert.False(Directory.Exists(Path_(GuestLayout.GvisorFolder + ".new")));
        Assert.DoesNotContain("container install", Calls);
        Assert.DoesNotContain("runsc", Calls);
    }
}
