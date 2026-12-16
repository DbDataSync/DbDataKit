using DbDataKit.Web.Trust;
using Xunit;

namespace DbDataKit.Web.Tests;

/// <summary>
/// The trust lists on both sides of a link: the console's list of each server's certificates (<c>instances.yaml</c>) and a server's list of the console's
/// (its group settings). Any listed certificate is accepted, an entry that ended is removed, and the last one always stays.
/// </summary>
public sealed class TrustListTests : IDisposable
{
    private static readonly DateTimeOffset T0 = new(2026, 3, 2, 10, 0, 0, TimeSpan.Zero);
    private static readonly string Old = new('a', 64), New = new('b', 64), Newest = new('c', 64);
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("dbdata-trust-");
    private readonly Clock _clock = new(T0);

    public void Dispose() => _folder.Delete(recursive: true);

    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class MemorySettings : IGroupSettings
    {
        public Dictionary<string, string> Values { get; } = [];
        public string? Get(string name) => Values.GetValueOrDefault(name);
        public string Put(string name, string value, string? expected = null)
        {
            if (!Values.TryGetValue(name, out var was) || was == expected) Values[name] = value;
            return Values[name];
        }
    }

    [Fact]
    public void Every_listed_certificate_is_accepted_and_an_ended_one_is_removed_but_never_the_last()
    {
        IReadOnlyList<TrustedCertificate> list = [new TrustedCertificate(Old, T0, T0.AddDays(30), T0)];
        list = TrustedCertificates.Add(list, New, T0.AddDays(395), T0.AddDays(1));

        Assert.True(TrustedCertificates.Accepts(list, Old));
        Assert.True(TrustedCertificates.Accepts(list, New));
        Assert.False(TrustedCertificates.Accepts(list, Newest));
        Assert.Equal(Old, TrustedCertificates.Current(list)!.Fingerprint);                  // the one seen last, until the new one is seen
        list = TrustedCertificates.Saw(list, New, null, T0.AddDays(1));
        Assert.Equal(New, TrustedCertificates.Current(list)!.Fingerprint);

        Assert.Equal(2, TrustedCertificates.Prune(list, T0.AddDays(29)).Count);
        Assert.Equal([New], TrustedCertificates.Prune(list, T0.AddDays(30)).Select(c => c.Fingerprint));
        // both ended (a server off for a year): the newest stays, so the console renews it over the old link
        Assert.Equal([New], TrustedCertificates.Prune(list, T0.AddDays(500)).Select(c => c.Fingerprint));
    }

    [Fact]
    public void The_console_lists_a_servers_next_certificate_beside_the_old_one_and_removes_the_old_one_when_it_ends()
    {
        var registry = new InstanceRegistry(Path.Combine(_folder.FullName, "instances.yaml"), _clock);
        registry.Add(new PairedServer(new Uri("https://runner.example:7840"), "runner-1", Old, ManagementApi.Version, "runner", ServerRole.Admin));
        registry.Saw("runner-1", Old, T0.AddDays(20));

        registry.Trust("runner-1", New, T0.AddDays(385));
        var listed = registry.Find("runner-1")!;
        Assert.Equal([Old, New], listed.Fingerprints);
        Assert.Equal(Old, listed.CertificateFingerprint);                                   // the server still presents the old one

        _clock.Now = T0.AddDays(1);
        registry.Saw("runner-1", New, T0.AddDays(385), renewed: true);
        var renewed = new InstanceRegistry(registry.Path, _clock).Find("runner-1")!;        // read back from the file
        Assert.Equal(New, renewed.CertificateFingerprint);
        Assert.Equal(T0.AddDays(1), renewed.Renewed);
        Assert.Equal([Old, New], renewed.Fingerprints);
        Assert.Equal(T0.AddDays(385), renewed.Certificates.Single(c => c.Fingerprint == New).Expires);

        Assert.Equal(2, registry.Prune("runner-1").Fingerprints.Count);
        _clock.Now = T0.AddDays(20);
        Assert.Equal([New], registry.Prune("runner-1").Fingerprints);
        Assert.Equal([New], new InstanceRegistry(registry.Path, _clock).Find("runner-1")!.Fingerprints);
    }

    [Fact]
    public void An_entry_with_the_single_fingerprint_of_an_earlier_version_is_read_as_a_list_of_one_and_written_as_a_list()
    {
        var path = Path.Combine(_folder.FullName, "instances.yaml");
        File.WriteAllText(path, $"instances:\n  - {{id: gw-1, name: gateway, url: 'https://gw.example:7830/', fingerprint: {Old}, apiVersion: 1, paired: '2026-01-05T08:00:00Z'}}\n");
        var registry = new InstanceRegistry(path, _clock);

        var found = registry.Find("gw-1")!;
        Assert.Equal(Old, found.CertificateFingerprint);
        Assert.Equal([Old], found.Fingerprints);
        Assert.Equal(new DateTimeOffset(2026, 1, 5, 8, 0, 0, TimeSpan.Zero), found.Certificates.Single().Added);

        registry.Trust("gw-1", New, null);
        var text = File.ReadAllText(path);
        Assert.Contains("certificates:", text, StringComparison.Ordinal);
        Assert.DoesNotContain(" fingerprint: " + Old + ", apiVersion", text, StringComparison.Ordinal);
        Assert.Equal([Old, New], new InstanceRegistry(path, _clock).Find("gw-1")!.Fingerprints);
    }

    [Fact]
    public void A_server_lists_the_consoles_next_certificate_beside_the_one_it_joined_with_and_only_for_a_console_it_joined()
    {
        var settings = new MemorySettings();
        var consoles = new JoinedConsoles(settings, _clock);
        consoles.Save(new JoinedConsole("console-1", "Console", [1, 2, 3], new Uri("https://console.example:7800"), Old, ServerRole.Admin, null, T0));

        Assert.False(consoles.Trust("console-2", New, T0.AddDays(365)));
        Assert.True(consoles.Trust("console-1", New, T0.AddDays(365)));
        var pin = consoles.Find("console-1")!;
        Assert.Equal([Old, New], pin.Certificates.Select(c => c.Fingerprint));
        Assert.Equal(Old, pin.CertificateFingerprint);

        // the old certificate's entry ends with the console's next addition after it ended
        consoles.Trust("console-1", Old, T0.AddDays(10));
        _clock.Now = T0.AddDays(11);
        Assert.True(consoles.Trust("console-1", Newest, T0.AddDays(800)));
        Assert.Equal([New, Newest], consoles.Find("console-1")!.Certificates.Select(c => c.Fingerprint));
    }

    [Fact]
    public void A_joined_console_kept_with_the_single_thumbprint_of_an_earlier_version_is_read_as_a_list_of_one()
    {
        var settings = new MemorySettings();
        settings.Values["joined-console:console-1"] = $"{{\"url\":\"https://console.example:7800/\",\"thumbprint\":\"{Thumbprints.Format(Old)}\",\"joinedAt\":\"2026-01-05T08:00:00+00:00\"}}";
        var consoles = new JoinedConsoles(settings, _clock);

        Assert.Equal([Old], consoles.Find("console-1")!.Certificates.Select(c => c.Fingerprint));
        Assert.True(consoles.Trust("console-1", New, null));
        Assert.Equal([Old, New], consoles.Find("console-1")!.Certificates.Select(c => c.Fingerprint));
        Assert.Contains("\"certificates\"", settings.Values["joined-console:console-1"], StringComparison.Ordinal);
    }
}
