using DbDataKit.Config.Yaml;
using DbDataKit.Hosting.Startup;
using Microsoft.Extensions.Time.Testing;

namespace DbDataKit.Host.Tests;

/// <summary>
/// The daily copy of the signer's records: one a day, sealed under the host's master key, the newest fourteen kept, opened again for a restore, sealed
/// again by a rotation of the master key; and the <c>signer</c> section of the settings that names their folder.
/// </summary>
public sealed class HostSignerCopiesTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("hsc-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    // no container in the test: every folder is the machine's, as a mountinfo of the machine's own root shows
    private const string Machine = "1 0 8:1 / / rw,relatime - ext4 /dev/sda1 rw\n";

    private HostSettings Settings(string? copies) =>
        new("/var/run/docker.sock", Path.Combine(root, "folders"), [new HostedService(SuiteServices.Console, "console:1", [])])
        {
            Signer = copies is null ? null : new HostSignerSettings(copies),
        };

    private string WriteRecords(HostSettings settings, string text)
    {
        var copies = new HostSignerCopies(settings, new HostMasterKey(Path.Combine(root, "keys")));
        Directory.CreateDirectory(Path.GetDirectoryName(copies.RecordsPath)!);
        File.WriteAllText(copies.RecordsPath, text);
        return copies.RecordsPath;
    }

    [Fact]
    public void The_host_keeps_one_sealed_copy_a_day_the_newest_fourteen_and_only_its_master_key_opens_one()
    {
        if (OperatingSystem.IsWindows()) Assert.Skip("the host service runs on Linux");
        var folder = Path.Combine(root, "backup");
        var settings = Settings(folder);
        var master = new HostMasterKey(Path.Combine(root, "keys"));
        master.Ensure();
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 1, 3, 0, 0, TimeSpan.Zero));
        var copies = new HostSignerCopies(settings, master, clock);

        // no records yet: nothing to copy
        Assert.Null(copies.MakeIfDue(Machine));
        const string records = """{"schema": "signer-records/1", "sequence": 7}""";
        WriteRecords(settings, records);

        var first = copies.MakeIfDue(Machine);
        Assert.Equal(Path.Combine(folder, "signer-records-2026-12-01.sealed"), first);
        Assert.DoesNotContain("sequence", File.ReadAllText(first!));
        // the same day again: no second copy
        Assert.Null(copies.MakeIfDue(Machine));
        Assert.Equal(records, copies.Open(File.ReadAllText(first!), first!));

        for (var day = 1; day <= HostDailyCopies.Kept + 6; day++)
        {
            clock.Advance(TimeSpan.FromDays(1));
            Assert.NotNull(copies.MakeIfDue(Machine));
        }
        var kept = copies.Copies();
        Assert.Equal(HostDailyCopies.Kept, kept.Count);
        Assert.Equal(new DateOnly(2026, 12, 7).AddDays(HostDailyCopies.Kept), HostSignerCopies.DayOf(kept[^1]));
        Assert.Equal(new DateOnly(2026, 12, 8), HostSignerCopies.DayOf(kept[0]));

        // another machine's master key does not open it, and the refusal names the file and what to do
        var other = new HostMasterKey(Path.Combine(root, "other-keys"));
        other.Ensure();
        var refused = Assert.Throws<InvalidDataException>(() => new HostSignerCopies(settings, other).Open(File.ReadAllText(kept[^1]), kept[^1]));
        Assert.Contains(kept[^1], refused.Message);
        Assert.Contains("dbdatakit key import", refused.Message);
        Assert.Contains(HostSignerCopies.Schema, Assert.Throws<InvalidDataException>(() => copies.Open(records, "records.json")).Message);
    }

    [Fact]
    public void With_no_folder_or_one_the_host_s_container_does_not_mount_status_says_what_to_do_and_no_copy_is_made()
    {
        if (OperatingSystem.IsWindows()) Assert.Skip("the host runs in a container only on Linux");
        var master = new HostMasterKey(Path.Combine(root, "keys"));
        master.Ensure();
        var none = new HostSignerCopies(Settings(null), master);
        Assert.Contains("signer: {backup_directory: /backup/signer}", none.Problem(Machine));
        Assert.Null(none.MakeIfDue(Machine));

        // a host container made before the setting was added: the folder is in its own layer
        const string container = "1201 1100 0:62 / / rw,relatime - overlay overlay rw\n1211 1201 8:1 /etc/dbdatakit /etc/dbdatakit rw - ext4 /dev/sda1 rw\n";
        var unmounted = new HostSignerCopies(Settings("/backup/signer"), master);
        Assert.Contains("dbdatakit container handover", unmounted.Problem(container));
        Assert.Null(unmounted.Problem(Machine));
    }

    [Fact(Timeout = HostTestTimeouts.Ordinary)]
    public async Task A_rotation_of_the_master_key_seals_each_copy_again_so_it_opens_once_the_old_key_is_deleted()
    {
        if (OperatingSystem.IsWindows()) Assert.Skip("the host service runs on Linux");
        var settings = Settings(Path.Combine(root, "backup"));
        var master = new HostMasterKey(Path.Combine(root, "keys"));
        master.Ensure();
        const string records = """{"schema": "signer-records/1", "sequence": 3}""";
        WriteRecords(settings, records);
        var copy = new HostSignerCopies(settings, master).MakeIfDue(Machine)!;
        // a copy made outside a container: the folder is the test's own
        Assert.NotNull(copy);

        var rotation = new HostKeyRotation(master, [], (_, _) => Task.FromResult(true), (_, done, _) => { done(); return Task.FromResult<string?>(null); })
        {
            Others = [new HostKeyRotationPart(HostSignerCopies.KeyPurpose, _ => Task.FromResult(true), new HostSignerCopies(settings, master).RewrapAsync)],
        };
        var result = await rotation.RunAsync(Cancel);
        Assert.NotNull(result.Finished);
        Assert.Single(Directory.GetFiles(Path.Combine(root, "keys"), "*.key"));
        Assert.Equal(records, new HostSignerCopies(settings, master).Open(File.ReadAllText(copy), copy));
    }

    [Fact]
    public void The_settings_name_the_folder_as_an_absolute_folder_of_the_machine()
    {
        static HostSettings Read(string text) => HostSettingsFile.Read(StrictYamlReader.Read(text, "host.yaml", []), "host.yaml");
        const string services = "schema: host/1\nservices:\n  console:\n    image: sha256:0a0e20d12b84b081fb737fddb92d8d205edce9ac2dc62796d2aab30f03804498\n";
        Assert.Null(Read(services).Signer);
        Assert.Equal("/backup/signer", Read(services + "signer:\n  backup_directory: /backup/signer/\n").Signer!.BackupDirectory);
        Assert.Contains("absolute folder", Assert.Throws<HostSettingsException>(() => Read(services + "signer:\n  backup_directory: backup\n")).Message);
        Assert.Contains("absolute folder", Assert.Throws<HostSettingsException>(() => Read(services + "signer:\n  backup_directory: /backup/../etc\n")).Message);
        Assert.Contains("names neither", Assert.Throws<HostSettingsException>(() => Read(services + "signer: {}\n")).Message);
        // the trust domain the signer writes into the root it makes, given alone or beside the folder
        var named = Read(services + "signer:\n  trust_domain: suite.example.com\n").Signer!;
        Assert.Equal(("suite.example.com", (string?)null), (named.TrustDomain, named.BackupDirectory));
        Assert.Equal([.. HostSigner.Command, HostSigner.TrustDomainOption, "suite.example.com"],
            HostSigner.CommandOf(Read(services + "signer:\n  trust_domain: suite.example.com\n  backup_directory: /b\n")));
        Assert.Equal(HostSigner.Command, HostSigner.CommandOf(Read(services)));
        Assert.Contains("trust_domain", Assert.Throws<HostSettingsException>(() => Read(services + "signer:\n  trust_domain: Suite.Example\n")).Message);
        Assert.Contains("backup_folder", Assert.Throws<HostSettingsException>(() => Read(services + "signer:\n  backup_folder: /b\n")).Message);
    }
}
