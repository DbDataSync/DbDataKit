using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace DbDataKit.Host;

/// <summary>
/// Sets a zone's OpenBao cluster up from the host of its first node, with no person: initialises it through the node's API (<c>sys/init</c>, one
/// recovery key), keeps the recovery key wrapped under the master key before anything else, mounts the key-value engine the zone's secrets are kept
/// in and turns on the certificate sign-in for the zone's nodes and for the zone's reconciler with the root token, revokes the root token, and tells the signer the cluster is set up. The root token stays in this process's memory only. A
/// host stopped half way finishes at its next look, making a new root token from the recovery key (<c>sys/generate-root</c>).
/// A cluster it finds initialised while it keeps no recovery key and the signer has no record that the zone's cluster was set up was initialised by
/// someone else: the host refuses it (<see cref="RefusalAsync"/>), and no host of the zone writes the zone's rules into it.
/// Design: docs/vaults.md#setting-up-the-cluster
/// </summary>
/// <param name="secrets">Where the host keeps the recovery key and the node's authority.</param>
/// <param name="client">A client of the node's API that takes only the node's own certificate and presents the node's certificate, as the node's
/// listener takes only a caller with a certificate under the suite's root.</param>
/// <param name="setUp">Tells the signer, through the console, that the zone's cluster is set up.</param>
/// <param name="recorded">Asks the signer, through the console, whether the zone's cluster was set up by the host of its first node.</param>
/// <param name="clock">The clock.</param>
/// <param name="log">Where the steps and failures are written; never a key or a token.</param>
public sealed class HostVaultSetUp(HostVaultSecrets secrets, Func<HostVaultNodeSettings, HttpClient> client, Func<string, CancellationToken, Task> setUp,
    Func<string, CancellationToken, Task<bool>> recorded, TimeProvider? clock = null, ILogger? log = null)
{
    /// <summary>
    /// The policy a node of the zone signs in with (<c>dbdatakit-nodes</c>): only the calls a host makes as its node, each path named, so a
    /// machine holding a node's certificate reads no secret and changes no rule of the cluster. The set-up itself runs with the root token, and a
    /// node joins the cluster through Raft's own challenge, which needs no sign-in. The sign-in carries no other policy, OpenBao's <c>default</c>
    /// included (<see cref="NodesRoleSettings"/>).
    /// Design: docs/vaults.md#what-a-node-may-do-when-it-signs-in
    /// </summary>
    public const string NodesPolicy = """
        # The policy of the zone's nodes, written by the host that set the cluster up. A host signs in as its node only for the calls below.

        # The host reads the cluster's health as Raft's autopilot sees it: which servers are healthy and how many voters may still fail.
        path "sys/storage/raft/autopilot/state" {
          capabilities = ["read"]
        }

        # The host takes the day's snapshot of the cluster into the folder its settings name. Restoring one (snapshot-force) is not granted.
        path "sys/storage/raft/snapshot" {
          capabilities = ["read"]
        }

        # The host ends its sign-in as soon as it is done, rather than at the end of its hour.
        path "auth/token/revoke-self" {
          capabilities = ["update"]
        }
        """;

    /// <summary>
    /// The policy of the sign-in that writes the cluster's rules (<c>dbdatakit-reconciler</c>): the ACL policies and the certificate roles of the
    /// certificate sign-in, and the sign-in's one revocation list, and nothing else, so it reads no secret, mounts nothing and changes no other sign-in. The role takes a certificate of
    /// its own kind, never a node's (<see cref="ReconcilerRoleSettings"/>).
    /// Design: docs/vaults.md#what-a-node-may-do-when-it-signs-in
    /// </summary>
    public const string ReconcilerPolicy = $$"""
        # The policy of the sign-in that writes the cluster's rules from the suite's signed policy, written by the host that set the cluster up.

        # The cluster's ACL policies: one per reading group and the nodes' own; listed to find the ones the signed policy no longer names.
        path "sys/policies/acl" {
          capabilities = ["list"]
        }
        path "sys/policies/acl/*" {
          capabilities = ["create", "read", "update", "delete", "list"]
        }

        # The certificate roles that map a suite certificate to those policies.
        path "auth/{{DbDataKit.Trust.TrustZoneVault.CertificateMount}}/certs" {
          capabilities = ["list"]
        }
        path "auth/{{DbDataKit.Trust.TrustZoneVault.CertificateMount}}/certs/*" {
          capabilities = ["create", "read", "update", "delete", "list"]
        }

        # The list of revoked suite certificates, which the certificate sign-in refuses at every role; written from the signed policy's list.
        path "auth/{{DbDataKit.Trust.TrustZoneVault.CertificateMount}}/crls/{{DbDataKit.Trust.TrustZoneVault.RevocationList}}" {
          capabilities = ["create", "update"]
        }

        # The sign-in ends as soon as the work is done, rather than at the end of its hour.
        path "auth/token/revoke-self" {
          capabilities = ["update"]
        }
        """;

    /// <summary>
    /// The settings of the role <c>dbdatakit-reconciler</c>: a certificate under the suite's root naming a reconciler of the zone, with
    /// <see cref="ReconcilerPolicy"/> alone, for <see cref="SignInTtl"/> at most.
    /// </summary>
    public static JsonObject ReconcilerRoleSettings(string authority, string zone) => new()
    {
        ["certificate"] = authority,
        ["allowed_uri_sans"] = DbDataKit.Trust.TrustZoneVault.ReconcilersOf(zone),
        ["token_policies"] = DbDataKit.Trust.TrustZoneVault.ReconcilerRole,
        ["token_no_default_policy"] = true,
        ["token_ttl"] = SignInTtl,
        ["token_max_ttl"] = SignInTtl,
    };

    /// <summary>
    /// The settings of the role <c>dbdatakit-nodes</c> beyond its certificate and names: the sign-in gets <see cref="NodesPolicy"/> alone, without
    /// OpenBao's <c>default</c> policy, for <see cref="SignInTtl"/> at most.
    /// </summary>
    public static JsonObject NodesRoleSettings(string authority, string zone) => new()
    {
        ["certificate"] = authority,
        ["allowed_uri_sans"] = DbDataKit.Trust.TrustZoneVault.NodesOf(zone),
        ["token_policies"] = DbDataKit.Trust.TrustZoneVault.NodesRole,
        ["token_no_default_policy"] = true,
        ["token_ttl"] = SignInTtl,
        ["token_max_ttl"] = SignInTtl,
    };

    /// <summary>How long a sign-in of a node lasts, at most.</summary>
    public const string SignInTtl = "1h";

    /// <summary>
    /// How long after a failed set-up the host tries again: a minute, since the first try comes as soon as the node is given its files, before its
    /// server answers, and the cluster stays unusable until the set-up finishes.
    /// </summary>
    public static readonly TimeSpan RetryAfter = TimeSpan.FromMinutes(1);

    /// <summary>How long the host waits for an initialised node to unseal itself and become active.</summary>
    public static readonly TimeSpan ActiveWait = TimeSpan.FromSeconds(60);

    private readonly TimeProvider clock = clock ?? TimeProvider.System;
    private readonly ILogger log = log ?? NullLogger.Instance;
    private DateTimeOffset failedAt = DateTimeOffset.MinValue;
    private bool otherLogged;
    // the zone whose cluster this host found initialised by someone else, why, and when it last looked
    private (string Zone, string Why, DateTimeOffset At)? foreign;

    /// <summary>
    /// A client of <paramref name="node"/>'s API at its address, which takes only a server presenting the certificate of that node of its zone, checked
    /// against the suite's root and the policy <paramref name="folder"/> holds; it presents <paramref name="presented"/>, the node's own certificate,
    /// when given, for the certificate sign-in, with <paramref name="intermediates"/>, the issuing certificate it was issued under
    /// (<see cref="HostVaultSecrets.ClientIntermediates"/>).
    /// </summary>
    public static HttpClient NodeClient(DbDataKit.Trust.SuiteTrustFolder folder, HostVaultNodeSettings node,
        System.Security.Cryptography.X509Certificates.X509Certificate2? presented = null,
        System.Security.Cryptography.X509Certificates.X509Certificate2Collection? intermediates = null)
    {
        var peers = folder.Peers() ?? throw new InvalidOperationException("The host holds no suite root, so it cannot check its vault node's certificate.");
        var handler = new SocketsHttpHandler();
        if (presented is not null) handler.SslOptions.ClientCertificateContext = DbDataKit.Trust.SuiteCredential.ClientContext(presented, intermediates);
        handler.SslOptions.RemoteCertificateValidationCallback = peers.ValidateServer(DbDataKit.Trust.SuiteExpectation.Exactly(
            DbDataKit.Trust.SuiteName.Of(DbDataKit.Trust.SuiteKinds.Vault, node.Zone, node.Node)));
        return new HttpClient(handler) { BaseAddress = new Uri(node.ApiAddress + "/"), Timeout = TimeSpan.FromSeconds(30) };
    }

    /// <summary>
    /// One look: sets the cluster of <paramref name="node"/>'s zone up when this host runs its first node and the set-up is not finished; true when it
    /// finished now. A failure is logged and tried again after <see cref="RetryAfter"/>.
    /// </summary>
    public async Task<bool> EnsureAsync(HostVaultNodeSettings node, CancellationToken cancel)
    {
        if (!node.First || secrets.Recovery(node.Zone) is { Configured: true, Reported: true }) return false;
        var now = clock.GetUtcNow();
        if (now - failedAt < RetryAfter) return false;
        if (foreign is { } found && found.Zone == node.Zone && now - found.At < RetryAfter) return false;
        try
        {
            var finished = await SetUpAsync(node, cancel);
            failedAt = DateTimeOffset.MinValue;
            return finished;
        }
        catch (Exception e) when (e is HttpRequestException or OpenBaoCallException or DbDataKit.Trust.SuiteTrustException or InvalidOperationException
            || (e is TaskCanceledException && !cancel.IsCancellationRequested))
        {
            // retry: the set-up goes on from where it stopped at a look after RetryAfter; the recovery key is kept before anything else
            failedAt = now;
            log.LogWarning(e, "The host could not set up the OpenBao cluster of the zone {Zone}: {Problem}", node.Zone, e.Message);
            return false;
        }
    }

    private async Task<bool> SetUpAsync(HostVaultNodeSettings node, CancellationToken cancel)
    {
        using var http = client(node);
        var kept = secrets.Recovery(node.Zone);
        if (kept is not { Configured: true })
        {
            var initialized = (bool?)(await SendAsync(http, HttpMethod.Get, "v1/sys/init", null, null, cancel))["initialized"] == true;
            string token;
            if (!initialized)
            {
                if (kept is not null) log.LogWarning("The OpenBao cluster of the zone {Zone} is not initialised although this host kept its recovery key: the node's volume is new, so the host initialises it again.", node.Zone);
                var answer = await SendAsync(http, HttpMethod.Put, "v1/sys/init", new JsonObject { ["recovery_shares"] = 1, ["recovery_threshold"] = 1 }, null, cancel);
                var recovery = Convert.FromBase64String((string?)answer["recovery_keys_base64"]?[0] ?? throw new OpenBaoCallException("sys/init answered no recovery key"));
                try { secrets.StoreRecovery(node.Zone, recovery); }
                finally { CryptographicOperations.ZeroMemory(recovery); }
                token = (string?)answer["root_token"] ?? throw new OpenBaoCallException("sys/init answered no root token");
                foreign = null;
                log.LogInformation("The host initialised the OpenBao cluster of the zone {Zone} and keeps its recovery key in its key folder.", node.Zone);
            }
            else if (kept is null)
            {
                if (await recorded(node.Zone, cancel))
                {
                    if (foreign is not null) log.LogInformation("The signer now records that the OpenBao cluster of the zone {Zone} was set up; this host uses it again.", node.Zone);
                    foreign = null;
                    if (!otherLogged) log.LogInformation("The OpenBao cluster of the zone {Zone} was set up by another host; this host does not set it up.", node.Zone);
                    otherLogged = true;
                    return false;
                }
                if (foreign is null || foreign.Value.Zone != node.Zone)
                    log.LogError("The OpenBao cluster of the zone {Zone} is initialised, and neither this host nor any other host of the zone reports keeping its recovery key: someone else initialised it. The host does not use the cluster, and no host of the zone writes the zone's rules into it. Remove the node's volume on each machine of the zone so that this host initialises the cluster again.", node.Zone);
                foreign = (node.Zone, ForeignWhy(node.Zone), clock.GetUtcNow());
                return false;
            }
            else token = await RootFromRecoveryAsync(http, node.Zone, cancel);
            await WaitActiveAsync(http, cancel);
            await ConfigureAsync(http, token, node.Zone, cancel);
            await SendAsync(http, HttpMethod.Post, "v1/auth/token/revoke-self", null, token, cancel);
            secrets.MarkRecovery(node.Zone, configured: true, reported: false);
            log.LogInformation("The host turned on the certificate sign-in of the zone {Zone}'s nodes and revoked the cluster's root token.", node.Zone);
        }
        await setUp(node.Zone, cancel);
        secrets.MarkRecovery(node.Zone, configured: true, reported: true);
        log.LogInformation("The signer knows the OpenBao cluster of the zone {Zone} is set up.", node.Zone);
        return true;
    }

    // what the host says of a cluster someone else initialised
    private static string ForeignWhy(string zone) =>
        $"the OpenBao cluster of the zone '{zone}' was initialised by someone other than the host of its first node: no host of the zone keeps its recovery key, and the signer has no record that it was set up; remove the node's volume on each machine of the zone so that the host initialises it again";

    /// <summary>
    /// Why the host does not use the cluster of <paramref name="node"/>'s zone, or null when it does: the cluster is used once the host of the zone's
    /// first node has set it up and the signer recorded it. This host knows it set the cluster up itself; any other host asks the signer through the
    /// console. A cluster this host found initialised by someone else is refused with <see cref="HostVaultRefusal.Error"/>.
    /// A question the console does not answer is a refusal too, so no rule is written while the host cannot tell.
    /// Design: docs/vaults.md#a-cluster-someone-else-initialised
    /// </summary>
    public async Task<HostVaultRefusal?> RefusalAsync(HostVaultNodeSettings node, CancellationToken cancel)
    {
        if (foreign is { } found && found.Zone == node.Zone) return new HostVaultRefusal(found.Why, Error: true);
        if (node.First && secrets.Recovery(node.Zone) is { Configured: true, Reported: true }) return null;
        try
        {
            return await recorded(node.Zone, cancel) ? null
                : new HostVaultRefusal($"the signer has no record that the host of the zone '{node.Zone}''s first node set its OpenBao cluster up, so the host does not use it yet", Error: false);
        }
        catch (DbDataKit.Trust.SuiteTrustException e)
        {
            // retry: asked again at the caller's next pass; until then the cluster is not used
            return new HostVaultRefusal($"the host could not ask whether the OpenBao cluster of the zone '{node.Zone}' is set up: {e.Message}", Error: false);
        }
    }

    // the key-value engine the zone's secrets are kept in; the certificate sign-in at its mount; the nodes' policy and role, which take a certificate
    // under the suite's root naming a node of the zone; the reconciler's policy and role, which take one naming a reconciler of the zone;
    // each call can be made again, so a set-up stopped half way finishes
    private async Task ConfigureAsync(HttpClient http, string token, string zone, CancellationToken cancel)
    {
        var engines = await SendAsync(http, HttpMethod.Get, "v1/sys/mounts", null, token, cancel);
        var kv = DbDataKit.Connections.VaultSpec.DefaultMount;
        if (engines[kv + "/"] is null && engines["data"]?[kv + "/"] is null)
            await SendAsync(http, HttpMethod.Post, $"v1/sys/mounts/{kv}", new JsonObject { ["type"] = "kv", ["options"] = new JsonObject { ["version"] = "2" } }, token, cancel);
        var mount = DbDataKit.Trust.TrustZoneVault.CertificateMount;
        var mounts = await SendAsync(http, HttpMethod.Get, "v1/sys/auth", null, token, cancel);
        if (mounts[mount + "/"] is null && mounts["data"]?[mount + "/"] is null)
            await SendAsync(http, HttpMethod.Post, $"v1/sys/auth/{mount}", new JsonObject { ["type"] = "cert" }, token, cancel);
        var role = DbDataKit.Trust.TrustZoneVault.NodesRole;
        await SendAsync(http, HttpMethod.Put, $"v1/sys/policies/acl/{role}", new JsonObject { ["policy"] = NodesPolicy }, token, cancel);
        var authority = secrets.AuthorityPem() ?? throw new OpenBaoCallException("the host keeps no authority of the zone's nodes");
        await SendAsync(http, HttpMethod.Post, $"v1/auth/{mount}/certs/{role}", NodesRoleSettings(authority, zone), token, cancel);
        var reconciler = DbDataKit.Trust.TrustZoneVault.ReconcilerRole;
        await SendAsync(http, HttpMethod.Put, $"v1/sys/policies/acl/{reconciler}", new JsonObject { ["policy"] = ReconcilerPolicy }, token, cancel);
        await SendAsync(http, HttpMethod.Post, $"v1/auth/{mount}/certs/{reconciler}", ReconcilerRoleSettings(authority, zone), token, cancel);
    }

    // a root token made from the recovery key with OpenBao's one-time-password flow: the token comes back encoded with the password, and is decoded here
    private async Task<string> RootFromRecoveryAsync(HttpClient http, string zone, CancellationToken cancel)
    {
        var recovery = secrets.RecoveryKey(zone) ?? throw new OpenBaoCallException($"the host keeps no recovery key of the zone '{zone}'");
        try
        {
            var attempt = await SendAsync(http, HttpMethod.Put, "v1/sys/generate-root/attempt", new JsonObject(), null, cancel);
            var otp = (string?)attempt["otp"] ?? throw new OpenBaoCallException("sys/generate-root answered no one-time password");
            var nonce = (string?)attempt["nonce"] ?? throw new OpenBaoCallException("sys/generate-root answered no nonce");
            var update = await SendAsync(http, HttpMethod.Put, "v1/sys/generate-root/update",
                new JsonObject { ["key"] = Convert.ToBase64String(recovery), ["nonce"] = nonce }, null, cancel);
            var encoded = (string?)update["encoded_token"] ?? throw new OpenBaoCallException("sys/generate-root did not finish with the recovery key");
            log.LogInformation("The host made a root token of the zone {Zone}'s cluster from its recovery key, to finish setting the cluster up.", zone);
            return DecodeRoot(encoded, otp);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(recovery);
        }
    }

    /// <summary>The root token <c>sys/generate-root</c> encoded with <paramref name="otp"/>: base64 without padding, each byte xor the password's.</summary>
    public static string DecodeRoot(string encoded, string otp)
    {
        var padded = encoded.Replace('-', '+').Replace('_', '/');
        padded += new string('=', (4 - padded.Length % 4) % 4);
        var bytes = Convert.FromBase64String(padded);
        var key = System.Text.Encoding.UTF8.GetBytes(otp);
        if (bytes.Length != key.Length) throw new OpenBaoCallException($"the encoded root token is {bytes.Length} bytes and the one-time password {key.Length}");
        for (var i = 0; i < bytes.Length; i++) bytes[i] ^= key[i];
        return System.Text.Encoding.UTF8.GetString(bytes);
    }

    // a node answers 200 once active, 429 on standby, 503 while sealed; an initialised node unseals itself with the seal key
    private async Task WaitActiveAsync(HttpClient http, CancellationToken cancel)
    {
        var until = clock.GetUtcNow() + ActiveWait;
        while (true)
        {
            using (var response = await http.GetAsync("v1/sys/health", cancel))
                if (response.StatusCode == HttpStatusCode.OK) return;
                else if (clock.GetUtcNow() > until) throw new OpenBaoCallException($"the node did not become active within {ActiveWait.TotalSeconds:0} seconds (sys/health answered {(int)response.StatusCode})");
            await Task.Delay(TimeSpan.FromSeconds(1), clock, cancel);
        }
    }

    /// <summary>
    /// One call to the node's API with <paramref name="token"/> when given; the answer's JSON, or <see cref="OpenBaoCallException"/> naming the call
    /// and OpenBao's errors (never the body whole, which may carry a token).
    /// </summary>
    internal static async Task<JsonObject> SendAsync(HttpClient http, HttpMethod method, string path, JsonObject? body, string? token, CancellationToken cancel)
    {
        using var request = new HttpRequestMessage(method, path) { Content = body is null ? null : JsonContent.Create(body) };
        if (token is not null) request.Headers.Add("X-Vault-Token", token);
        using var response = await http.SendAsync(request, cancel);
        var text = await response.Content.ReadAsStringAsync(cancel);
        if (!response.IsSuccessStatusCode) throw new OpenBaoCallException($"{method} {path} answered {(int)response.StatusCode}: {Errors(text)}", status: (int)response.StatusCode);
        if (text.Length == 0) return [];
        try { return JsonNode.Parse(text) as JsonObject ?? []; }
        catch (System.Text.Json.JsonException e) { throw new OpenBaoCallException($"{method} {path} answered something that is not JSON", e); }
    }

    // OpenBao's errors, never the body whole: a body may carry a token
    private static string Errors(string text)
    {
        try { return JsonNode.Parse(text)?["errors"]?.ToJsonString() ?? "no errors named"; }
        catch (System.Text.Json.JsonException) // recovery: an answer that is not JSON is named as such, never repeated
        {
            return "an answer that is not JSON";
        }
    }
}

/// <summary>
/// Why a host does not use its zone's OpenBao cluster: <paramref name="Why"/> in words; <paramref name="Error"/> when someone other than the host of
/// the zone's first node initialised the cluster, which Monitoring raises as an error at once, rather than a set-up not finished yet.
/// </summary>
public sealed record HostVaultRefusal(string Why, bool Error);

/// <summary>A call to an OpenBao node that the node refused or answered with something else; the message names the call.</summary>
public sealed class OpenBaoCallException(string message, Exception? inner = null, int? status = null) : Exception(message, inner)
{
    /// <summary>The HTTP status the node answered, or null when the call was answered with something it could not use.</summary>
    public int? Status => status;
}
