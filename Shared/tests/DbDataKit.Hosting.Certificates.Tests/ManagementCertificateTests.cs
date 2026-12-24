using System.Security.Cryptography.X509Certificates;

namespace DbDataKit.Hosting.Certificates.Tests;

/// <summary>A server's own certificate: made once, renewed by its upkeep when it is due, and shared by the instances of a group.</summary>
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
    public void A_due_certificate_is_kept_at_the_start_unless_its_renewal_is_asked_for()
    {
        var first = Make().Load(renewWhenDue: true);
        _time.Now = T0.AddDays(350);

        Assert.Equal(first.Thumbprint, Make().Load(renewWhenDue: false).Thumbprint);
        _time.Now = T0.AddDays(400);                                           // even past its end: the upkeep renews it
        Assert.Equal(first.Thumbprint, Make().Load(renewWhenDue: false).Thumbprint);
        Assert.NotEqual(first.Thumbprint, Make().Load(renewWhenDue: true).Thumbprint);
    }

    [Fact]
    public void A_file_or_store_certificate_is_not_renewed_here()
    {
        using var made = SelfSignedCertificateGenerator.Create(SelfSignedCertificateGenerator.Discover([], _time, 365));
        File.WriteAllBytes(_dir.File("given.pfx"), made.Export(X509ContentType.Pfx));
        var certificate = new ManagementCertificate(new CertificateOptions { Mode = CertificateMode.File, Path = _dir.File("given.pfx") }, new CertificateProvider(_secrets, time: _time), time: _time);
        certificate.Load(renewWhenDue: false);

        Assert.False(certificate.Renewable);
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
    public void The_instances_of_a_group_serve_one_certificate_and_a_renewal_at_one_reaches_the_others_at_their_next_check()
    {
        var share = new MemoryShare();
        var (a, b) = (Make(share, "a"), Make(share, "b"));
        var first = a.Load(renewWhenDue: false);
        Assert.Equal(first.Thumbprint, b.Load(renewWhenDue: false).Thumbprint);

        _time.Now = T0.AddDays(350);
        Assert.True(b.Upkeep(renewItself: true));
        var renewed = b.Current!;
        Assert.NotEqual(first.Thumbprint, renewed.Thumbprint);
        Assert.Equal(first.Thumbprint, a.Current!.Thumbprint);
        Assert.True(a.Upkeep(renewItself: true));
        Assert.Equal(renewed.Thumbprint, a.Current!.Thumbprint);   // a takes b's renewal rather than making one of its own
    }

    private sealed class MemoryShare : ICertificateShare
    {
        private X509Certificate2? _held;

        public bool Enabled => true;

        public X509Certificate2? Get() => _held;

        public X509Certificate2 Offer(X509Certificate2 certificate, X509Certificate2? replacing)
        {
            if (_held is not null && _held.Thumbprint != replacing?.Thumbprint) return _held;
            return _held = certificate;
        }
    }
}
