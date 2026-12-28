using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json.Nodes;
using DbDataKit.Hosting.Startup;
using DbDataKit.Sandbox;
using DbDataKit.Secrets;
using DbDataKit.Secrets.Vault;
using DbDataKit.Trust;

namespace DbDataKit.Host.Tests;

/// <summary>
/// A service of the suite reads a secret from a zone's OpenBao node from the release's image, the way the Runner and the Gateway read one: it signs in
/// with its own suite certificate, which an issuing certificate under the suite's root issued, at a certificate role that trusts the suite's root and
/// nothing else, and reads what that role's policy grants. The node is started by its host and set up by it, with certificates of one suite authority.
/// Skips where no Docker engine answers, and fails there with <c>DBDATAKIT_TEST_REQUIRE_DOCKER=true</c>.
/// </summary>
public sealed class VaultServiceSignInDockerTests(ServiceHostDockerTests.Engine engine) : IClassFixture<ServiceHostDockerTests.Engine>, IAsyncLifetime
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private const string Zone = "main";
    private const string Machine = "v1.test";

    private readonly string root = Directory.CreateTempSubdirectory("vault-sign-in-").FullName;
    private readonly string run = Guid.NewGuid().ToString("N")[..8];
    private readonly LocalSuiteIssuer suite = new();
    private string Prefix => $"dbdatakit-test-{run}-v1";
    private string Network => $"dbdatakit-test-{run}";
    private string address = "";

    // bounded by its own time: a test's timeout does not cover the class's set-up, and the run's token is cancelled only when the run is
    public async ValueTask InitializeAsync()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Cancel);
        timeout.CancelAfter(TimeSpan.FromMinutes(1));
        if (engine.Docker is { } docker) await docker.EnsureNetworkAsync(Network, new Dictionary<string, string> { [ServiceContainerSpec.HostLabel] = Network }, timeout.Token);
    }

    public async ValueTask DisposeAsync()
    {
        if (engine.Docker is { } docker)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            foreach (var id in await docker.ListAsync($"{ServiceContainerSpec.HostLabel}={Prefix}", timeout.Token)) await docker.RemoveAsync(id, timeout.Token);
            await docker.RemoveVolumeAsync($"{Prefix}-{VaultNodeContainerSpec.Service}", timeout.Token);
            await docker.RemoveNetworkAsync(Network, timeout.Token);
        }
        suite.Dispose();
        Directory.Delete(root, recursive: true);
    }

    [Fact(Timeout = HostTestTimeouts.Docker)]
    public async Task A_service_signs_in_with_its_suite_certificate_and_issuing_certificate_at_a_role_that_trusts_only_the_root_and_reads_what_it_grants()
    {
        engine.Need();
        var (secrets, setUp) = await StartAsync();

        // what the zone's rules would say for the Runners of the group eu: read the logins of erp, no other secret
        var token = await RootAsync(secrets);
        using (var http = Client(token))
        {
            (await http.PostAsJsonAsync("v1/sys/mounts/secret", new { type = "kv", options = new { version = "2" } }, Cancel)).EnsureSuccessStatusCode();
            (await http.PostAsJsonAsync("v1/secret/data/connections/erp/login", new { data = new { user = "erp", password = "erp-pass" } }, Cancel)).EnsureSuccessStatusCode();
            (await http.PostAsJsonAsync("v1/secret/data/connections/crm/login", new { data = new { password = "crm-pass" } }, Cancel)).EnsureSuccessStatusCode();
            (await http.PutAsJsonAsync("v1/sys/policies/acl/runner-eu", new { policy = """path "secret/data/connections/erp/*" { capabilities = ["read"] }""" }, Cancel)).EnsureSuccessStatusCode();
            (await http.PostAsJsonAsync($"v1/auth/{TrustZoneVault.CertificateMount}/certs/runner-eu", new JsonObject
            {
                ["certificate"] = suite.RootPem,
                ["allowed_uri_sans"] = "dbdatakit:runner:eu:*",
                ["token_policies"] = "runner-eu",
                ["token_no_default_policy"] = true,
                ["token_ttl"] = "1h",
            }, Cancel)).EnsureSuccessStatusCode();
            (await http.PostAsync("v1/auth/token/revoke-self", null, Cancel)).EnsureSuccessStatusCode();
        }

        using var runner = suite.Peer(SuiteName.Of(SuiteKinds.Runner, "eu", "runner-1"));
        var (chain, vault) = Chain(runner);
        Assert.Equal("erp-pass", await ReadAsync(chain, "vault:work/connections/erp/login#password"));
        Assert.Equal("erp", await ReadAsync(chain, "vault:work/connections/erp/login#user"));
        var refused = await Assert.ThrowsAsync<VaultReadException>(() => ReadAsync(chain, "vault:work/connections/crm/login#password"));
        Assert.Contains("was refused reading 'connections/crm/login' (HTTP 403)", refused.Message);
        vault.Dispose();

        // a Runner of another group has no role that takes its certificate
        using var other = suite.Peer(SuiteName.Of(SuiteKinds.Runner, "us", "runner-9"));
        var (otherChain, otherVault) = Chain(other);
        var stranger = await Assert.ThrowsAsync<VaultReadException>(() => ReadAsync(otherChain, "vault:work/connections/erp/login#password"));
        Assert.Contains("was refused signing in with this service's suite certificate", stranger.Message);
        otherVault.Dispose();

        // the certificate alone, without the issuing certificate it was issued under, does not sign in at a role that trusts only the root
        using var alone = runner.WithKey();
        var handler = new SocketsHttpHandler { UseProxy = false };
        handler.SslOptions.ClientCertificates = [alone];
        handler.SslOptions.RemoteCertificateValidationCallback = (_, certificate, _, _) => SuiteServer(certificate);
        using var bare = new HttpClient(handler) { BaseAddress = new Uri($"https://{address}:{HostVaultNodeSettings.ApiPort}/") };
        using var login = await bare.PostAsJsonAsync($"v1/auth/{TrustZoneVault.CertificateMount}/login", new { }, Cancel);
        Assert.False(login.IsSuccessStatusCode, await login.Content.ReadAsStringAsync(Cancel));
        Assert.NotNull(setUp);
    }

    // the zone's one node, started and set up by its host with a node certificate of the test's suite authority
    private async Task<(HostVaultSecrets Secrets, HostVaultSetUp SetUp)> StartAsync()
    {
        using var nodeCredential = suite.Peer(SuiteName.Of(SuiteKinds.Vault, Zone, Machine), Machine);
        var settings = new HostSettings(DockerApi.DockerSocket, Path.Combine(root, "host"), [new HostedService(SuiteServices.Runner, "unused@sha256:" + new string('0', 64), [])])
        {
            Prefix = Prefix,
            VaultImage = HostVaultNodeDockerTests.PinnedImage(),
        };
        var placed = new HostVaultNodeSettings(HostVaultNodeDockerTests.PinnedImage(), Zone, Machine, Machine, []) { First = true };
        var keys = Path.Combine(root, "host", "keys");
        var master = new HostMasterKey(keys);
        master.Ensure();
        var secrets = new HostVaultSecrets(keys, master);
        secrets.StoreCertificate(nodeCredential.Certificate.ExportCertificatePem() + "\n" + nodeCredential.Issuing.ExportCertificatePem() + "\n", nodeCredential.KeyPem(), suite.RootPem);
        secrets.StoreSealKey(Zone, RandomNumberGenerator.GetBytes(32));
        var node = new HostVaultNode(settings, new HostVaultNodePolicyDockerTests.Networked(new DockerServiceContainers(engine.Docker!), engine.Docker!, Network), secrets, () => (placed, null));
        Assert.NotNull(await node.EnsureAsync(Cancel));
        var inspected = await engine.Docker!.InspectAsync($"{Prefix}-{VaultNodeContainerSpec.Service}", Cancel);
        address = (string)inspected["NetworkSettings"]!["Networks"]![Network]!["IPAddress"]!;
        await WaitAsync(async () => await HealthAsync() == HttpStatusCode.NotImplemented, "the node to listen, not initialised");
        var setUp = new HostVaultSetUp(secrets, _ => Client(), (_, _) => Task.CompletedTask);
        Assert.True(await setUp.EnsureAsync(placed, Cancel));
        return (secrets, setUp);
    }

    // a service's chain over one vault connection of kind openbao to the node, with the service's trust as a joined service holds it
    private (SecretResolverChain Chain, VaultSecretProvider Vault) Chain(SuiteCredential service)
    {
        var folder = Path.Combine(root, "vaults-" + service.Name.Instance);
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "work.yaml"), $"""
            schema: connection/2
            kind: openbao
            name: work
            endpoint: https://{address}:{HostVaultNodeSettings.ApiPort}
            vault:
              zone: {Zone}
              cache: off
            sign_in:
              method: client_certificate
            """);
        var trust = VaultPeerTrust.Of(service, new SuitePeers(suite.Authority.Root, () => [suite.Authority.Issuing]));
        var vault = new VaultSecretProvider(new VaultConnectionFolder(folder), new VaultProviderOptions { Peer = trust });
        return (new SecretResolverChain([vault]), vault);
    }

    private static async Task<string> ReadAsync(SecretResolverChain chain, string reference)
    {
        using var value = await chain.ResolveAsync(SecretRef.Parse(reference), Cancel);
        return value.RevealString();
    }

    private async Task<string> RootAsync(HostVaultSecrets secrets)
    {
        using var http = Client();
        return await VaultRootToken.MakeAsync(http, secrets, Zone, Cancel);
    }

    private HttpClient Client(string? token = null)
    {
        var handler = new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false };
        handler.SslOptions.RemoteCertificateValidationCallback = (_, certificate, _, _) => SuiteServer(certificate);
        var http = new HttpClient(handler) { BaseAddress = new Uri($"https://{address}:{HostVaultNodeSettings.ApiPort}/"), Timeout = TimeSpan.FromSeconds(30) };
        if (token is not null) http.DefaultRequestHeaders.Add("X-Vault-Token", token);
        return http;
    }

    // the node's certificate chains to the test's suite root through its issuing certificate
    private bool SuiteServer(X509Certificate? certificate)
    {
        if (certificate is null) return false;
        using var chain = new X509Chain();
        chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        chain.ChainPolicy.CustomTrustStore.Add(suite.Authority.Root);
        chain.ChainPolicy.ExtraStore.Add(suite.Authority.Issuing);
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        return chain.Build(new X509Certificate2(certificate));
    }

    private async Task<HttpStatusCode?> HealthAsync()
    {
        using var http = Client();
        try
        {
            using var response = await http.GetAsync("v1/sys/health", Cancel);
            return response.StatusCode;
        }
        catch (HttpRequestException)
        {
            // retry: the node is not listening yet
            return null;
        }
    }

    private static async Task WaitAsync(Func<Task<bool>> done, string what)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (watch.Elapsed < TimeSpan.FromSeconds(90))
        {
            if (await done()) return;
            await Task.Delay(TimeSpan.FromSeconds(1), Cancel);
        }
        Assert.Fail($"waited {watch.Elapsed.TotalSeconds:0} seconds for {what}");
    }
}
