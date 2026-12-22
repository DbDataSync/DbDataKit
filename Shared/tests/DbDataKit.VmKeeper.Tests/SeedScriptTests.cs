using System.Diagnostics;
using DbDataKit.Host;

namespace DbDataKit.VmKeeper.Tests;

/// <summary>
/// The seed script as the guest runs it at each boot, run here with bash under a folder taken as the root of every path, with a <c>docker</c> that only
/// records what it is asked and answers <c>settings init</c> and <c>container wrapper</c> as the host image does: a new VM gets its settings with the
/// keeper's channel, the machine's command and the host's container; a seed of the release the host runs changes nothing; a newer release is left
/// for the host to apply; a seed is applied once; an image archive that does not load changes nothing; the machine's command comes back at each boot.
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

    private string Seed(string version, bool images = false, string? settings = null, IReadOnlyList<string>? trusted = null)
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
        return SeedDisk.Write(device, version, HostImage, [imagesJson], hostYaml, archives, trusted);
    }

    private (int Code, string Output) Boot(string? channelFrom = null)
    {
        var script = Path.Combine(work, "seed.sh");
        File.WriteAllText(script, Ignition.SeedScript(Device, channelFrom));
        var bin = Path.Combine(work, "bin");
        Directory.CreateDirectory(bin);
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
}
