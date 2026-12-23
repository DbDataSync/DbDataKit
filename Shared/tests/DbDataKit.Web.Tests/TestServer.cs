using System.Net;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using DbDataKit.Secrets;
using DbDataKit.Web.Trust;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Https;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Xunit;

namespace DbDataKit.Web.Tests;

/// <summary>A real Kestrel on loopback with a self-signed certificate: a console or a server as the join exchange has it.</summary>
internal sealed class TestServer : IAsyncDisposable
{
    public const string InstanceId = "server-instance-1";
    private readonly WebApplication _app;

    public Uri Url { get; }
    public string Id { get; }
    public string Fingerprint { get; }
    public string Directory { get; }

    private TestServer(WebApplication app, Uri url, string fingerprint, string directory, string id)
    {
        (_app, Url, Fingerprint, Directory, Id) = (app, url, fingerprint, directory, id);
    }

    /// <summary>A handler that trusts the one certificate whose fingerprint is <paramref name="fingerprint"/>, as a test's client of this server.</summary>
    public static HttpMessageHandler Pinned(string fingerprint) => new SocketsHttpHandler
    {
        SslOptions = new() { RemoteCertificateValidationCallback = (_, certificate, _, _) =>
            certificate is not null && DbDataKit.Hosting.Certificates.CertificateFingerprint.Of(new X509Certificate2(certificate)) == fingerprint },
    };

    public static X509Certificate2 SelfSigned()
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=localhost", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName("localhost");
        names.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(names.Build());
        using var made = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddDays(1));
        return X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pfx), null); // Windows wants a key it can hand to Schannel
    }

    public static async Task<TestServer> StartAsync(Action<WebApplication, TestServer>? map = null, X509Certificate2? certificate = null, string instanceId = InstanceId,
        X509Certificate2Collection? chain = null)
    {
        var directory = System.IO.Directory.CreateTempSubdirectory("test-server").FullName;
        certificate ??= SelfSigned();
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        // A chain is served from a context built offline, as the services serve theirs (SuiteCredential.ServerContext): Kestrel's ServerCertificateChain
        // builds the chain online, which Windows refuses for the suite's own root ("An unknown chain building error occurred").
        var context = chain is null ? null : SslStreamCertificateContext.Create(certificate, chain, offline: true);
        builder.WebHost.ConfigureKestrel(o => o.Listen(IPAddress.Loopback, 0, listen =>
        {
            if (context is null) listen.UseHttps(https => https.ServerCertificate = certificate);
            else listen.UseHttps(new TlsHandshakeCallbackOptions
            {
                OnConnection = _ => ValueTask.FromResult(new SslServerAuthenticationOptions { ServerCertificateContext = context }),
            });
        }));
        var app = builder.Build();
        app.UseManagementApiVersion();
        var fingerprint = DbDataKit.Hosting.Certificates.CertificateFingerprint.Of(certificate);
        var holder = new TestServer(app, new Uri("https://127.0.0.1:1"), fingerprint, directory, instanceId);
        map?.Invoke(app, holder);
        await app.StartAsync();
        var url = new Uri(app.Urls.First());
        return new TestServer(app, url, fingerprint, directory, instanceId);
    }

    /// <summary>
    /// A console's listener for peers: it presents a certificate <paramref name="suite"/> issued, with the issuing key's and the root after it, and
    /// <paramref name="suite"/> names that certificate as the console's own.
    /// </summary>
    public static async Task<TestServer> StartConsoleAsync(DbDataKit.Trust.LocalSuiteIssuer suite, Action<WebApplication, TestServer> map, string instanceId = InstanceId)
    {
        using var credential = suite.Peer(DbDataKit.Trust.SuiteName.Of("console", null, "console-test"), "127.0.0.1", "localhost");
        return await StartAsync((app, holder) =>
        {
            suite.ConsoleThumbprint = holder.Fingerprint;
            map(app, holder);
        }, credential.WithKey(), instanceId, credential.Chain());
    }

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
        System.IO.Directory.Delete(Directory, recursive: true);
    }
}

internal sealed class MemorySecrets : ISecretStore, ISecretProvider
{
    public Dictionary<string, string> Values { get; } = [];
    public string Name => "memory";
    public bool CanHandle(SecretRef reference) => true;
    public Task SetAsync(SecretName name, SecretValue value, CancellationToken ct = default) { Values[name.ToString()] = value.RevealString(); return Task.CompletedTask; }
    public Task DeleteAsync(SecretName name, CancellationToken ct = default) { Values.Remove(name.ToString()); return Task.CompletedTask; }
    public async IAsyncEnumerable<SecretName> ListAsync(string prefix, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
    {
        foreach (var key in Values.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal))) yield return SecretName.Parse(key);
        await Task.CompletedTask;
    }
    public ValueTask<SecretValue?> TryResolveAsync(SecretRef reference, CancellationToken ct = default) =>
        ValueTask.FromResult(Values.TryGetValue(reference.Target, out var v) ? SecretValue.From(v) : null);
}


internal static class SuiteRequests
{
    /// <summary>A certificate request for a new key, as a joining server sends one.</summary>
    public static byte[] New()
    {
        using var key = DbDataKit.Trust.SuiteCredential.NewKey();
        return DbDataKit.Trust.SuiteCredential.Request(key);
    }
}
