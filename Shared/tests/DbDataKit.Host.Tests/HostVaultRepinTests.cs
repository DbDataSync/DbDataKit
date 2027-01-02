using System.Net;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using DbDataKit.Trust;
using Microsoft.Extensions.Logging;

namespace DbDataKit.Host.Tests;

/// <summary>
/// The host of a zone's first node rewrites the cluster's own roles when they name a replaced issuing key: a root token from the recovery key makes
/// one short token that may only read and write those two roles and is revoked at once; that token writes only when a role names another key, and
/// is revoked whether the write worked or not, a failed revocation logged as an error without hiding the write's own error. The zone's reconciler
/// asks for it only with a certificate of the listed key that the policy does not revoke, once per key list until a sign-in succeeds. Against a
/// node that answers as OpenBao does; the Docker tests <see cref="VaultServiceSignInDockerTests"/> and <see cref="HostVaultClusterDockerTests"/> do
/// the same on real nodes, a standby among them.
/// </summary>
public sealed class HostVaultRepinTests : IDisposable
{
    private const string Zone = "work";

    private readonly string root = Directory.CreateTempSubdirectory("hvp-").FullName;
    private readonly LocalSuiteIssuer suite = new();

    public void Dispose()
    {
        suite.Dispose();
        Directory.Delete(root, recursive: true);
    }

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static readonly HostVaultNodeSettings First = new("openbao@sha256:" + new string('0', 64), Zone, "n1.example.com", "n1.example.com", []) { First = true };

    private string Listed => suite.Authority.Issuing.ExportCertificatePem() + "\n";

    private HostVaultSecrets Secrets(bool recovery = true)
    {
        var keys = Path.Combine(root, "keys");
        var master = new HostMasterKey(keys);
        master.Ensure();
        var secrets = new HostVaultSecrets(keys, master);
        if (recovery) secrets.StoreRecovery(Zone, RandomNumberGenerator.GetBytes(32), configured: true, reported: true);
        // the node's own certificate, whose name gives the trust domain the roles are written in
        using var held = suite.Peer(suite.Name(SuiteKinds.Vault, Zone, First.Node), First.Node);
        secrets.StoreCertificate(held.Certificate.ExportCertificatePem() + "\n" + held.Issuing.ExportCertificatePem() + "\n", held.KeyPem(), suite.RootPem);
        return secrets;
    }

    [Fact]
    public async Task Roles_that_name_a_replaced_key_are_rewritten_with_a_short_token_and_both_tokens_are_revoked()
    {
        if (OperatingSystem.IsWindows()) Assert.Skip("the host service runs on Linux");
        using var old = new LocalSuiteIssuer();
        var node = new Node { Roles = { [TrustZoneVault.NodesRole] = old.Authority.Issuing.ExportCertificatePem(), [TrustZoneVault.ReconcilerRole] = old.Authority.Issuing.ExportCertificatePem() } };
        var said = new Said();
        var setUp = new HostVaultSetUp(Secrets(), _ => node.Client(), (_, _, _) => Task.CompletedTask, (_, _) => Task.FromResult(new SealState(true)), log: said);

        Assert.True(await setUp.RepinClusterRolesAsync(First, Listed, Cancel));

        // the root token made the short token, with the repin policy alone, and was revoked before any role was read; the short token wrote both roles
        Assert.Equal([Node.Root, Node.Child], node.Revoked);
        Assert.Equal(new JsonArray(HostVaultSetUp.RepinPolicyName).ToJsonString(), node.Made!["policies"]!.ToJsonString());
        Assert.Equal((HostVaultSetUp.RepinTtl, HostVaultSetUp.RepinTtl, false), ((string?)node.Made["ttl"], (string?)node.Made["explicit_max_ttl"], (bool?)node.Made["renewable"]));
        Assert.Equal(Listed, node.Roles[TrustZoneVault.NodesRole]);
        Assert.Equal(Listed, node.Roles[TrustZoneVault.ReconcilerRole]);
        Assert.Contains("to rewrite the cluster's own roles", said.Text);
        Assert.DoesNotContain("to finish setting the cluster up", said.Text);
        Assert.Contains("The host rewrote the roles dbdatakit-nodes and dbdatakit-reconciler", said.Text);
    }

    [Fact]
    public async Task Roles_that_already_take_the_listed_key_are_not_written_and_the_refusal_is_logged_as_having_another_cause()
    {
        if (OperatingSystem.IsWindows()) Assert.Skip("the host service runs on Linux");
        var node = new Node { Roles = { [TrustZoneVault.NodesRole] = Listed, [TrustZoneVault.ReconcilerRole] = Listed.ReplaceLineEndings("\r\n") } };
        var said = new Said();
        var setUp = new HostVaultSetUp(Secrets(), _ => node.Client(), (_, _, _) => Task.CompletedTask, (_, _) => Task.FromResult(new SealState(true)), log: said);

        Assert.False(await setUp.RepinClusterRolesAsync(First, Listed, Cancel));
        Assert.Equal(0, node.Writes);
        Assert.Equal([Node.Root, Node.Child], node.Revoked);
        Assert.Contains(said.Lines, l => l.Level == LogLevel.Error && l.Text.Contains("the refusal has another cause"));

        // a host that keeps no recovery key calls no node
        Directory.Delete(Path.Combine(root, "keys"), recursive: true);
        var other = new HostVaultSetUp(Secrets(recovery: false), _ => throw new InvalidOperationException("no node is called without a recovery key"),
            (_, _, _) => Task.CompletedTask, (_, _) => Task.FromResult(new SealState(true)));
        Assert.False(await other.RepinClusterRolesAsync(First, Listed, Cancel));
    }

    [Fact]
    public async Task A_failed_write_still_revokes_the_token_and_a_failed_revocation_is_logged_as_an_error_without_hiding_the_write_s_error()
    {
        if (OperatingSystem.IsWindows()) Assert.Skip("the host service runs on Linux");
        using var old = new LocalSuiteIssuer();
        var node = new Node { FailWrite = true, Roles = { [TrustZoneVault.NodesRole] = old.Authority.Issuing.ExportCertificatePem() } };
        var said = new Said();
        var setUp = new HostVaultSetUp(Secrets(), _ => node.Client(), (_, _, _) => Task.CompletedTask, (_, _) => Task.FromResult(new SealState(true)), log: said);

        var failed = await Assert.ThrowsAsync<OpenBaoCallException>(() => setUp.RepinClusterRolesAsync(First, Listed, Cancel));
        Assert.Equal(500, failed.Status);
        Assert.Equal([Node.Root, Node.Child], node.Revoked);

        // the node refuses the revocation as well: the write's error is the one thrown, and each token left valid is an error in the log
        node.Revoked.Clear();
        node.FailRevoke = true;
        failed = await Assert.ThrowsAsync<OpenBaoCallException>(() => setUp.RepinClusterRolesAsync(First, Listed, Cancel));
        Assert.Contains("certs/dbdatakit-nodes answered 500", failed.Message);
        var errors = said.Lines.Where(l => l.Level == LogLevel.Error).Select(l => l.Text).ToList();
        Assert.Contains(errors, e => e.Contains("could not revoke the root token it made from the recovery key, which stays valid with no time limit"));
        Assert.Contains(errors, e => e.Contains("could not revoke the token it rewrote the cluster's own roles with"));
    }

    [Fact]
    public async Task The_reconciler_asks_for_a_repin_only_with_a_listed_unrevoked_certificate_and_once_per_key_list_until_a_sign_in_succeeds()
    {
        if (OperatingSystem.IsWindows()) Assert.Skip("the host service runs on Linux");
        var secrets = Secrets();
        using (var credential = suite.Peer(SuiteName.Of(LocalSuiteIssuer.TestDomain, SuiteKinds.Reconciler, Zone, First.Node), First.Node))
            secrets.StoreCertificate(credential.Certificate.ExportCertificatePem() + "\n" + credential.Issuing.ExportCertificatePem() + "\n", credential.KeyPem(), suite.RootPem, SuiteKinds.Reconciler);
        string serial, name;
        using (var held = secrets.ReconcilerCredential()!) (serial, name) = (held.Certificate.SerialNumber, held.Name.ToString());
        var node = new Node { RefuseLogin = true };
        var revoked = new List<RevokedCertificate>();
        var asked = 0;
        var reconciler = new HostVaultReconciler(secrets, (_, _) => Task.FromResult(Part(revoked)), (_, _, _) => node.Client(), repin: (_, pem, _) =>
        {
            asked++;
            Assert.Equal(Listed, pem);
            return Task.FromResult(true);
        });

        // a revoked certificate is refused for that reason: no repin
        revoked.Add(new RevokedCertificate(serial, name, DateTimeOffset.UtcNow.AddDays(30)));
        Assert.Null(await reconciler.LookAsync(First, Cancel, now: true));
        Assert.Equal((0, 1), (asked, node.Logins));
        revoked.Clear();

        // a listed, unrevoked certificate refused at its role asks once, signs in again (refused again), and asks no more under the same key list
        Assert.Null(await reconciler.LookAsync(First, Cancel, now: true));
        Assert.Equal((1, 3), (asked, node.Logins));
        Assert.Null(await reconciler.LookAsync(First, Cancel, now: true));
        Assert.Equal((1, 4), (asked, node.Logins));

        // a sign-in that succeeds (the pass fails later, at the node's first write) lets the next refusal ask again
        node.RefuseLogin = false;
        Assert.Null(await reconciler.LookAsync(First, Cancel, now: true));
        node.RefuseLogin = true;
        Assert.Null(await reconciler.LookAsync(First, Cancel, now: true));
        Assert.Equal(2, asked);

        // after `replace-keys` the certificate is made with a replaced key: it is renewed, and a refusal asks for no repin
        suite.ReplaceKeys();
        Assert.Null(await reconciler.LookAsync(First, Cancel, now: true));
        Assert.True(reconciler.Replaced);
        Assert.Equal(2, asked);
    }

    private long sequence;

    // the zone's part of a policy as the signer signs it for the zone's reconciler, with the suite's current key list
    private PublishedPolicy Part(IReadOnlyList<RevokedCertificate> revoked)
    {
        const string text = "schema: trust-policy/1\nrules:\n  - caller: runner/eu\n    read_secrets: [connections/erp/*]\n";
        var part = PolicyParts.For($"{SuiteKinds.Reconciler}/{Zone}", TrustPolicy.Read(text, TrustPolicy.FileName), [.. revoked], [], []);
        var signed = PublishedPolicy.Sign(suite.Authority, ++sequence, DateTimeOffset.UtcNow, part.Policy, part.Revoked, [], part.Certificates, part.Proxies, $"{SuiteKinds.Reconciler}/{Zone}");
        return PublishedPolicy.Verify(signed, suite.Authority.Root, "the test", DateTimeOffset.UtcNow);
    }

    // a node that answers the calls of a re-pin and of a reconciler's sign-in as OpenBao does, and records the tokens revoked
    private sealed class Node : HttpMessageHandler
    {
        public const string Root = "s.root-of-the-test";
        public const string Child = "s.child-of-the-test";
        private const string Otp = "otp-of-the-test-xx";

        public Dictionary<string, string> Roles { get; } = [];

        public List<string> Revoked { get; } = [];

        public JsonObject? Made { get; private set; }

        public int Writes { get; private set; }

        public int Logins { get; private set; }

        public bool FailWrite { get; set; }

        public bool FailRevoke { get; set; }

        public bool RefuseLogin { get; set; }

        public HttpClient Client() => new(this, disposeHandler: false) { BaseAddress = new Uri(First.ApiAddress + "/") };

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            var token = request.Headers.TryGetValues("X-Vault-Token", out var values) ? values.Single() : null;
            var body = request.Content is null ? null : JsonNode.Parse(await request.Content.ReadAsStringAsync(cancellationToken)) as JsonObject;
            const string certs = $"/v1/auth/{TrustZoneVault.CertificateMount}/certs/";
            switch (path)
            {
                case "/v1/sys/generate-root/attempt":
                    return Answer(HttpStatusCode.OK, new JsonObject { ["otp"] = Otp, ["nonce"] = "nonce-1" });
                case "/v1/sys/generate-root/update":
                    var encoded = System.Text.Encoding.UTF8.GetBytes(Root).Zip(System.Text.Encoding.UTF8.GetBytes(Otp), (a, b) => (byte)(a ^ b)).ToArray();
                    return Answer(HttpStatusCode.OK, new JsonObject { ["encoded_token"] = Convert.ToBase64String(encoded).TrimEnd('=') });
                case $"/v1/sys/policies/acl/{HostVaultSetUp.RepinPolicyName}":
                    Assert.Equal(Root, token);
                    Assert.Equal(HostVaultSetUp.RepinPolicy, (string?)body!["policy"]);
                    return Answer(HttpStatusCode.NoContent, null);
                case "/v1/auth/token/create-orphan":
                    Assert.Equal(Root, token);
                    Made = body;
                    return Answer(HttpStatusCode.OK, new JsonObject { ["auth"] = new JsonObject { ["client_token"] = Child } });
                case "/v1/auth/token/revoke-self":
                    if (FailRevoke) return Answer(HttpStatusCode.InternalServerError, new JsonObject { ["errors"] = new JsonArray("storage is unavailable") });
                    Revoked.Add(token!);
                    return Answer(HttpStatusCode.NoContent, null);
                case $"/v1/auth/{TrustZoneVault.CertificateMount}/login":
                    Logins++;
                    return RefuseLogin ? Answer(HttpStatusCode.Forbidden, new JsonObject { ["errors"] = new JsonArray("permission denied") })
                        : Answer(HttpStatusCode.OK, new JsonObject { ["auth"] = new JsonObject { ["client_token"] = "s.reconciler" } });
            }
            if (path.StartsWith(certs, StringComparison.Ordinal))
            {
                // only the short token reads and writes the roles, and only after the root token is revoked
                if (token != Child || !Revoked.Contains(Root) && !FailRevoke) return Answer(HttpStatusCode.Forbidden, new JsonObject { ["errors"] = new JsonArray("permission denied") });
                var role = path[certs.Length..];
                if (request.Method == HttpMethod.Get)
                    return Roles.TryGetValue(role, out var held) ? Answer(HttpStatusCode.OK, new JsonObject { ["data"] = new JsonObject { ["certificate"] = held } })
                        : Answer(HttpStatusCode.NotFound, new JsonObject { ["errors"] = new JsonArray() });
                Writes++;
                if (FailWrite) return Answer(HttpStatusCode.InternalServerError, new JsonObject { ["errors"] = new JsonArray("storage is unavailable") });
                Roles[role] = (string)body!["certificate"]!;
                return Answer(HttpStatusCode.NoContent, null);
            }
            return Answer(HttpStatusCode.InternalServerError, new JsonObject { ["errors"] = new JsonArray($"the test's node answers no {request.Method} {path}") });
        }

        private static HttpResponseMessage Answer(HttpStatusCode status, JsonObject? json) =>
            new(status) { Content = new StringContent(json?.ToJsonString() ?? "", System.Text.Encoding.UTF8, "application/json") };
    }

    // what the host logged, with each line's level
    private sealed class Said : ILogger
    {
        public List<(LogLevel Level, string Text)> Lines { get; } = [];

        public string Text => string.Join("\n", Lines.Select(l => l.Text));

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Lines.Add((logLevel, formatter(state, exception)));
    }
}
