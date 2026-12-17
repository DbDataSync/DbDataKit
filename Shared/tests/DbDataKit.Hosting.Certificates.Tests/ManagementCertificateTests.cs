using System.Security.Cryptography.X509Certificates;

namespace DbDataKit.Hosting.Certificates.Tests;

/// <summary>A server's management certificate: made once, staged and switched by its console, renewed by itself only while it joined none.</summary>
public sealed class ManagementCertificateTests : IDisposable
{
    private static readonly DateTimeOffset T0 = new(2026, 3, 2, 10, 0, 0, TimeSpan.Zero);
    private readonly TempDir _dir = new();
    private readonly FakeTime _time = new(T0);
    private readonly InMemorySecretSource _secrets = new();

    public void Dispose() => _dir.Dispose();

    private ManagementCertificate Make(ICertificateShare? share = null, string folder = "") =>
        new(new CertificateOptions { Mode = CertificateMode.SelfSigned, Path = Path.Combine(_dir.Path, folder, "server.pfx"), PasswordSecretName = "pfx" },
            new CertificateProvider(_secrets, time: _time), share, _time);

    [Fact]
    public void A_certificate_lasts_a_year_and_is_due_in_the_thirty_days_before_it_ends()
    {
        var certificate = Make();
        var made = certificate.Load(renewWhenDue: true);

        Assert.InRange((made.NotAfter.ToUniversalTime() - T0.UtcDateTime).TotalDays, CertificateOptions.DefaultValidityDays - 1, CertificateOptions.DefaultValidityDays + 1);
        Assert.False(certificate.Due(made));
        _time.Now = T0.AddDays(CertificateOptions.DefaultValidityDays - CertificateOptions.DefaultRenewBeforeDays + 1);
        Assert.True(certificate.Due(made));
    }

    [Fact]
    public void A_server_whose_console_renews_it_keeps_a_due_certificate_at_its_start_and_one_that_joined_none_replaces_it()
    {
        var first = Make().Load(renewWhenDue: true);
        _time.Now = T0.AddDays(350);

        Assert.Equal(first.Thumbprint, Make().Load(renewWhenDue: false).Thumbprint);
        _time.Now = T0.AddDays(400);                                           // even past its end: the console still trusts it and renews it over that link
        Assert.Equal(first.Thumbprint, Make().Load(renewWhenDue: false).Thumbprint);
        Assert.NotEqual(first.Thumbprint, Make().Load(renewWhenDue: true).Thumbprint);
    }

    [Fact]
    public void A_staged_certificate_is_kept_without_being_served_until_the_switch_and_asking_again_returns_the_same_one()
    {
        var certificate = Make();
        var served = certificate.Load(renewWhenDue: false);

        var staged = certificate.Stage();
        Assert.NotEqual(served.Thumbprint, staged.Thumbprint);
        Assert.Equal(served.Thumbprint, certificate.Current!.Thumbprint);
        Assert.True(File.Exists(certificate.NextPath));
        Assert.Equal(staged.Thumbprint, certificate.Stage().Thumbprint);
        Assert.Equal(staged.Thumbprint, Make().Stage().Thumbprint);            // a restart in between keeps it too

        var switched = certificate.Switch(CertificateFingerprint.Of(staged));
        Assert.Equal(staged.Thumbprint, switched.Thumbprint);
        Assert.Equal(staged.Thumbprint, certificate.Served.Current!.Thumbprint);
        Assert.False(File.Exists(certificate.NextPath));
        Assert.Null(certificate.Staged);
        Assert.Equal(staged.Thumbprint, Make().Load(renewWhenDue: false).Thumbprint);   // the next start serves the new one
        Assert.Equal(staged.Thumbprint, certificate.Switch(CertificateFingerprint.Of(staged)).Thumbprint);   // a repeated switch changes nothing
    }

    [Fact]
    public void A_switch_to_a_certificate_that_is_not_staged_is_refused_and_the_one_served_stays()
    {
        var certificate = Make();
        var served = certificate.Load(renewWhenDue: false);

        Assert.Throws<CertificateSwitchException>(() => certificate.Switch(new string('0', 64)));
        certificate.Stage();
        Assert.Throws<CertificateSwitchException>(() => certificate.Switch(new string('0', 64)));
        Assert.Equal(served.Thumbprint, certificate.Current!.Thumbprint);
    }

    [Fact]
    public void A_switch_that_cannot_keep_the_new_certificate_is_refused_and_the_one_served_stays()
    {
        var certificate = Make(new BrokenShare());
        var served = certificate.Load(renewWhenDue: false);
        var staged = certificate.Stage();

        var refused = Assert.Throws<CertificateSwitchException>(() => certificate.Switch(CertificateFingerprint.Of(staged)));
        Assert.IsType<IOException>(refused.InnerException);
        Assert.Equal(served.Thumbprint, certificate.Current!.Thumbprint);
    }

    [Fact]
    public void A_file_or_store_certificate_is_not_staged_here()
    {
        using var made = SelfSignedCertificateGenerator.Create(SelfSignedCertificateGenerator.Discover([], _time, 365));
        File.WriteAllBytes(_dir.File("given.pfx"), made.Export(X509ContentType.Pfx));
        var certificate = new ManagementCertificate(new CertificateOptions { Mode = CertificateMode.File, Path = _dir.File("given.pfx") }, new CertificateProvider(_secrets, time: _time), time: _time);
        certificate.Load(renewWhenDue: false);

        Assert.False(certificate.Renewable);
        Assert.Throws<NotSupportedException>(() => certificate.Stage());
        Assert.False(certificate.Upkeep(renewItself: true));
    }

    [Fact]
    public void The_upkeep_renews_a_due_certificate_only_while_the_server_renews_its_own()
    {
        var certificate = Make();
        var first = certificate.Load(renewWhenDue: false);
        Assert.False(certificate.Upkeep(renewItself: true));

        _time.Now = T0.AddDays(350);
        Assert.False(certificate.Upkeep(renewItself: false));
        Assert.Equal(first.Thumbprint, certificate.Current!.Thumbprint);
        Assert.True(certificate.Upkeep(renewItself: true));
        Assert.NotEqual(first.Thumbprint, certificate.Current!.Thumbprint);
    }

    [Fact]
    public void The_upkeep_loads_a_certificate_no_listener_asked_for_yet()
    {
        var certificate = Make();
        Assert.True(certificate.Upkeep(renewItself: true));
        Assert.NotNull(certificate.Current);
    }

    [Fact]
    public void The_instances_of_a_group_serve_one_certificate_and_a_switch_at_one_reaches_the_others_at_their_next_check()
    {
        var share = new MemoryShare();
        var (a, b) = (Make(share, "a"), Make(share, "b"));
        var first = a.Load(renewWhenDue: false);
        Assert.Equal(first.Thumbprint, b.Load(renewWhenDue: false).Thumbprint);

        var staged = a.Stage();
        Assert.Equal(staged.Thumbprint, b.Stage().Thumbprint);
        b.Switch(CertificateFingerprint.Of(staged));
        Assert.Equal(first.Thumbprint, a.Current!.Thumbprint);
        Assert.True(a.Upkeep(renewItself: false));
        Assert.Equal(staged.Thumbprint, a.Current!.Thumbprint);
        Assert.Null(a.Staged);
    }

    private class MemoryShare : ICertificateShare
    {
        private readonly Dictionary<CertificateSlot, X509Certificate2> _slots = [];

        public bool Enabled => true;

        public X509Certificate2? Get(CertificateSlot slot) => _slots.GetValueOrDefault(slot);

        public X509Certificate2 Offer(CertificateSlot slot, X509Certificate2 certificate, X509Certificate2? replacing)
        {
            if (_slots.TryGetValue(slot, out var held) && held.Thumbprint != replacing?.Thumbprint) return held;
            return _slots[slot] = certificate;
        }

        public virtual void Put(CertificateSlot slot, X509Certificate2 certificate) => _slots[slot] = certificate;

        public void Clear(CertificateSlot slot) => _slots.Remove(slot);
    }

    private sealed class BrokenShare : MemoryShare
    {
        public override void Put(CertificateSlot slot, X509Certificate2 certificate) =>
            throw new IOException("The group's state cannot be written.");
    }
}
