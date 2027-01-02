using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json.Nodes;
using DbDataKit.Hosting.Startup;
using DbDataKit.Sandbox;

namespace DbDataKit.Host.Tests;

/// <summary>
/// A vault node from the release's OpenBao image (<c>dist/images/openbao.pin</c>) on Docker: the host starts it with its fixed options and gives it
/// its files through standard input; it answers over TLS with the node's certificate, unseals itself from the static seal key, keeps a secret, and
/// after its container stops and starts again it unseals with no person once the host gives it its files again. The test skips where no Docker
/// engine answers, and fails there with <c>DBDATAKIT_TEST_REQUIRE_DOCKER=true</c>.
/// </summary>
public sealed class HostVaultNodeDockerTests(ServiceHostDockerTests.Engine engine) : IClassFixture<ServiceHostDockerTests.Engine>, IAsyncLifetime
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private readonly string root = Directory.CreateTempSubdirectory("host-vault-docker-").FullName;
    private readonly string prefix = "dbdatakit-test-" + Guid.NewGuid().ToString("N")[..8];

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        if (engine.Docker is { } docker)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(1));
            foreach (var id in await docker.ListAsync($"{ServiceContainerSpec.HostLabel}={prefix}", timeout.Token)) await docker.RemoveAsync(id, timeout.Token);
            await docker.RemoveVolumeAsync($"{prefix}-{VaultNodeContainerSpec.Service}", timeout.Token);
        }
        Directory.Delete(root, recursive: true);
    }

    /// <summary>The image the release copies, as its pin names it.</summary>
    internal static string PinnedImage()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            var pin = Path.Combine(folder.FullName, "dist", "images", "openbao.pin");
            if (File.Exists(pin)) return File.ReadLines(pin).First(l => l.Length > 0 && !l.StartsWith('#')).Trim();
        }
        throw new FileNotFoundException("dist/images/openbao.pin is not above the test's folder.");
    }

    [Fact(Timeout = HostTestTimeouts.Docker)]
    public async Task A_node_from_the_release_s_image_answers_over_TLS_keeps_a_secret_and_unseals_itself_after_a_restart()
    {
        engine.Need();
        var platform = new DockerServiceContainers(engine.Docker!);
        var (authority, node, key) = Certificates();
        using var authorityCertificate = authority;
        var settings = new HostSettings(DockerApi.DockerSocket, root, [new HostedService(SuiteServices.Runner, "unused@sha256:" + new string('0', 64), [])])
        {
            Prefix = prefix,
            VaultImage = PinnedImage(),
        };
        var placed = new HostVaultNodeSettings(PinnedImage(), "test", "node-1", "127.0.0.1", []);
        var seal = RandomNumberGenerator.GetBytes(32);
        var host = new HostVaultNode(settings, platform, new Given(new VaultNodeSecrets(seal, node, key, authority.ExportCertificatePem())), () => (placed, null));

        var id = await host.EnsureAsync(Cancel);
        Assert.NotNull(id);

        using var self = Presented(node, key);
        using var http = Client(authority, self);
        Assert.Equal(HttpStatusCode.NotImplemented, await HealthAsync(http));   // up, not initialized yet

        // with a static seal, initialising gives recovery keys and a root token, and the node unseals itself
        using var init = await http.PutAsJsonAsync("v1/sys/init", new { recovery_shares = 1, recovery_threshold = 1 }, Cancel);
        var text = await init.Content.ReadAsStringAsync(Cancel);
        Assert.True(init.IsSuccessStatusCode, text);
        var answer = JsonNode.Parse(text)!.AsObject();
        var rootToken = (string)answer["root_token"]!;
        Assert.Single(answer["recovery_keys_base64"]!.AsArray());
        Assert.Equal(HttpStatusCode.OK, await HealthAsync(http));

        http.DefaultRequestHeaders.Add("X-Vault-Token", rootToken);
        (await http.PostAsJsonAsync("v1/sys/mounts/secret", new { type = "kv", options = new { version = "2" } }, Cancel)).EnsureSuccessStatusCode();
        (await http.PostAsJsonAsync("v1/secret/data/db/orders", new { data = new { password = "kept" } }, Cancel)).EnsureSuccessStatusCode();

        // the container stops and starts: its in-memory files are gone, and it waits until the host gives them again
        await platform.StopAsync(id!, 10, Cancel);
        await platform.StartAsync(id!, Cancel);
        Assert.Equal(id, await host.EnsureAsync(Cancel));
        Assert.Equal(HttpStatusCode.OK, await HealthAsync(http));
        var read = (await http.GetFromJsonAsync<JsonObject>("v1/secret/data/db/orders", Cancel))!;
        Assert.Equal("kept", (string?)read["data"]!["data"]!["password"]);
    }

    [Fact(Timeout = HostTestTimeouts.Docker)]
    public async Task The_first_node_s_host_initialises_the_cluster_keeps_the_recovery_key_turns_on_the_nodes_sign_in_and_revokes_the_root_token()
    {
        engine.Need();
        var platform = new DockerServiceContainers(engine.Docker!);
        var (authority, node, key) = Certificates();
        using var authorityCertificate = authority;
        var settings = new HostSettings(DockerApi.DockerSocket, root, [new HostedService(SuiteServices.Runner, "unused@sha256:" + new string('0', 64), [])])
        {
            Prefix = prefix,
            VaultImage = PinnedImage(),
        };
        var placed = new HostVaultNodeSettings(PinnedImage(), "test", "node-1", "127.0.0.1", []) { First = true };
        var host = new HostVaultNode(settings, platform, new Given(new VaultNodeSecrets(RandomNumberGenerator.GetBytes(32), node, key, authority.ExportCertificatePem())), () => (placed, null));
        Assert.NotNull(await host.EnsureAsync(Cancel));
        using var self = Presented(node, key);
        using (var waiting = Client(authority, self))
            Assert.Equal(HttpStatusCode.NotImplemented, await HealthAsync(waiting));   // up, not initialised
        var master = new HostMasterKey(Path.Combine(root, "keys"));
        master.Ensure();
        var secrets = new HostVaultSecrets(Path.Combine(root, "keys"), master);
        // the authority issued it, so it is the issuer kept beside it, as the issuing certificate is kept beside a suite certificate
        secrets.StoreCertificate(node + "\n" + authority.ExportCertificatePem() + "\n", key, authority.ExportCertificatePem());
        var reported = new List<string>();
        var log = new Said();
        var setUp = new HostVaultSetUp(secrets, _ => Client(authority, self), (zone, _, _) => { reported.Add(zone); return Task.CompletedTask; }, (_, _) => Task.FromResult(new DbDataKit.Trust.SealState(false)), log: log);

        Assert.True(await setUp.EnsureAsync(placed, Cancel), log.Text);
        Assert.Equal(["test"], reported);
        Assert.Equal((true, true), secrets.Recovery("test"));
        Assert.NotNull(secrets.RecoveryKey("test"));
        Assert.False(await setUp.EnsureAsync(placed, Cancel));
        // a node of the zone signs in with its certificate, with the nodes' policy
        Assert.Contains(TrustZoneVaultRole, await SignInAsync(authority, node, key));

        // a host stopped before the revocation finishes from the recovery key at its next look
        var recovery = secrets.RecoveryKey("test")!;
        secrets.StoreRecovery("test", recovery);
        Assert.True(await new HostVaultSetUp(secrets, _ => Client(authority, self), (zone, _, _) => { reported.Add(zone); return Task.CompletedTask; }, (_, _) => Task.FromResult(new DbDataKit.Trust.SealState(false)), log: log).EnsureAsync(placed, Cancel), log.Text);
        Assert.Equal(2, reported.Count);
        Assert.Contains(TrustZoneVaultRole, await SignInAsync(authority, node, key));
    }

    private const string TrustZoneVaultRole = DbDataKit.Trust.TrustZoneVault.NodesRole;

    // the node's certificate with its key, which the host presents: the node's listener takes only a caller with a certificate under the authority
    private static X509Certificate2 Presented(string nodePem, string keyPem)
    {
        using var certificate = X509Certificate2.CreateFromPem(nodePem, keyPem);
        return X509CertificateLoader.LoadPkcs12(certificate.Export(X509ContentType.Pkcs12), null);
    }

    // signs in at the certificate sign-in with the node's certificate; the policies of the token it gets
    private static async Task<string> SignInAsync(X509Certificate2 authority, string nodePem, string keyPem)
    {
        using var exported = Presented(nodePem, keyPem);
        using var http = Client(authority, exported);
        using var login = await http.PostAsJsonAsync($"v1/auth/{DbDataKit.Trust.TrustZoneVault.CertificateMount}/login", new { name = TrustZoneVaultRole }, Cancel);
        var text = await login.Content.ReadAsStringAsync(Cancel);
        Assert.True(login.IsSuccessStatusCode, text);
        return JsonNode.Parse(text)!["auth"]!["policies"]!.ToJsonString();
    }

    private static async Task<HttpStatusCode> HealthAsync(HttpClient http)
    {
        // a node answers 200 active, 429 standby, 501 not initialized, 503 sealed; it takes a few seconds to start, and a lone node a moment more to
        // become active after it unsealed
        for (var tries = 0; ; tries++)
        {
            try
            {
                using var response = await http.GetAsync("v1/sys/health", Cancel);
                if (response.StatusCode is not (HttpStatusCode.ServiceUnavailable or HttpStatusCode.TooManyRequests) || tries > 60) return response.StatusCode;
            }
            catch (HttpRequestException) when (tries < 60)
            {
                // not listening yet
            }
            await Task.Delay(TimeSpan.FromSeconds(1), Cancel);
        }
    }

    // a client of the node at 127.0.0.1 that checks the node against the authority and presents presented, or no certificate when it is null
    private static HttpClient Client(X509Certificate2 authority, X509Certificate2? presented)
    {
        var handler = new SocketsHttpHandler { UseProxy = false };
        if (presented is not null) handler.SslOptions.ClientCertificates = [presented];
        handler.SslOptions.RemoteCertificateValidationCallback = (_, certificate, _, _) =>
        {
            if (certificate is null) return false;
            using var chain = new X509Chain();
            chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
            chain.ChainPolicy.CustomTrustStore.Add(authority);
            chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
            return chain.Build(new X509Certificate2(certificate));
        };
        return new HttpClient(handler) { BaseAddress = new Uri($"https://127.0.0.1:{HostVaultNodeSettings.ApiPort}/") };
    }

    // an authority and the node's certificate for 127.0.0.1, as the zone's authority and the node's certificate of the kind vault stand in here
    private static (X509Certificate2 Authority, string NodePem, string KeyPem) Certificates()
    {
        using var authorityKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var authorityRequest = new CertificateRequest("CN=test vault authority", authorityKey, HashAlgorithmName.SHA256);
        authorityRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        authorityRequest.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign, true));
        var authority = authorityRequest.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddDays(1));

        using var nodeKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var nodeRequest = new CertificateRequest("CN=node-1", nodeKey, HashAlgorithmName.SHA256);
        var names = new SubjectAlternativeNameBuilder();
        names.AddIpAddress(IPAddress.Loopback);
        names.AddUri(new Uri(DbDataKit.Trust.SuiteName.Of(DbDataKit.Trust.LocalSuiteIssuer.TestDomain, DbDataKit.Trust.SuiteKinds.Vault, "test", "node-1").ToString()));
        nodeRequest.CertificateExtensions.Add(names.Build());
        nodeRequest.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1"), new Oid("1.3.6.1.5.5.7.3.2")], false));
        using var node = nodeRequest.Create(authority, DateTimeOffset.UtcNow.AddMinutes(-5), authority.NotAfter.AddHours(-1), RandomNumberGenerator.GetBytes(8));
        return (authority, node.ExportCertificatePem(), nodeKey.ExportPkcs8PrivateKeyPem());
    }

    // what the set-up wrote, so a failed step names itself in the assertion
    private sealed class Said : Microsoft.Extensions.Logging.ILogger
    {
        private readonly List<string> lines = [];

        public string Text => string.Join("\n", lines);

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => true;

        public void Log<TState>(Microsoft.Extensions.Logging.LogLevel logLevel, Microsoft.Extensions.Logging.EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => lines.Add(formatter(state, exception) + (exception is null ? "" : " | " + exception));
    }

    private sealed class Given(VaultNodeSecrets secrets) : IVaultNodeSecrets
    {
        public Task<(VaultNodeSecrets? Secrets, string? Missing)> ForAsync(HostVaultNodeSettings node, CancellationToken cancel) =>
            Task.FromResult<(VaultNodeSecrets?, string?)>((secrets with { SealKey = [.. secrets.SealKey] }, null));
    }
}
