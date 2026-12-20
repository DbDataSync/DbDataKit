using System.Security.Cryptography.X509Certificates;
using DbDataKit.Hosting.Certificates;
using DbDataKit.Secrets.Store;
using DbDataKit.Web.Trust;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace DbDataKit.Server.Tests;

/// <summary>
/// The console renews a paired server's management certificate over the link the old one authenticates, on a clock the test moves: inside the window,
/// on a weekday during the day; both certificates stay listed until the old one ends; a server it cannot reach, or one whose switch fails, keeps its old
/// certificate and the Servers page says why; and the console's own certificate is added to each server's list before the console switches to it.
/// </summary>
public sealed class ConsoleCertificateRenewalTests : IAsyncLifetime
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ddk-renewal-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly List<PairableServer> _servers = [];
    private WebApplication _console = null!;

    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    /// <summary>A Wednesday at ten in the morning, <paramref name="days"/> or a few more before <paramref name="end"/>.</summary>
    private static DateTimeOffset WeekdayBefore(DateTime end, int days)
    {
        var day = end.ToUniversalTime().Date.AddDays(-days);
        while (day.DayOfWeek != DayOfWeek.Wednesday) day = day.AddDays(-1);
        return new DateTimeOffset(day.AddHours(10), TimeSpan.Zero);
    }

    public ValueTask InitializeAsync()
    {
        var directory = Path.Combine(_root, "console");
        _console = TestConsole.Build(new ConsoleSettings(directory, new Uri("https://localhost:0")), ConsoleHost.Certificate(directory), _ => { }, webRoot: Path.Combine(directory, "none"));
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var server in _servers) await server.DisposeAsync();
        await _console.DisposeAsync();
        TestFolders.Delete(_root);
    }

    /// <summary>The server's certificate on the test's clock, so the next one it makes starts when the clock says.</summary>
    private static Func<string, ManagementCertificate> Managed(Clock clock, ICertificateShare? share = null) => directory =>
    {
        var store = () => new EncryptedFileSecretStore(SecretKeys.StoreDirectory(directory), SecretKeys.Open(directory));
        var managed = DirectoryCertificate.Manage(directory, store, DirectoryCertificate.Load(directory, store, renewWhenDue: false), time: clock);
        return share is null ? managed : new ManagementCertificate(managed.Options, new CertificateProvider(new DelegateSecretSource((_, _) => "share-password"), time: clock), share, clock, current: managed.Current);
    };

    private async Task<(PairableServer Server, RegisteredInstance Listed)> PairedAsync(string id, Clock clock, ICertificateShare? share = null, JoinedConsoles? consoles = null)
    {
        var server = await PairableServer.StartAsync(instanceId: id, management: Managed(clock, share), consoles: consoles);
        _servers.Add(server);
        var listed = await _console.Services.GetRequiredService<ConsoleInstances>().PairAsync(server.Url, server.NewCodeWith(ServerRole.Admin | ServerRole.Viewer), id, default);
        return (server, listed);
    }

    private ConsoleCertificateRenewal Renewal(TimeProvider clock) => new(
        _console.Services.GetRequiredService<InstanceRegistry>(), _console.Services.GetRequiredService<ConsoleRelay>(), _console.Services.GetRequiredService<ManagementCertificate>(),
        NullLogger<ConsoleCertificateRenewal>.Instance, clock);

    private async Task<string> PresentedAsync(RegisteredInstance instance)
    {
        var (status, said) = await _console.Services.GetRequiredService<ConsoleRelay>().CallAsConsoleAsync(instance, ServerRole.Admin, HttpMethod.Get, CertificateStatusEndpoint.Path, null, default);
        Assert.True(status == 200, said?.ToJsonString());
        return (string)said!["fingerprint"]!;
    }

    private static string Fingerprint(X509Certificate2 certificate) => CertificateFingerprint.Of(certificate);

    [Fact]
    public async Task Inside_the_window_the_console_renews_a_server_and_keeps_both_certificates_listed_until_the_old_one_ends()
    {
        var clock = new Clock(DateTimeOffset.UtcNow);
        var (server, _) = await PairedAsync("runner-1", clock);
        var registry = _console.Services.GetRequiredService<InstanceRegistry>();
        var old = server.Management!.Current!;
        clock.Now = WeekdayBefore(old.NotAfter, 40);
        var renewal = Renewal(clock);

        // outside the window: nothing changes, and the old certificate's end is now known
        await renewal.RenewAsync("runner-1");
        Assert.Equal(Fingerprint(old), Fingerprint(server.Management.Current!));
        Assert.Equal(new DateTimeOffset(old.NotAfter.ToUniversalTime(), TimeSpan.Zero), registry.Find("runner-1")!.Trusted.Single().Expires);

        clock.Now = WeekdayBefore(old.NotAfter, 20);
        await renewal.RenewAsync("runner-1");
        var renewed = server.Management.Current!;
        Assert.NotEqual(Fingerprint(old), Fingerprint(renewed));
        var entry = registry.Find("runner-1")!;
        Assert.Equal([Fingerprint(old), Fingerprint(renewed)], entry.Fingerprints);
        Assert.Equal(Fingerprint(renewed), entry.CertificateFingerprint);
        Assert.Equal(clock.Now, entry.Renewed);
        Assert.Null(renewal.States["runner-1"].Problem);
        // the link never dropped: the console reaches the server with the same pairing, now presenting the new certificate
        Assert.Equal(Fingerprint(renewed), await PresentedAsync(entry));
        Assert.True((await _console.Services.GetRequiredService<ConsoleInstances>().StatusAsync(entry)).Reachable);
        Assert.Null(ServerAreaOperations.CertificateOf(entry, renewal).Warning);

        // the old entry goes once the old certificate ended; the new one stays
        clock.Now = new DateTimeOffset(old.NotAfter.ToUniversalTime(), TimeSpan.Zero).AddHours(1);
        await renewal.RenewAsync("runner-1");
        Assert.Equal([Fingerprint(renewed)], registry.Find("runner-1")!.Fingerprints);
        Assert.Equal(Fingerprint(renewed), await PresentedAsync(registry.Find("runner-1")!));
    }

    [Fact]
    public async Task At_night_or_at_the_weekend_the_renewal_waits_for_the_day_and_the_servers_page_says_so()
    {
        var clock = new Clock(DateTimeOffset.UtcNow);
        var (server, _) = await PairedAsync("runner-1", clock);
        var old = server.Management!.Current!;
        var wednesday = WeekdayBefore(old.NotAfter, 20);
        clock.Now = wednesday.AddHours(12);                                 // ten at night
        var renewal = Renewal(clock);

        await renewal.RenewAsync("runner-1");
        clock.Now = wednesday.AddDays(3);                                   // Saturday morning
        await renewal.RenewAsync("runner-1");
        Assert.Equal(Fingerprint(old), Fingerprint(server.Management.Current!));
        var warning = ServerAreaOperations.CertificateOf(_console.Services.GetRequiredService<InstanceRegistry>().Find("runner-1")!, renewal).Warning;
        Assert.Contains("has not been renewed yet", warning);
        Assert.Contains("on a weekday during the day", warning);

        // fewer than a week left: it is renewed at any hour
        clock.Now = new DateTimeOffset(old.NotAfter.ToUniversalTime().Date.AddDays(-3).AddHours(23), TimeSpan.Zero);
        await renewal.RenewAsync("runner-1");
        Assert.NotEqual(Fingerprint(old), Fingerprint(server.Management.Current!));
    }

    [Fact]
    public async Task A_server_the_console_cannot_reach_in_the_window_shows_the_warning_with_the_reason()
    {
        var clock = new Clock(DateTimeOffset.UtcNow);
        var (server, _) = await PairedAsync("runner-1", clock);
        clock.Now = WeekdayBefore(server.Management!.Current!.NotAfter, 40);
        var renewal = Renewal(clock);
        await renewal.RenewAsync("runner-1");                               // the end of its certificate is known from this pass
        await server.StopAsync();

        clock.Now = WeekdayBefore(server.Management.Current!.NotAfter, 20);
        await renewal.RenewAsync("runner-1");
        var summary = ServerAreaOperations.CertificateOf(_console.Services.GetRequiredService<InstanceRegistry>().Find("runner-1")!, renewal);
        Assert.NotNull(renewal.States["runner-1"].Problem);
        Assert.Contains("has not been renewed yet", summary.Warning);
        Assert.Contains(renewal.States["runner-1"].Problem!, summary.Warning);
        Assert.Equal(clock.Now, summary.Checked);
        Assert.Single(summary.Trusted);
    }

    [Fact]
    public async Task A_switch_that_fails_keeps_the_old_certificate_served_and_the_link_working_and_the_page_says_why()
    {
        var clock = new Clock(DateTimeOffset.UtcNow);
        var (server, _) = await PairedAsync("runner-1", clock, share: new SwitchRefusingShare());
        var old = server.Management!.Current!;
        clock.Now = WeekdayBefore(old.NotAfter, 20);
        var renewal = Renewal(clock);

        await renewal.RenewAsync("runner-1");

        Assert.Equal(Fingerprint(old), Fingerprint(server.Management.Current!));
        Assert.Contains("did not switch", renewal.States["runner-1"].Problem);
        var entry = _console.Services.GetRequiredService<InstanceRegistry>().Find("runner-1")!;
        Assert.Equal(Fingerprint(old), entry.CertificateFingerprint);       // the staged one is listed, but the old one is still the one presented
        Assert.Equal(2, entry.Fingerprints.Count);
        Assert.Equal(Fingerprint(old), await PresentedAsync(entry));
        Assert.Contains("did not switch", ServerAreaOperations.CertificateOf(entry, renewal).Warning);
    }

    [Fact]
    public async Task The_console_adds_its_next_certificate_to_each_servers_list_before_it_switches_and_keeps_every_link()
    {
        var settings = new MemorySettings();
        var consoles = new JoinedConsoles(settings);
        var clock = new Clock(DateTimeOffset.UtcNow);
        var (server, _) = await PairedAsync("runner-1", clock, consoles: consoles);
        var own = _console.Services.GetRequiredService<ManagementCertificate>();
        var before = own.Current!;
        var client = server.Clients.All().Single(c => c.Kind == ClientKind.Console);
        consoles.Save(new JoinedConsole(client.Id, "Console", [1], new Uri("https://localhost:7800"), Fingerprint(before), ServerRole.Admin, null, DateTimeOffset.UtcNow));
        clock.Now = WeekdayBefore(before.NotAfter, 20);
        var renewal = Renewal(clock);

        await renewal.RunAsync();

        var after = own.Current!;
        Assert.True(Fingerprint(before) != Fingerprint(after), renewal.States.GetValueOrDefault(ConsoleCertificateRenewal.Own)?.ToString() ?? "no state");
        Assert.Equal([Fingerprint(before), Fingerprint(after)], consoles.Find(client.Id)!.Certificates.Select(c => c.Fingerprint));
        Assert.Null(renewal.States[ConsoleCertificateRenewal.Own].Problem);
        Assert.Equal(Fingerprint(server.Management!.Current!), await PresentedAsync(_console.Services.GetRequiredService<InstanceRegistry>().Find("runner-1")!));
    }

    [Fact]
    public async Task The_console_waits_to_switch_while_a_server_did_not_take_its_next_certificate()
    {
        var clock = new Clock(DateTimeOffset.UtcNow);
        var (server, _) = await PairedAsync("runner-1", clock, consoles: new JoinedConsoles(new MemorySettings()));
        var own = _console.Services.GetRequiredService<ManagementCertificate>();
        var before = own.Current!;
        await server.StopAsync();
        var renewal = Renewal(new Clock(WeekdayBefore(before.NotAfter, 20)));

        await renewal.RenewOwnAsync();

        Assert.Equal(Fingerprint(before), Fingerprint(own.Current!));
        Assert.Contains("waiting to switch", renewal.States[ConsoleCertificateRenewal.Own].Problem);
        Assert.Contains("runner-1", renewal.States[ConsoleCertificateRenewal.Own].Problem);
    }

    private sealed class MemorySettings : IGroupSettings
    {
        private readonly Dictionary<string, string> _values = [];
        public string? Get(string name) { lock (_values) return _values.GetValueOrDefault(name); }
        public string Put(string name, string value, string? expected = null)
        {
            lock (_values)
            {
                if (!_values.TryGetValue(name, out var was) || was == expected) _values[name] = value;
                return _values[name];
            }
        }
    }

    /// <summary>A group share that keeps what is staged but cannot keep the certificate a switch puts in use, as a state that is down at that moment.</summary>
    private sealed class SwitchRefusingShare : ICertificateShare
    {
        private readonly Dictionary<CertificateSlot, X509Certificate2> _slots = [];
        public bool Enabled => true;
        public X509Certificate2? Get(CertificateSlot slot) { lock (_slots) return _slots.GetValueOrDefault(slot); }
        public X509Certificate2 Offer(CertificateSlot slot, X509Certificate2 certificate, X509Certificate2? replacing)
        {
            lock (_slots)
            {
                if (_slots.TryGetValue(slot, out var held) && held.Thumbprint != replacing?.Thumbprint) return held;
                return _slots[slot] = certificate;
            }
        }
        public void Put(CertificateSlot slot, X509Certificate2 certificate) => throw new IOException("The group's state cannot be written now.");
        public void Clear(CertificateSlot slot) { lock (_slots) _slots.Remove(slot); }
    }
}
