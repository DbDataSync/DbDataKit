using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace DbDataKit.Host;

/// <summary>
/// Sets a zone's OpenBao cluster up from the host of its first node, with no person: initialises it through the node's API (<c>sys/init</c>, one
/// recovery key), keeps the recovery key wrapped under the master key before anything else, turns on the certificate sign-in for the zone's nodes
/// with the root token, revokes the root token, and tells the signer the cluster is set up. The root token stays in this process's memory only. A
/// host stopped half way finishes at its next look, making a new root token from the recovery key (<c>sys/generate-root</c>).
/// Design: docs/vaults.md#setting-up-the-cluster
/// </summary>
/// <param name="secrets">Where the host keeps the recovery key and the node's authority.</param>
/// <param name="client">A client of the node's API that takes only the node's own certificate.</param>
/// <param name="setUp">Tells the signer, through the console, that the zone's cluster is set up.</param>
/// <param name="clock">The clock.</param>
/// <param name="log">Where the steps and failures are written; never a key or a token.</param>
public sealed class HostVaultSetUp(HostVaultSecrets secrets, Func<HostVaultNodeSettings, HttpClient> client, Func<string, CancellationToken, Task> setUp,
    TimeProvider? clock = null, ILogger? log = null)
{
    /// <summary>The policy the zone's nodes sign in with: everything, as the nodes' own reconciler keeps the cluster's rules.</summary>
    public const string NodesPolicy = """path "*" { capabilities = ["create", "read", "update", "patch", "delete", "list", "sudo"] }""";

    /// <summary>How long a sign-in of a node lasts, at most.</summary>
    public const string SignInTtl = "1h";

    /// <summary>How long the host waits for an initialised node to unseal itself and become active.</summary>
    public static readonly TimeSpan ActiveWait = TimeSpan.FromSeconds(60);

    private readonly TimeProvider clock = clock ?? TimeProvider.System;
    private readonly ILogger log = log ?? NullLogger.Instance;
    private DateTimeOffset failedAt = DateTimeOffset.MinValue;
    private bool otherLogged;

    /// <summary>
    /// A client of <paramref name="node"/>'s API at its address, which takes only a server presenting the certificate of that node of its zone, checked
    /// against the suite's root and the policy <paramref name="folder"/> holds; it presents <paramref name="presented"/>, the node's own certificate,
    /// when given, for the certificate sign-in.
    /// </summary>
    public static HttpClient NodeClient(DbDataKit.Trust.SuiteTrustFolder folder, HostVaultNodeSettings node,
        System.Security.Cryptography.X509Certificates.X509Certificate2? presented = null)
    {
        var peers = folder.Peers() ?? throw new InvalidOperationException("The host holds no suite root, so it cannot check its vault node's certificate.");
        var handler = new SocketsHttpHandler();
        if (presented is not null) handler.SslOptions.ClientCertificates = [presented];
        handler.SslOptions.RemoteCertificateValidationCallback = peers.ValidateServer(DbDataKit.Trust.SuiteExpectation.Exactly(
            DbDataKit.Trust.SuiteName.Of(DbDataKit.Trust.SuiteKinds.Vault, node.Zone, node.Node)));
        return new HttpClient(handler) { BaseAddress = new Uri(node.ApiAddress + "/"), Timeout = TimeSpan.FromSeconds(30) };
    }

    /// <summary>
    /// One look: sets the cluster of <paramref name="node"/>'s zone up when this host runs its first node and the set-up is not finished; true when it
    /// finished now. A failure is logged and tried again after <see cref="DbDataKit.Trust.SuiteTrustKeeper.Interval"/>.
    /// </summary>
    public async Task<bool> EnsureAsync(HostVaultNodeSettings node, CancellationToken cancel)
    {
        if (!node.First || secrets.Recovery(node.Zone) is { Configured: true, Reported: true }) return false;
        var now = clock.GetUtcNow();
        if (now - failedAt < DbDataKit.Trust.SuiteTrustKeeper.Interval) return false;
        try
        {
            var finished = await SetUpAsync(node, cancel);
            failedAt = DateTimeOffset.MinValue;
            return finished;
        }
        catch (Exception e) when (e is HttpRequestException or OpenBaoCallException or DbDataKit.Trust.SuiteTrustException or InvalidOperationException
            || (e is TaskCanceledException && !cancel.IsCancellationRequested))
        {
            // retry: the set-up goes on from where it stopped at a look after the keeper's interval; the recovery key is kept before anything else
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
                log.LogInformation("The host initialised the OpenBao cluster of the zone {Zone} and keeps its recovery key in its key folder.", node.Zone);
            }
            else if (kept is null)
            {
                if (!otherLogged) log.LogInformation("The OpenBao cluster of the zone {Zone} was initialised by another host; this host does not set it up.", node.Zone);
                otherLogged = true;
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

    // the certificate sign-in at its mount, the nodes' policy, and the role that takes a certificate under the suite's root naming a node of the zone;
    // each call can be made again, so a set-up stopped half way finishes
    private async Task ConfigureAsync(HttpClient http, string token, string zone, CancellationToken cancel)
    {
        var mount = DbDataKit.Trust.TrustZoneVault.CertificateMount;
        var mounts = await SendAsync(http, HttpMethod.Get, "v1/sys/auth", null, token, cancel);
        if (mounts[mount + "/"] is null && mounts["data"]?[mount + "/"] is null)
            await SendAsync(http, HttpMethod.Post, $"v1/sys/auth/{mount}", new JsonObject { ["type"] = "cert" }, token, cancel);
        var role = DbDataKit.Trust.TrustZoneVault.NodesRole;
        await SendAsync(http, HttpMethod.Put, $"v1/sys/policies/acl/{role}", new JsonObject { ["policy"] = NodesPolicy }, token, cancel);
        var authority = secrets.AuthorityPem() ?? throw new OpenBaoCallException("the host keeps no authority of the zone's nodes");
        await SendAsync(http, HttpMethod.Post, $"v1/auth/{mount}/certs/{role}", new JsonObject
        {
            ["certificate"] = authority,
            ["allowed_uri_sans"] = DbDataKit.Trust.TrustZoneVault.NodesOf(zone),
            ["token_policies"] = role,
            ["token_ttl"] = SignInTtl,
            ["token_max_ttl"] = SignInTtl,
        }, token, cancel);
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

/// <summary>A call to an OpenBao node that the node refused or answered with something else; the message names the call.</summary>
public sealed class OpenBaoCallException(string message, Exception? inner = null, int? status = null) : Exception(message, inner)
{
    /// <summary>The HTTP status the node answered, or null when the call was answered with something it could not use.</summary>
    public int? Status => status;
}
