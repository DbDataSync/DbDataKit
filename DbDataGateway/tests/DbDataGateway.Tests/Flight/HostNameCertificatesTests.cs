using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json.Nodes;
using DbDataKit.Config.Yaml;
using DbDataKit.Secrets;
using DbDataKit.Web.Trust;
using DbDataGateway.Server.Configuration;
using DbDataGateway.Server.Hosting;
using DbDataGateway.Server.Secrets;
using DbDataGateway.Server.State;
using DbDataGateway.Server.Tls;
using DbDataGateway.Tests.Support;

namespace DbDataGateway.Tests.Flight;

/// <summary>
/// The group's host-name list: what it accepts, and the certificate each listener serves for a name. The public and Flight SQL listeners serve a name its own certificate, a name under a wildcard the wildcard's,
/// any other name on the list the public self-signed certificate; the management listener serves the Gateway's own whatever name is asked for, so the certificate a console pinned never changes with the list.
/// </summary>
public sealed class HostNameCertificatesTests : IAsyncDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "dbgateway-hostnames-" + Guid.NewGuid().ToString("N")[..8]);
    private WebApplication? _app;

    public HostNameCertificatesTests() => Directory.CreateDirectory(_dir);

    public async ValueTask DisposeAsync()
    {
        if (_app is not null) { await _app.StopAsync(); await _app.DisposeAsync(); }
        TempTree.Delete(_dir);
    }

    private static (HostNameList? List, IReadOnlyList<string> Problems) Parse(string json) => HostNames.Parse(JsonNode.Parse(json));

    [Fact]
    public void A_list_holds_names_and_wildcards_with_two_marks_on_names_of_the_list()
    {
        var (list, problems) = Parse("""{"names": [{"name": "Data.Example.com."}, {"name": "*.apps.example.com", "certificate": "secret:dbdatakit:gateway:apps-cert"}], "signInHost": "data.example.com", "defaultAppHost": "data.example.com", "publicPort": 443}""");
        Assert.Empty(problems);
        Assert.Equal(["data.example.com", "*.apps.example.com"], list!.Names.Select(n => n.Name));
        Assert.Equal("data.example.com", list.SignInHost);
        Assert.Equal(443, list.PublicPort);
        Assert.Equal("*.apps.example.com", list.EntryFor("sales.apps.example.com")!.Name);   // one label under the wildcard
        Assert.Null(list.EntryFor("a.b.apps.example.com"));                                  // two labels under it are not covered
        Assert.Null(list.EntryFor("apps.example.com"));
        Assert.Equal("data.example.com", list.EntryFor("DATA.example.com")!.Name);
    }

    [Theory]
    [InlineData("""{"names": [{"name": "10.1.2.3"}]}""", "is an IP address")]
    [InlineData("""{"names": [{"name": "*.com"}]}""", "at least two labels")]
    [InlineData("""{"names": [{"name": "a.*.example.com"}]}""", "whole first label")]
    [InlineData("""{"names": [{"name": "a.example.com"}, {"name": "A.example.com"}]}""", "on the list twice")]
    [InlineData("""{"names": [{"name": "a.example.com"}], "signInHost": "b.example.com"}""", "not on the list")]
    [InlineData("""{"names": [{"name": "*.apps.example.com"}], "defaultAppHost": "*.apps.example.com"}""", "a wildcard")]
    [InlineData("""{"names": [{"name": "a.example.com", "certificate": "MIIK..."}]}""", "not a secret reference")]
    [InlineData("""{"names": [], "primary": "a.example.com"}""", "`primary` is not a field")]
    [InlineData("""{"names": [], "publicPort": 70000}""", "`publicPort` is a port number")]
    public void A_wrong_list_is_refused_naming_the_entry(string json, string expected)
    {
        var (list, problems) = Parse(json);
        Assert.Null(list);
        Assert.Contains(problems, p => p.Contains(expected, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("tls: { mode: selfSigned, hostnames: [gateway.example.com] }", "Tls.Hostnames", "`tls.hostnames` is gone")]
    [InlineData("apps: { domain: apps.example.com }", "Apps.Domain", "`apps.domain` is gone")]
    [InlineData("identity: { publicUrl: 'https://identity.example.com' }", "Identity.PublicUrl", "sign-in host")]
    [InlineData("apps: { publicUrl: 'https://apps.example.com' }", "Apps.PublicUrl", "default app host")]
    public void An_old_host_setting_stops_the_start_naming_the_file_and_the_host_name_list(string section, string keyPath, string expected)
    {
        var file = GatewayConfigFile.PathIn(_dir);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, $"schemaVersion: 2\n{section}\n");
        var load = Config.ConfigTestSupport.LoadDirectory(GatewayConfigFile.DirectoryIn(_dir));
        Assert.Null(load.Value);
        var refusal = Assert.Single(load.Diagnostics, d => d.Severity == ConfigSeverity.Error);
        Assert.Equal(keyPath, refusal.KeyPath);
        Assert.EndsWith("server.yaml", refusal.Path, StringComparison.Ordinal);
        Assert.Contains(expected, refusal.Message, StringComparison.Ordinal);
        Assert.Contains("host-name list", refusal.Fix, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Each_listener_serves_each_name_its_certificate_and_the_management_listener_keeps_the_gateways_own()
    {
        var named = Certificate("named.test");
        var wildcard = Certificate("*.apps.test");
        var store = SecretsRuntime.OpenStore(new GatewayOptions { DataDirectory = _dir });
        await store.SetAsync(SecretName.Parse("dbdatakit:gateway:test:named-cert"), SecretValue.From(Convert.ToBase64String(named.Export(X509ContentType.Pkcs12, "pw"))), TestContext.Current.CancellationToken);
        await store.SetAsync(SecretName.Parse("dbdatakit:gateway:test:named-pw"), SecretValue.From("pw"), TestContext.Current.CancellationToken);
        await store.SetAsync(SecretName.Parse("dbdatakit:gateway:test:apps-cert"), SecretValue.From(Convert.ToBase64String(wildcard.Export(X509ContentType.Pkcs12))), TestContext.Current.CancellationToken);
        Directory.CreateDirectory(Path.Combine(GatewayConfigFile.DirectoryIn(_dir), "gateway"));
        File.WriteAllText(Path.Combine(GatewayConfigFile.DirectoryIn(_dir), HostNames.FileName), HostNames.ToFile(new HostNameList(
        [
            new HostNameEntry("data.test"),
            new HostNameEntry("named.test", "secret:dbdatakit:gateway:test:named-cert", "secret:dbdatakit:gateway:test:named-pw"),
            new HostNameEntry("*.apps.test", "secret:dbdatakit:gateway:test:apps-cert"),
        ], SignInHost: "data.test")));

        var (publicPort, flightPort, managementPort) = (0, 0, 0);
        _app = await TestPorts.StartAsync(() =>
        {
            (publicPort, flightPort, managementPort) = (TestPorts.Free(), TestPorts.Free(), TestPorts.Free());
            return TestGateway.Build([
                $"--Gateway:DataDirectory={_dir}", "--Gateway:Tls:Mode=SelfSigned",
                $"--Gateway:Public:Listen=https://127.0.0.1:{publicPort}", $"--Gateway:FlightSql:Listen=https://127.0.0.1:{flightPort}",
                "--Gateway:Management:Enabled=true", $"--Gateway:Management:Listen=https://127.0.0.1:{managementPort}",
            ]);
        });
        var own = _app.Services.GetRequiredService<GatewayOwnCertificate>().Current!;

        foreach (var port in new[] { publicPort, flightPort })
        {
            Assert.Equal(named.Thumbprint, await ServedAsync(port, "named.test"));
            Assert.Equal(wildcard.Thumbprint, await ServedAsync(port, "sales.apps.test"));
            var selfSigned = await ServedCertificateAsync(port, "data.test");
            Assert.NotEqual(own.Thumbprint, selfSigned.Thumbprint);
            Assert.True(HostNames.CertificateCovers(selfSigned, "data.test"));
            Assert.True(HostNames.CertificateCovers(selfSigned, "named.test"));
            Assert.Equal(own.Thumbprint, await ServedAsync(port, "localhost"));          // a name that is not on the list
        }
        foreach (var name in new[] { "named.test", "data.test", "sales.apps.test", "localhost" })
            Assert.Equal(own.Thumbprint, await ServedAsync(managementPort, name));
    }

    private static X509Certificate2 Certificate(string name)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest($"CN={name}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName(name);
        request.CertificateExtensions.Add(san.Build());
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false));
        using var made = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddDays(30));
        return X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pkcs12), null, X509KeyStorageFlags.Exportable);
    }

    private static async Task<string> ServedAsync(int port, string name) => (await ServedCertificateAsync(port, name)).Thumbprint;

    /// <summary>The certificate the listener on <paramref name="port"/> presents to a client that asks for <paramref name="name"/>.</summary>
    private static async Task<X509Certificate2> ServedCertificateAsync(int port, string name)
    {
        X509Certificate2? served = null;
        using var tcp = new TcpClient();
        await tcp.ConnectAsync("127.0.0.1", port, TestContext.Current.CancellationToken);
        #pragma warning disable CA5359 // a test server with a certificate made for the test; the test checks what it serves, not who it is
        await using var tls = new SslStream(tcp.GetStream(), false, (_, certificate, _, _) =>
        #pragma warning restore CA5359
        {
            served = certificate is null ? null : X509CertificateLoader.LoadCertificate(certificate.GetRawCertData());
            return true;
        });
        await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
        {
            TargetHost = name,
            ApplicationProtocols = [SslApplicationProtocol.Http2, SslApplicationProtocol.Http11],
        }, TestContext.Current.CancellationToken);
        return served ?? throw new InvalidOperationException($"No certificate was presented on {port} for {name}.");
    }
}
