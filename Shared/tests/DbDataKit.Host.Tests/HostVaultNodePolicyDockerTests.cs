using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json.Nodes;
using DbDataKit.Hosting.Startup;
using DbDataKit.Sandbox;

namespace DbDataKit.Host.Tests;

/// <summary>
/// The policy a node of a zone signs in with (<see cref="HostVaultSetUp.NodesPolicy"/>), on a three-node cluster from the release's image, each node
/// started by its own host and the cluster set up by the host of the first: the other two join with no sign-in, and a node's sign-in reads the
/// cluster's health, takes a snapshot and ends itself, and is refused every secret, every rule and every other change of the cluster; a reconciler's certificate of the zone, and no node's, writes the
/// cluster's rules and certificate roles and nothing else. The secret it is
/// refused is written with a root token the test makes from the recovery key, as a person would. Skips where no Docker engine answers, and fails
/// there with <c>DBDATAKIT_TEST_REQUIRE_DOCKER=true</c>.
/// </summary>
public sealed class HostVaultNodePolicyDockerTests(ServiceHostDockerTests.Engine engine) : IClassFixture<ServiceHostDockerTests.Engine>, IAsyncLifetime
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private readonly string root = Directory.CreateTempSubdirectory("host-vault-policy-").FullName;
    private readonly string run = Guid.NewGuid().ToString("N")[..8];
    private readonly List<string> prefixes = [];
    private readonly Dictionary<string, string> addresses = [];
    private string Network => $"dbdatakit-test-{run}";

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
            foreach (var prefix in prefixes)
            {
                foreach (var id in await docker.ListAsync($"{ServiceContainerSpec.HostLabel}={prefix}", timeout.Token)) await docker.RemoveAsync(id, timeout.Token);
                await docker.RemoveVolumeAsync($"{prefix}-{VaultNodeContainerSpec.Service}", timeout.Token);
            }
            await docker.RemoveNetworkAsync(Network, timeout.Token);
        }
        Directory.Delete(root, recursive: true);
    }

    [Fact(Timeout = HostTestTimeouts.Docker)]
    public async Task A_node_s_sign_in_reads_the_cluster_s_health_takes_a_snapshot_and_ends_itself_and_is_refused_secrets_and_rules()
    {
        engine.Need();
        using var authority = Authority();
        var seal = RandomNumberGenerator.GetBytes(32);
        string[] machines = ["p1.test", "p2.test", "p3.test"];
        var hosts = machines.Select((m, i) => Host("work", m, [.. machines.Where(o => o != m)], first: i == 0, seal, authority)).ToList();
        foreach (var host in hosts)
        {
            Assert.NotNull(await host.Node.EnsureAsync(Cancel));
            await ResolveAsync(host);
        }
        await WaitAsync(async () => await HealthAsync(hosts[0], authority) == HttpStatusCode.NotImplemented, "the first node to listen, not initialised");

        // the set-up writes the narrow policy and the role with the root token, then revokes it
        Assert.True(await hosts[0].SetUp.EnsureAsync(hosts[0].Placed, Cancel), hosts[0].Said.Text);

        // a person's root token from the recovery key: a secret to be refused, and the cluster's voters, which the joins made
        var rootToken = await RootAsync(hosts[0], authority);
        using (var http = Client(hosts[0], authority, token: rootToken))
        {
            (await http.PostAsJsonAsync("v1/sys/mounts/secret", new { type = "kv", options = new { version = "2" } }, Cancel)).EnsureSuccessStatusCode();
            (await http.PostAsJsonAsync("v1/secret/data/db/orders", new { data = new { password = "kept" } }, Cancel)).EnsureSuccessStatusCode();
            await WaitAsync(async () => await VotersAsync(http) == 3, "the other two nodes to join with no sign-in, three voters");
            var policy = (await http.GetFromJsonAsync<JsonObject>($"v1/sys/policies/acl/{DbDataKit.Trust.TrustZoneVault.NodesRole}", Cancel))!;
            Assert.Equal(HostVaultSetUp.NodesPolicy, (string?)policy["data"]!["policy"]);
            (await http.PostAsync("v1/auth/token/revoke-self", null, Cancel)).EnsureSuccessStatusCode();
        }

        // each node's certificate signs in at its own node, with the nodes' policy alone
        var snapshots = 0;
        foreach (var host in hosts)
        {
            var (token, policies) = (await SignInAsync(host, authority, host.CertificatePem, host.KeyPem, DbDataKit.Trust.TrustZoneVault.NodesRole))!.Value;
            Assert.Equal([DbDataKit.Trust.TrustZoneVault.NodesRole], policies);
            using var http = Client(host, authority, token: token);

            // what the host does as its node: the autopilot's state, the day's snapshot, and the end of its sign-in
            using (var state = await http.GetAsync("v1/sys/storage/raft/autopilot/state", Cancel))
                Assert.True(state.IsSuccessStatusCode, await state.Content.ReadAsStringAsync(Cancel));
            // a standby sends a snapshot's caller to the active node, by its machine's name, which only the nodes' network resolves here
            if (await HealthAsync(host, authority) == HttpStatusCode.OK)
            {
                using var snapshot = await http.GetAsync("v1/sys/storage/raft/snapshot", Cancel);
                Assert.True(snapshot.IsSuccessStatusCode, $"{(int)snapshot.StatusCode}");
                Assert.NotEmpty(await snapshot.Content.ReadAsByteArrayAsync(Cancel));
                snapshots++;
                // restoring one would replace every secret of the zone
                await RefusedAsync(http, HttpMethod.Post, "v1/sys/storage/raft/snapshot-force", new JsonObject());
            }

            // what a machine holding a node's certificate may not do: read or write a secret, change a rule, a sign-in, a mount or the cluster
            await RefusedAsync(http, HttpMethod.Get, "v1/secret/data/db/orders", null);
            await RefusedAsync(http, HttpMethod.Post, "v1/secret/data/db/orders", new JsonObject { ["data"] = new JsonObject { ["password"] = "taken" } });
            await RefusedAsync(http, HttpMethod.Put, $"v1/sys/policies/acl/{DbDataKit.Trust.TrustZoneVault.NodesRole}", new JsonObject { ["policy"] = """path "*" { capabilities = ["sudo"] }""" });
            await RefusedAsync(http, HttpMethod.Put, "v1/sys/policies/acl/other", new JsonObject { ["policy"] = """path "*" { capabilities = ["read"] }""" });
            await RefusedAsync(http, HttpMethod.Post, $"v1/auth/{DbDataKit.Trust.TrustZoneVault.CertificateMount}/certs/{DbDataKit.Trust.TrustZoneVault.NodesRole}",
                new JsonObject { ["token_policies"] = "root" });
            await RefusedAsync(http, HttpMethod.Post, "v1/sys/mounts/other", new JsonObject { ["type"] = "kv" });
            await RefusedAsync(http, HttpMethod.Post, "v1/sys/storage/raft/remove-peer", new JsonObject { ["server_id"] = "p2.test" });
            await RefusedAsync(http, HttpMethod.Post, "v1/auth/token/create", new JsonObject());
            await RefusedAsync(http, HttpMethod.Get, "v1/sys/storage/raft/configuration", null);
            await RefusedAsync(http, HttpMethod.Get, "v1/cubbyhole/kept", null);

            (await http.PostAsync("v1/auth/token/revoke-self", null, Cancel)).EnsureSuccessStatusCode();
            using var after = await http.GetAsync("v1/sys/storage/raft/autopilot/state", Cancel);
            Assert.Equal(HttpStatusCode.Forbidden, after.StatusCode);
        }

        Assert.Equal(1, snapshots);

        // a node's certificate is refused the reconciler's role; a reconciler's certificate of the zone writes rules and certificate roles, and nothing else
        var vault = DbDataKit.Trust.TrustZoneVault.CertificateMount;
        var reconcilerRole = DbDataKit.Trust.TrustZoneVault.ReconcilerRole;
        Assert.Null(await SignInAsync(hosts[1], authority, hosts[1].CertificatePem, hosts[1].KeyPem, reconcilerRole, wait: false));
        var (reconcilerPem, reconcilerKey) = Certificate(authority, "p1.test", $"{DbDataKit.Trust.SuiteName.Scheme}:{DbDataKit.Trust.TrustZoneVault.ReconcilerKind}:work:p1.test");
        var (otherZonePem, otherZoneKey) = Certificate(authority, "p1.test", $"{DbDataKit.Trust.SuiteName.Scheme}:{DbDataKit.Trust.TrustZoneVault.ReconcilerKind}:edge:p1.test");
        Assert.Null(await SignInAsync(hosts[0], authority, otherZonePem, otherZoneKey, reconcilerRole, wait: false));
        Assert.Null(await SignInAsync(hosts[0], authority, reconcilerPem, reconcilerKey, DbDataKit.Trust.TrustZoneVault.NodesRole, wait: false));
        var (reconcilerToken, reconcilerPolicies) = (await SignInAsync(hosts[0], authority, reconcilerPem, reconcilerKey, reconcilerRole))!.Value;
        Assert.Equal([reconcilerRole], reconcilerPolicies);
        using (var http = Client(hosts[0], authority, token: reconcilerToken))
        {
            (await http.PutAsJsonAsync("v1/sys/policies/acl/runner-eu", new { policy = """path "secret/data/db/*" { capabilities = ["read"] }""" }, Cancel)).EnsureSuccessStatusCode();
            (await http.PostAsJsonAsync($"v1/auth/{vault}/certs/runner-eu", new { certificate = authority.ExportCertificatePem(), allowed_uri_sans = "dbdatakit:runner:eu:*", token_policies = "runner-eu" }, Cancel))
                .EnsureSuccessStatusCode();
            using (var listed = new HttpRequestMessage(new HttpMethod("LIST"), "v1/sys/policies/acl"))
            using (var answer = await http.SendAsync(listed, Cancel))
                Assert.Contains("runner-eu", await answer.Content.ReadAsStringAsync(Cancel));
            using (var listed = new HttpRequestMessage(new HttpMethod("LIST"), $"v1/auth/{vault}/certs"))
            using (var answer = await http.SendAsync(listed, Cancel))
                Assert.Contains("runner-eu", await answer.Content.ReadAsStringAsync(Cancel));
            (await http.DeleteAsync($"v1/auth/{vault}/certs/runner-eu", Cancel)).EnsureSuccessStatusCode();
            (await http.DeleteAsync("v1/sys/policies/acl/runner-eu", Cancel)).EnsureSuccessStatusCode();

            await RefusedAsync(http, HttpMethod.Get, "v1/secret/data/db/orders", null);
            await RefusedAsync(http, HttpMethod.Post, "v1/secret/data/db/orders", new JsonObject { ["data"] = new JsonObject { ["password"] = "taken" } });
            await RefusedAsync(http, HttpMethod.Post, "v1/sys/mounts/other", new JsonObject { ["type"] = "kv" });
            await RefusedAsync(http, HttpMethod.Post, "v1/sys/auth/other", new JsonObject { ["type"] = "userpass" });
            await RefusedAsync(http, HttpMethod.Post, "v1/auth/token/create", new JsonObject());
            await RefusedAsync(http, HttpMethod.Get, "v1/sys/storage/raft/snapshot", null);
            (await http.PostAsync("v1/auth/token/revoke-self", null, Cancel)).EnsureSuccessStatusCode();
        }

        // the secret is as the root token wrote it
        var again = await RootAsync(hosts[0], authority);
        using (var http = Client(hosts[0], authority, token: again))
        {
            var read = (await http.GetFromJsonAsync<JsonObject>("v1/secret/data/db/orders", Cancel))!;
            Assert.Equal("kept", (string?)read["data"]!["data"]!["password"]);
            (await http.PostAsync("v1/auth/token/revoke-self", null, Cancel)).EnsureSuccessStatusCode();
        }
    }

    private static async Task RefusedAsync(HttpClient http, HttpMethod method, string path, JsonObject? body)
    {
        using var request = new HttpRequestMessage(method, path) { Content = body is null ? null : JsonContent.Create(body) };
        using var response = await http.SendAsync(request, Cancel);
        Assert.True(response.StatusCode == HttpStatusCode.Forbidden, $"{method} {path} answered {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(Cancel)}");
    }

    private sealed record NodeHost(HostVaultNodeSettings Placed, HostVaultNode Node, HostVaultSecrets Secrets, HostVaultSetUp SetUp, Said Said, string Prefix,
        string CertificatePem, string KeyPem);

    // a machine's host: its own key folder with the node's certificate and the seal key, the node the policy would place, and the set-up
    private NodeHost Host(string zone, string machine, string[] peers, bool first, byte[] seal, X509Certificate2 authority)
    {
        var prefix = $"dbdatakit-test-{run}-{machine.Split('.')[0]}";
        prefixes.Add(prefix);
        var (nodePem, keyPem) = Certificate(authority, machine, DbDataKit.Trust.SuiteName.Of(DbDataKit.Trust.SuiteKinds.Vault, zone, machine).ToString());
        var settings = new HostSettings(DockerApi.DockerSocket, Path.Combine(root, machine), [new HostedService(SuiteServices.Runner, "unused@sha256:" + new string('0', 64), [])])
        {
            Prefix = prefix,
            VaultImage = HostVaultNodeDockerTests.PinnedImage(),
        };
        var placed = new HostVaultNodeSettings(HostVaultNodeDockerTests.PinnedImage(), zone, machine, machine, peers) { First = first };
        var keys = Path.Combine(root, machine, "keys");
        var master = new HostMasterKey(keys);
        master.Ensure();
        var secrets = new HostVaultSecrets(keys, master);
        secrets.StoreCertificate(nodePem, keyPem, authority.ExportCertificatePem());
        secrets.StoreSealKey(zone, seal);
        var node = new HostVaultNode(settings, new Networked(new DockerServiceContainers(engine.Docker!), engine.Docker!, Network), secrets, () => (placed, null));
        var said = new Said();
        var host = new NodeHost(placed, node, secrets, null!, said, prefix, nodePem, keyPem);
        return host with { SetUp = new HostVaultSetUp(secrets, _ => Client(host, authority), (_, _) => Task.CompletedTask, log: said) };
    }

    // the node's address in the test's network, which the test reaches from the engine's machine
    private async Task ResolveAsync(NodeHost host)
    {
        var inspected = await engine.Docker!.InspectAsync($"{host.Prefix}-{VaultNodeContainerSpec.Service}", Cancel);
        addresses[host.Prefix] = (string)inspected["NetworkSettings"]!["Networks"]![Network]!["IPAddress"]!;
    }

    private HttpClient Client(NodeHost host, X509Certificate2 authority, X509Certificate2? presented = null, string? token = null)
    {
        // the nodes' addresses are the engine's own network, which a proxy the machine names cannot reach
        var handler = new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false };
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
        var http = new HttpClient(handler) { BaseAddress = new Uri($"https://{addresses[host.Prefix]}:{HostVaultNodeSettings.ApiPort}/"), Timeout = TimeSpan.FromSeconds(30) };
        if (token is not null) http.DefaultRequestHeaders.Add("X-Vault-Token", token);
        return http;
    }

    // a certificate sign-in at the role, as a host makes it; with wait, waits while a node that just joined cannot take it yet; null when refused
    private async Task<(string Token, string[] Policies)?> SignInAsync(NodeHost host, X509Certificate2 authority, string certificatePem, string keyPem, string role,
        bool wait = true)
    {
        using var withKey = X509Certificate2.CreateFromPem(certificatePem, keyPem);
        using var certificate = X509CertificateLoader.LoadPkcs12(withKey.Export(X509ContentType.Pkcs12), null);
        using var http = Client(host, authority, certificate);
        JsonObject? auth = null;
        async Task<bool> TryAsync()
        {
            using var login = await http.PostAsJsonAsync($"v1/auth/{DbDataKit.Trust.TrustZoneVault.CertificateMount}/login", new { name = role }, Cancel);
            auth = login.IsSuccessStatusCode ? JsonNode.Parse(await login.Content.ReadAsStringAsync(Cancel))!["auth"] as JsonObject : null;
            return auth is not null;
        }
        if (wait) await WaitAsync(TryAsync, $"a sign-in at {host.Placed.Node} with the role {role}");
        else if (!await TryAsync()) return null;
        return ((string)auth!["client_token"]!, [.. auth["policies"]!.AsArray().Select(p => (string)p!)]);
    }

    // a root token made from the recovery key the first node's host keeps, with OpenBao's one-time-password flow
    private async Task<string> RootAsync(NodeHost host, X509Certificate2 authority)
    {
        using var http = Client(host, authority);
        var recovery = host.Secrets.RecoveryKey(host.Placed.Zone)!;
        try
        {
            using var started = await http.PutAsJsonAsync("v1/sys/generate-root/attempt", new { }, Cancel);
            var attempt = JsonNode.Parse(await started.Content.ReadAsStringAsync(Cancel))!;
            Assert.True(started.IsSuccessStatusCode, attempt.ToJsonString());
            using var updated = await http.PutAsJsonAsync("v1/sys/generate-root/update", new { key = Convert.ToBase64String(recovery), nonce = (string)attempt["nonce"]! }, Cancel);
            var update = JsonNode.Parse(await updated.Content.ReadAsStringAsync(Cancel))!;
            Assert.True(updated.IsSuccessStatusCode, update.ToJsonString());
            return HostVaultSetUp.DecodeRoot((string)update["encoded_token"]!, (string)attempt["otp"]!);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(recovery);
        }
    }

    private async Task<HttpStatusCode?> HealthAsync(NodeHost host, X509Certificate2 authority)
    {
        using var http = Client(host, authority);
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

    private static async Task<int> VotersAsync(HttpClient http)
    {
        using var response = await http.GetAsync("v1/sys/storage/raft/configuration", Cancel);
        if (!response.IsSuccessStatusCode) return 0;
        var answer = JsonNode.Parse(await response.Content.ReadAsStringAsync(Cancel))!;
        return answer["data"]!["config"]!["servers"]!.AsArray().Count(s => (bool?)s!["voter"] == true);
    }

    // 90 seconds by the clock, however long each try takes: a try that waits out its client's timeout counts against the same limit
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

    private static X509Certificate2 Authority()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=test vault authority", key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign, true));
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddDays(1));
    }

    // a certificate of the suite: its machine's name, which the other nodes check when they join, and its suite name; it ends before its authority,
    // which a certificate sign-in requires
    private static (string Pem, string KeyPem) Certificate(X509Certificate2 authority, string machine, string suiteName)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest($"CN={machine}", key, HashAlgorithmName.SHA256);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName(machine);
        names.AddUri(new Uri(suiteName));
        request.CertificateExtensions.Add(names.Build());
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1"), new Oid("1.3.6.1.5.5.7.3.2")], false));
        using var node = request.Create(authority, DateTimeOffset.UtcNow.AddMinutes(-5), authority.NotAfter.AddHours(-1), RandomNumberGenerator.GetBytes(8));
        return (node.ExportCertificatePem(), key.ExportPkcs8PrivateKeyPem());
    }

    // the platform of the test's engine, with each vault node in the test's network under its machine's name in place of the machine's ports
    private sealed class Networked(DockerServiceContainers inner, DockerApi docker, string network) : IServiceContainers
    {
        public string Name => inner.Name;
        public Task<ServiceImage?> ImageAsync(string image, CancellationToken cancel) => inner.ImageAsync(image, cancel);
        public Task PullAsync(string image, CancellationToken cancel) => inner.PullAsync(image, cancel);
        public Task<IReadOnlyList<ServiceContainer>> ListAsync(string host, CancellationToken cancel) => inner.ListAsync(host, cancel);
        public Task<ServiceContainer?> FindAsync(string name, CancellationToken cancel) => inner.FindAsync(name, cancel);
        public Task<string> CreateAsync(ServiceContainerSpec spec, CancellationToken cancel) => inner.CreateAsync(spec, cancel);
        public Task StartAsync(string id, CancellationToken cancel) => inner.StartAsync(id, cancel);
        public Task StopAsync(string id, int seconds, CancellationToken cancel) => inner.StopAsync(id, seconds, cancel);
        public Task RemoveAsync(string id, CancellationToken cancel) => inner.RemoveAsync(id, cancel);
        public Task<(int ExitCode, string Stdout, string Stderr)> ExecAsync(string id, IReadOnlyList<string> command, CancellationToken cancel) => inner.ExecAsync(id, command, cancel);
        public Task<(int ExitCode, string Stdout, string Stderr)> ExecAsync(string id, IReadOnlyList<string> command, ReadOnlyMemory<byte> input, CancellationToken cancel) =>
            inner.ExecAsync(id, command, input, cancel);
        public Task<string> CreateAsync(StateContainerSpec spec, CancellationToken cancel) => inner.CreateAsync(spec, cancel);

        public async Task<string> CreateAsync(VaultNodeContainerSpec spec, CancellationToken cancel)
        {
            await docker.EnsureVolumeAsync(spec.Volume, new Dictionary<string, string> { [ServiceContainerSpec.HostLabel] = spec.Host }, cancel);
            var body = DockerServiceContainers.VaultBody(spec);
            body["HostConfig"]!["PortBindings"] = new JsonObject();
            body["HostConfig"]!["NetworkMode"] = network;
            body["NetworkingConfig"] = new JsonObject { ["EndpointsConfig"] = new JsonObject { [network] = new JsonObject { ["Aliases"] = new JsonArray(spec.Node.Address) } } };
            return await docker.CreateAsync(body, cancel, spec.Name);
        }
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
}
