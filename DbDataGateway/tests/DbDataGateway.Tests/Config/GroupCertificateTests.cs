using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using DbDataGateway.Server.Configuration;
using DbDataGateway.Server.State;
using DbDataGateway.Server.Tls;
using Microsoft.Extensions.Options;

namespace DbDataGateway.Tests.Config;

/// <summary>
/// A group of self-signed instances presents one certificate to people (the Flight SQL and module listeners), kept in its state encrypted with the group's key. The first instance's becomes the group's; the others serve it; when it is due, the first
/// instance to renew puts its renewed one there and the others take that one rather than their own.
/// </summary>
public sealed class GroupCertificateTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "dbgateway-groupcert-" + Guid.NewGuid().ToString("N")[..8]);

    public void Dispose()
    {
        TestFolder.Delete(_directory);
    }

    private static X509Certificate2 Certificate(string name, int days)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=" + name, key, HashAlgorithmName.SHA256);
        using var made = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(days));
        return X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pkcs12), null, X509KeyStorageFlags.Exportable);
    }

    private static bool Due(X509Certificate2 certificate) => certificate.NotAfter.ToUniversalTime() < DateTime.UtcNow.AddDays(30);

    [Fact]
    public void The_first_certificate_is_the_groups_until_it_is_due_and_the_first_renewal_is_the_one_every_instance_takes()
    {
        Directory.CreateDirectory(_directory);
        var state = TestGateway.StateOf(_directory);
        var options = new StaticOptions(new GatewayOptions { DataDirectory = _directory });
        var (a, b) = (new GroupCertificate(state, new GroupSessionKey(state, options)), new GroupCertificate(state, new GroupSessionKey(state, options)));

        var first = a.Choose(() => Certificate("a", 365), Due);
        Assert.Equal(first.Thumbprint, b.Choose(() => Certificate("b", 365), Due).Thumbprint);   // b serves a's, not its own

        // a's renews it once it is due; b, checking after, takes the renewed one and not one of its own
        a.Put(DbDataKit.Hosting.Certificates.CertificateSlot.Current, Certificate("a-old", 10));
        var renewed = a.Choose(() => Certificate("a-renewed", 365), Due);
        Assert.Equal("CN=a-renewed", renewed.Subject);
        Assert.Equal(renewed.Thumbprint, b.Choose(() => Certificate("b-renewed", 365), Due).Thumbprint);

        // what is put there replaces it at once
        var forced = Certificate("forced", 365);
        b.Put(DbDataKit.Hosting.Certificates.CertificateSlot.Current, forced);
        Assert.Equal(forced.Thumbprint, a.Choose(() => Certificate("never", 365), Due).Thumbprint);
        // every state is a group's: the host asks it for the certificate
        Assert.True(a.Enabled);
    }

    private sealed class StaticOptions(GatewayOptions value) : IOptionsMonitor<GatewayOptions>
    {
        public GatewayOptions CurrentValue => value;
        public GatewayOptions Get(string? name) => value;
        public IDisposable? OnChange(Action<GatewayOptions, string?> listener) => null;
    }
}
