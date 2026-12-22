using System.Diagnostics;
using System.IO.Compression;
using DbDataKit.Host;

namespace DbDataKit.VmKeeper.Tests;

/// <summary>
/// The seed script as the guest runs it at each boot, run here with bash under a folder taken as the root of every path, with a program and a
/// <c>docker</c> that only record what they are asked: a new VM gets the program and its settings; a seed whose release is installed changes nothing;
/// an upgrade keeps the program of before and upgrades the services; an upgrade that fails rolls back and puts the program of before back; a seed is
/// applied once; a hold seed holds the host back; a rollback's mark puts the program of before back.
/// </summary>
public sealed class SeedScriptTests : IDisposable
{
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

    // a release zip whose program records each command and, for `upgrade --images`, does as the file upgrade-fails says
    private string Release(string version)
    {
        var zip = Path.Combine(work, $"dbdatakit-v{version}-linux-x64.zip");
        File.Delete(zip);
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
        {
            var entry = archive.CreateEntry(GuestLayout.ProgramFile);
            entry.ExternalAttributes = 0x1ED << 16;
            using (var writer = new StreamWriter(entry.Open()))
                writer.Write($$"""
                    #!/bin/bash
                    echo "{{version}} $*" >> "$SEED_TEST_ROOT/calls"
                    if [[ $1 == upgrade && $2 == --images ]]; then
                      mkdir -p "$SEED_TEST_ROOT{{HostSettingsFile.DefaultFolders}}/{{HostSettings.RollbackFolderName}}"
                      echo "{\"release\":\"{{version}}\"}" > "$SEED_TEST_ROOT{{GuestLayout.WayBackRecord}}"
                      [[ -f $SEED_TEST_ROOT/upgrade-fails ]] && exit 1
                    fi
                    if [[ $1 == settings && $2 == init ]]; then mkdir -p "$(dirname "$6")"; echo "schema: host/1" > "$6"; fi
                    exit 0

                    """.Replace("\r\n", "\n"));
        }
        return zip;
    }

    private string Seed(string version, bool hold = false, bool images = false, IReadOnlyList<string>? trusted = null)
    {
        var device = Path_(Device);
        Directory.CreateDirectory(Path.GetDirectoryName(device)!);
        if (hold) return SeedDisk.WriteHold(device, version);
        var imagesJson = Path.Combine(work, "images.json");
        File.WriteAllText(imagesJson, "{}");
        var archives = new List<string>();
        if (images)
        {
            archives.Add(Path.Combine(work, "services.tar"));
            File.WriteAllText(archives[0], "images");
        }
        return SeedDisk.Write(device, version, Release(version), [imagesJson], null, archives, trusted);
    }

    private (int Code, string Output) Boot()
    {
        var script = Path.Combine(work, "seed.sh");
        File.WriteAllText(script, Ignition.SeedScript(Device));
        var bin = Path.Combine(work, "bin");
        Directory.CreateDirectory(bin);
        var docker = Path.Combine(bin, "docker");
        File.WriteAllText(docker, "#!/bin/bash\necho \"docker $*\" >> \"$SEED_TEST_ROOT/calls\"\n[[ -f $SEED_TEST_ROOT/load-fails ]] && exit 1\nexit 0\n");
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
    private string ProgramText => File.ReadAllText(Path_(GuestLayout.ProgramFolder + "/" + GuestLayout.ProgramFile));
    private GuestSeed Guest => new(root);

    private void Skip() => Assert.SkipUnless(OperatingSystem.IsLinux(), "the seed script runs in a Linux VM");

    [Fact]
    public void A_new_vm_gets_the_program_and_its_first_settings_from_the_release()
    {
        Skip();
        Seed("1.0.0");
        var (code, output) = Boot();

        Assert.True(code == 0, output);
        Assert.Equal("1.0.0", Installed);
        Assert.Contains("1.0.0 settings init --images", Calls);
        Assert.True(File.Exists(Path_(HostSettingsFile.DefaultPath)));
        Assert.Equal(new SeedReport("installed", "1.0.0", null, Guest.Report()!.Log), Guest.Report());
        Assert.Null(Guest.PreviousRelease);
    }

    [Fact]
    public void The_commits_a_seed_lists_go_into_the_new_settings_and_into_the_settings_an_upgrade_starts_from()
    {
        Skip();
        const string first = "26d16513386ffaa790b1c32f927544f1322e4194";
        const string second = "0123456789abcdef0123456789abcdef01234567";
        Seed("1.0.0", trusted: [first]);
        var (code, output) = Boot();
        Assert.True(code == 0, output);
        var settings = Path_(HostSettingsFile.DefaultPath);
        Assert.Contains($"1.0.0 settings trust --settings {settings} {first}", Calls);
        Assert.True(Calls.IndexOf("settings init", StringComparison.Ordinal) < Calls.IndexOf("settings trust", StringComparison.Ordinal));

        Seed("1.1.0", trusted: [first, second]);
        (code, output) = Boot();
        Assert.True(code == 0, output);
        // the trust is in the settings before the upgrade checks the release's images against it
        var calls = Calls;
        Assert.Contains($"1.1.0 settings trust --settings {settings} {first} {second}", calls);
        Assert.True(calls.IndexOf("1.1.0 settings trust", StringComparison.Ordinal) < calls.IndexOf("1.1.0 upgrade --images", StringComparison.Ordinal));

        // a seed that lists no commit trusts none
        Seed("1.2.0");
        (code, output) = Boot();
        Assert.True(code == 0, output);
        Assert.DoesNotContain("1.2.0 settings trust", Calls);
    }

    [Fact]
    public void A_seed_is_applied_once_and_a_seed_of_the_installed_release_changes_nothing()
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
        Assert.Equal("installed", Guest.Report()!.Outcome);
    }

    [Fact]
    public void An_upgrade_loads_the_images_keeps_the_program_of_before_and_upgrades_the_services()
    {
        Skip();
        Seed("1.0.0");
        Boot();
        Seed("2.0.0", images: true);
        var (code, output) = Boot();

        Assert.True(code == 0, output);
        Assert.Equal("2.0.0", Installed);
        Assert.Contains("2.0.0 upgrade --images", Calls);
        Assert.True(Calls.IndexOf("docker load", StringComparison.Ordinal) < Calls.IndexOf("2.0.0 upgrade", StringComparison.Ordinal), Calls);
        Assert.Contains("echo \"2.0.0 $*\"", ProgramText);
        var report = Guest.Report()!;
        Assert.Equal(("upgraded", "2.0.0", "1.0.0"), (report.Outcome, report.Release, report.Previous));
        Assert.Contains("keeping the host's program of release 1.0.0", report.Log);
    }

    [Fact]
    public void An_upgrade_that_fails_is_rolled_back_and_the_program_of_before_is_put_back()
    {
        Skip();
        Seed("1.0.0");
        Boot();
        File.WriteAllText(Path_("/upgrade-fails"), "");
        Seed("2.0.0");
        var (code, output) = Boot();

        Assert.True(code == 0, output);
        Assert.Equal("1.0.0", Installed);
        Assert.Contains("2.0.0 upgrade rollback", Calls);
        Assert.Contains("echo \"1.0.0 $*\"", ProgramText);
        var report = Guest.Report()!;
        Assert.False(report.Ok);
        Assert.Equal("1.0.0", report.Release);
        Assert.Null(Guest.PreviousRelease);
    }

    [Fact]
    public void An_image_archive_that_does_not_load_leaves_the_installed_release_as_it_was()
    {
        Skip();
        Seed("1.0.0");
        Boot();
        File.WriteAllText(Path_("/load-fails"), "");
        Seed("2.0.0", images: true);
        var (code, output) = Boot();

        Assert.True(code == 0, output);
        Assert.Equal("1.0.0", Installed);
        Assert.DoesNotContain("2.0.0 upgrade", Calls);
        Assert.False(Guest.Report()!.Ok);
    }

    [Fact]
    public void A_hold_seed_holds_the_host_back_for_the_boot_and_installs_nothing()
    {
        Skip();
        Seed("1.0.0");
        Boot();
        Seed("1.0.0", hold: true);
        var (code, output) = Boot();

        Assert.True(code == 0, output);
        Assert.True(File.Exists(Path_(GuestLayout.HoldFile)));
        Assert.Equal("held", Guest.Report()!.Outcome);
    }

    [Fact]
    public void A_rollbacks_mark_puts_the_program_of_before_back_at_the_next_boot()
    {
        Skip();
        Seed("1.0.0");
        Boot();
        Seed("2.0.0");
        Boot();
        Guest.MarkRestore();
        var (code, output) = Boot();

        Assert.True(code == 0, output);
        Assert.Equal("1.0.0", Installed);
        Assert.Contains("echo \"1.0.0 $*\"", ProgramText);
        Assert.Equal(("restored", "1.0.0"), (Guest.Report()!.Outcome, Guest.Report()!.Release));
        Assert.Null(Guest.PreviousRelease);
    }
}
