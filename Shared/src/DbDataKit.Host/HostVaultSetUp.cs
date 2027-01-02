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
/// someone else: the host refuses it (<see cref="RefusalAsync"/>), and no host of the zone writes the zone's rules into it. Once the set-up is
/// finished, the host checks at each look that its node still holds the cluster it set up, by the cluster's id, and refuses a node that lost it.
/// Design: docs/vaults.md#setting-up-the-cluster
/// </summary>
/// <param name="secrets">Where the host keeps the recovery key and the node's authority.</param>
/// <param name="client">A client of the node's API that takes only the node's own certificate and presents the node's certificate, as the node's
/// listener takes only a caller with a certificate under the suite's root.</param>
/// <param name="setUp">Tells the signer, through the console, that the zone's cluster is set up, with the cluster's id.</param>
/// <param name="recorded">Asks the signer, through the console, whether the zone's cluster was set up by the host of its first node, and the id of
/// that cluster.</param>
/// <param name="clock">The clock.</param>
/// <param name="log">Where the steps and failures are written; never a key or a token.</param>
public sealed class HostVaultSetUp(HostVaultSecrets secrets, Func<HostVaultNodeSettings, HttpClient> client, Func<string, string, CancellationToken, Task> setUp,
    Func<string, CancellationToken, Task<DbDataKit.Trust.SealState>> recorded, TimeProvider? clock = null, ILogger? log = null)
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
    /// certificate sign-in, the sign-in's one revocation list, and removing a node from the Raft cluster, and nothing else, so it reads no secret,
    /// mounts nothing and changes no other sign-in. The role takes a certificate of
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

        # The Raft cluster's servers and their health, to find and remove a node the signed policy no longer places in the zone.
        path "sys/storage/raft/configuration" {
          capabilities = ["read"]
        }
        path "sys/storage/raft/autopilot/state" {
          capabilities = ["read"]
        }
        path "sys/storage/raft/remove-peer" {
          capabilities = ["update"]
        }

        # The sign-in ends as soon as the work is done, rather than at the end of its hour.
        path "auth/token/revoke-self" {
          capabilities = ["update"]
        }
        """;

    /// <summary>The name of <see cref="RepinPolicy"/> in the cluster.</summary>
    public const string RepinPolicyName = "dbdatakit-repin";

    /// <summary>How long the token that rewrites the cluster's own roles lasts, at most (<see cref="RepinClusterRolesAsync"/>).</summary>
    public const string RepinTtl = "60s";

    /// <summary>
    /// The policy of the token that rewrites the cluster's own roles (<see cref="RepinClusterRolesAsync"/>): reading and writing the roles
    /// <c>dbdatakit-nodes</c> and <c>dbdatakit-reconciler</c>, and ending itself, so the token reads no secret and changes no other rule.
    /// Design: docs/vaults.md#when-the-suites-keys-are-replaced
    /// </summary>
    public const string RepinPolicy = $$"""
        # The policy of the short token the host of the zone's first node makes from the recovery key when the cluster's own roles name a replaced
        # issuing key, written by that host. The token reads and rewrites those two roles and nothing else.
        path "auth/{{DbDataKit.Trust.TrustZoneVault.CertificateMount}}/certs/{{DbDataKit.Trust.TrustZoneVault.NodesRole}}" {
          capabilities = ["create", "read", "update"]
        }
        path "auth/{{DbDataKit.Trust.TrustZoneVault.CertificateMount}}/certs/{{DbDataKit.Trust.TrustZoneVault.ReconcilerRole}}" {
          capabilities = ["create", "read", "update"]
        }

        # The token ends as soon as the roles are written, rather than at the end of its minute.
        path "auth/token/revoke-self" {
          capabilities = ["update"]
        }
        """;

    /// <summary>
    /// The settings of the role <c>dbdatakit-reconciler</c>: a certificate made with the suite's issuing key (<paramref name="issuing"/>, PEM) naming a
    /// reconciler of the zone, with <see cref="ReconcilerPolicy"/> alone, for <see cref="SignInTtl"/> at most.
    /// </summary>
    public static JsonObject ReconcilerRoleSettings(string issuing, string domain, string zone) => new()
    {
        ["certificate"] = issuing,
        ["allowed_uri_sans"] = DbDataKit.Trust.TrustZoneVault.ReconcilersOf(domain, zone),
        ["token_policies"] = DbDataKit.Trust.TrustZoneVault.ReconcilerRole,
        ["token_no_default_policy"] = true,
        ["token_ttl"] = SignInTtl,
        ["token_max_ttl"] = SignInTtl,
    };

    /// <summary>
    /// The settings of the role <c>dbdatakit-nodes</c>: a certificate made with the suite's issuing key (<paramref name="issuing"/>, PEM) naming a node
    /// of the zone; the sign-in gets <see cref="NodesPolicy"/> alone, without OpenBao's <c>default</c> policy, for <see cref="SignInTtl"/> at most.
    /// </summary>
    public static JsonObject NodesRoleSettings(string issuing, string domain, string zone) => new()
    {
        ["certificate"] = issuing,
        ["allowed_uri_sans"] = DbDataKit.Trust.TrustZoneVault.NodesOf(domain, zone),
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
    private bool unknownLogged;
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
        handler.SslOptions.RemoteCertificateValidationCallback = peers.ValidateServer(new DbDataKit.Trust.SuiteExpectation(
            [DbDataKit.Trust.SuiteKinds.Vault], [node.Zone], node.Node));
        return new HttpClient(handler) { BaseAddress = new Uri(node.ApiAddress + "/"), Timeout = TimeSpan.FromSeconds(30) };
    }

    /// <summary>
    /// One look: sets the cluster of <paramref name="node"/>'s zone up when this host runs its first node and the set-up is not finished, and once it
    /// is, checks that the node still holds the cluster this host set up (<see cref="Kept"/>); true when the set-up finished now. A failure
    /// is logged and tried again after <see cref="RetryAfter"/>.
    /// </summary>
    public async Task<bool> EnsureAsync(HostVaultNodeSettings node, CancellationToken cancel)
    {
        if (!node.First) return false;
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
        var kept = secrets.RecoveryRecord(node.Zone);
        var status = await SendAsync(http, HttpMethod.Get, "v1/sys/seal-status", null, null, cancel);
        var initialized = (bool?)status["initialized"] == true;
        if (kept is { Configured: true })
        {
            if (!kept.Reset || initialized)
            {
                if (Refuse(node, Kept(node, kept, status)) is not null || secrets.RecoveryRecord(node.Zone) is not { Reported: false, Cluster: { } reportedCluster }) return false;
                await setUp(node.Zone, reportedCluster, cancel);
                secrets.MarkRecovery(node.Zone, configured: true, reported: true);
                log.LogInformation("The signer knows the OpenBao cluster of the zone {Zone} is set up.", node.Zone);
                return true;
            }
            // a person asked for the cluster to be set up again, and its node is not initialised: the host initialises it as a new cluster
            log.LogWarning("The OpenBao cluster of the zone {Zone} is not initialised, and a person asked this host to set it up again: the host initialises a new cluster, which holds no secret.", node.Zone);
            kept = null;
        }
        else if (kept is not null && !initialized)
            log.LogWarning("The OpenBao cluster of the zone {Zone} is not initialised although this host kept its recovery key: the node's volume is new, so the host initialises it again.", node.Zone);
        string token;
        if (!initialized)
        {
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
            var state = await recorded(node.Zone, cancel);
            if (state.SetUp && Against(node, status, state) is { Error: true } other)
            {
                Refuse(node, other);
                return false;
            }
            if (state.SetUp)
            {
                if (foreign is not null) log.LogInformation("The signer now records that the OpenBao cluster of the zone {Zone} was set up; this host uses it again.", node.Zone);
                foreign = null;
                if (!otherLogged) log.LogInformation("The OpenBao cluster of the zone {Zone} was set up by another host; this host does not set it up.", node.Zone);
                otherLogged = true;
                return false;
            }
            if (foreign is null || foreign.Value.Zone != node.Zone)
                log.LogError("The OpenBao cluster of the zone {Zone} is initialised while this host keeps no recovery key and the signer has no record of the zone's set-up: someone else initialised it. The host does not use the cluster, and no host of the zone writes the zone's rules into it. Remove the node's volume on each machine of the zone so that this host initialises the cluster again.", node.Zone);
            foreign = (node.Zone, ForeignWhy(node.Zone), clock.GetUtcNow());
            return false;
        }
        else token = await RootFromRecoveryAsync(http, node.Zone, "to finish setting the cluster up", cancel);
        var revoked = false;
        try
        {
            await WaitActiveAsync(http, cancel);
            await ConfigureAsync(http, token, node.Zone, cancel);
        }
        finally
        {
            // a set-up that fails here goes on at a later look with a new root token, so this one is revoked whatever happened
            revoked = await RevokeAsync(http, token, node.Zone, "the root token it made to set the cluster up, which stays valid with no time limit until it is revoked");
        }
        // the cluster's id, which this host checks at each look from now on: a node made again with an empty volume, or initialised by someone else, is another
        var cluster = (string?)(await SendAsync(http, HttpMethod.Get, "v1/sys/seal-status", null, null, cancel))["cluster_id"]
            ?? throw new OpenBaoCallException("sys/seal-status answered no cluster id for the active node");
        secrets.MarkCluster(node.Zone, cluster);
        secrets.MarkRecovery(node.Zone, configured: true, reported: false);
        log.LogInformation(revoked ? "The host turned on the certificate sign-in of the zone {Zone}'s nodes and revoked the cluster's root token."
            : "The host turned on the certificate sign-in of the zone {Zone}'s nodes.", node.Zone);
        await setUp(node.Zone, cluster, cancel);
        secrets.MarkRecovery(node.Zone, configured: true, reported: true);
        log.LogInformation("The signer knows the OpenBao cluster of the zone {Zone} is set up.", node.Zone);
        return true;
    }

    /// <summary>
    /// Whether the node of the first node's host still holds the cluster this host set up, from the node's <c>sys/seal-status</c>, which answers
    /// without a sign-in: null when it does. A node that is not initialised lost its volume after the set-up; a node initialised with another cluster
    /// id was initialised again by someone else, who holds that cluster's root token. Either is refused as an error, so no host writes the zone's rules
    /// into it, until a person restores a snapshot of the cluster (which brings its id back) or runs <c>dbdatakit vault reset</c>. A node with peers that
    /// is not initialised is waiting to join its cluster again, and a sealed node cannot say its id: both are a refusal that is no error.
    /// A record written before the host kept the cluster's id takes the id the node answers now, and the host reports it to the signer again, so the
    /// zone's other hosts can compare theirs with it.
    /// Design: docs/vaults.md#a-node-that-lost-its-cluster
    /// </summary>
    private HostVaultRefusal? Kept(HostVaultNodeSettings node, HostVaultRecovery kept, JsonObject status)
    {
        if ((bool?)status["initialized"] != true)
        {
            if (kept.Reset) return new HostVaultRefusal($"a person asked the host to set the OpenBao cluster of the zone '{node.Zone}' up again; it does so at its next look", Error: false);
            if (node.Peers.Count > 0) return new HostVaultRefusal($"the OpenBao node of the zone '{node.Zone}' on this machine is not initialised: it waits to join the zone's cluster again", Error: false);
            return new HostVaultRefusal(LostWhy(node.Zone), Error: true);
        }
        if ((bool?)status["sealed"] != false || (string?)status["cluster_id"] is not { Length: > 0 } cluster)
            return new HostVaultRefusal($"the OpenBao node of the zone '{node.Zone}' on this machine is sealed, so the host cannot tell which cluster it holds", Error: false);
        if (kept.Cluster is null)
        {
            secrets.MarkCluster(node.Zone, cluster);
            secrets.MarkRecovery(node.Zone, configured: true, reported: false);
            log.LogWarning("The host keeps the id {Cluster} of the OpenBao cluster of the zone {Zone}, which it set up before it kept the id, and reports it to the signer: the id is the one its node holds now.", cluster, node.Zone);
            kept = kept with { Cluster = cluster };
        }
        if (cluster != kept.Cluster) return new HostVaultRefusal(ReplacedWhy(node.Zone, cluster, kept.Cluster), Error: true);
        if (kept.Reset)
        {
            secrets.MarkReset(node.Zone, false);
            log.LogInformation("The OpenBao node of the zone {Zone} still holds the cluster this host set up, so the host does not set it up again.", node.Zone);
        }
        return null;
    }

    // keeps a refusal of the node's cluster, logging an error once when it starts or changes, and an end to it when it goes; answers the refusal
    private HostVaultRefusal? Refuse(HostVaultNodeSettings node, HostVaultRefusal? refusal)
    {
        if (refusal is { Error: true })
        {
            if (foreign is not { } was || was.Zone != node.Zone || was.Why != refusal.Why)
                log.LogError("The host does not use the OpenBao cluster of the zone {Zone}, and no host of the zone writes the zone's rules into it: {Why}", node.Zone, refusal.Why);
            foreign = (node.Zone, refusal.Why, clock.GetUtcNow());
        }
        else if (foreign is { } was && was.Zone == node.Zone)
        {
            log.LogInformation("The OpenBao node of the zone {Zone} holds the zone's cluster again; the host uses it.", node.Zone);
            foreign = null;
        }
        return refusal;
    }

    // what the host says of a cluster someone else initialised
    private static string ForeignWhy(string zone) =>
        $"the OpenBao cluster of the zone '{zone}' was initialised by someone other than the host of its first node: the host keeps no recovery key, and the signer has no record of the zone's set-up; remove the node's volume on each machine of the zone so that the host initialises it again";

    // what the host says of its only node when it lost its volume after the set-up
    private static string LostWhy(string zone) =>
        $"the OpenBao cluster of the zone '{zone}' is no longer initialised: its only node lost its volume after the host set it up, and every secret of the zone with it; restore a snapshot of the cluster into the node, or run `dbdatakit vault reset` on this machine to set it up again with no secrets";

    // what the host says of its node when it holds another cluster than the one the host set up
    private static string ReplacedWhy(string zone, string found, string setUp) =>
        $"the OpenBao node of the zone '{zone}' holds the cluster {found}, and the host set up the cluster {setUp}: someone other than the host initialised the node again. A person restoring a snapshot initialises the node first, and the cluster is used again once the snapshot is restored; otherwise remove the node's volume, then restore a snapshot of the cluster into it, or run `dbdatakit vault reset` on this machine to set it up again with no secrets";

    /// <summary>
    /// Why the host does not use the cluster of <paramref name="node"/>'s zone, or null when it does: the cluster is used once the host of the zone's
    /// first node has set it up and the signer recorded it. The host that set the cluster up asks its node, at each call, whether it still holds that
    /// cluster (<see cref="Kept"/>); any other host asks the signer through the console for the id of the cluster that host set up, and compares its
    /// node's with it (<see cref="Against"/>). A cluster someone else initialised is refused with
    /// <see cref="HostVaultRefusal.Error"/>. A question the node or the console does not answer is a refusal too, so no rule is written while the host
    /// cannot tell.
    /// Design: docs/vaults.md#a-cluster-someone-else-initialised
    /// </summary>
    public async Task<HostVaultRefusal?> RefusalAsync(HostVaultNodeSettings node, CancellationToken cancel)
    {
        if (node.First && secrets.RecoveryRecord(node.Zone) is { Configured: true, Reported: true } kept)
        {
            try
            {
                using var http = client(node);
                return Refuse(node, Kept(node, kept, await SendAsync(http, HttpMethod.Get, "v1/sys/seal-status", null, null, cancel)));
            }
            catch (Exception e) when (e is HttpRequestException or OpenBaoCallException || (e is TaskCanceledException && !cancel.IsCancellationRequested))
            {
                // retry: asked again at the caller's next pass; until then the cluster is not used
                return new HostVaultRefusal($"the host could not ask its OpenBao node of the zone '{node.Zone}' which cluster it holds: {e.Message}", Error: false);
            }
        }
        // a first node's host that keeps no record found the cluster initialised by someone else at its last look, which it repeats each minute
        if (node.First && foreign is { } found && found.Zone == node.Zone && secrets.RecoveryRecord(node.Zone) is null) return new HostVaultRefusal(found.Why, Error: true);
        DbDataKit.Trust.SealState state;
        try
        {
            state = await recorded(node.Zone, cancel);
        }
        catch (DbDataKit.Trust.SuiteTrustException e)
        {
            // retry: asked again at the caller's next pass; until then the cluster is not used
            return new HostVaultRefusal($"the host could not ask whether the OpenBao cluster of the zone '{node.Zone}' is set up: {e.Message}", Error: false);
        }
        if (!state.SetUp)
            return new HostVaultRefusal($"the signer has no record that the host of the zone '{node.Zone}''s first node set its OpenBao cluster up, so the host does not use it yet", Error: false);
        try
        {
            using var http = client(node);
            return Refuse(node, Against(node, await SendAsync(http, HttpMethod.Get, "v1/sys/seal-status", null, null, cancel), state));
        }
        catch (Exception e) when (e is HttpRequestException or OpenBaoCallException || (e is TaskCanceledException && !cancel.IsCancellationRequested))
        {
            // retry: asked again at the caller's next pass; until then the cluster is not used
            return new HostVaultRefusal($"the host could not ask its OpenBao node of the zone '{node.Zone}' which cluster it holds: {e.Message}", Error: false);
        }
    }

    /// <summary>
    /// Whether this host's node holds the cluster the signer recorded as set up by the host of the zone's first node (<paramref name="state"/>), from
    /// the node's <c>sys/seal-status</c>: null when it does. A node that holds another cluster was initialised by someone else, who holds its root
    /// token, and is refused as an error. A node that is not initialised waits to join the zone's cluster, and a sealed node cannot say its id: both
    /// are a refusal that is no error. A set-up the signer recorded before it kept the cluster's id cannot be compared; the host uses that cluster and
    /// warns once, until the first node's host reports the id.
    /// Design: docs/vaults.md#a-node-that-lost-its-cluster
    /// </summary>
    private HostVaultRefusal? Against(HostVaultNodeSettings node, JsonObject status, DbDataKit.Trust.SealState state)
    {
        if (state.Cluster is null)
        {
            if (!unknownLogged)
                log.LogWarning("The signer recorded the set-up of the OpenBao cluster of the zone {Zone} before it kept the cluster's id, so this host cannot check that its node holds that cluster; it uses it.", node.Zone);
            unknownLogged = true;
            return null;
        }
        if ((bool?)status["initialized"] != true)
            return new HostVaultRefusal($"the OpenBao node of the zone '{node.Zone}' on this machine is not initialised: it waits to join the zone's cluster", Error: false);
        if ((bool?)status["sealed"] != false || (string?)status["cluster_id"] is not { Length: > 0 } cluster)
            return new HostVaultRefusal($"the OpenBao node of the zone '{node.Zone}' on this machine is sealed, so the host cannot tell which cluster it holds", Error: false);
        return cluster == state.Cluster ? null : new HostVaultRefusal(OtherWhy(node.Zone, cluster, state.Cluster), Error: true);
    }

    // what a host says of its node when it holds another cluster than the one the signer recorded
    private static string OtherWhy(string zone, string found, string recorded) =>
        $"the OpenBao node of the zone '{zone}' on this machine holds the cluster {found}, and the signer recorded the cluster {recorded} as set up by the host of the zone's first node: someone else initialised it. Remove the node's volume on each machine of the zone; then restore a snapshot of the cluster on the first node's machine, or run `dbdatakit vault reset` there to set it up again with no secrets";

    // the key-value engine the zone's secrets are kept in; the certificate sign-in at its mount; the nodes' policy and role, which take a certificate
    // made with the issuing key the node's own certificate was made with, naming a node of the zone; the reconciler's policy and role, which take one
    // naming a reconciler of the zone; the zone's reconciler rewrites both roles with the issuing key of each key list after it. Each call can be made
    // again, so a set-up stopped half way finishes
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
        var issued = secrets.ClientIntermediates();
        var issuing = issued.Count > 0 ? string.Concat(issued.Select(c => c.ExportCertificatePem() + "\n"))
            : throw new OpenBaoCallException("the host keeps no issuing certificate beside its vault node's certificate");
        foreach (var each in issued) each.Dispose();
        var domain = Domain();
        await SendAsync(http, HttpMethod.Post, $"v1/auth/{mount}/certs/{role}", NodesRoleSettings(issuing, domain, zone), token, cancel);
        var reconciler = DbDataKit.Trust.TrustZoneVault.ReconcilerRole;
        await SendAsync(http, HttpMethod.Put, $"v1/sys/policies/acl/{reconciler}", new JsonObject { ["policy"] = ReconcilerPolicy }, token, cancel);
        await SendAsync(http, HttpMethod.Post, $"v1/auth/{mount}/certs/{reconciler}", ReconcilerRoleSettings(issuing, domain, zone), token, cancel);
    }

    // the suite's trust domain, which the roles' names are in: the node's own certificate names it
    private string Domain() => secrets.TrustDomain() ?? throw new OpenBaoCallException("the host keeps no certificate of its vault node, so it does not know the suite's trust domain");

    /// <summary>
    /// Rewrites the cluster's own roles, <c>dbdatakit-nodes</c> and <c>dbdatakit-reconciler</c>, to take only certificates made with
    /// <paramref name="issuingPem"/>. The zone's reconciler asks for it when its certificate, made with the issuing key the key list names and not
    /// revoked, is refused at its own role: the roles may name a key that was replaced, as in a snapshot taken before the keys were replaced and
    /// restored after. A root token made from the zone's recovery key makes one token of <see cref="RepinPolicy"/> for <see cref="RepinTtl"/> and is
    /// revoked at once; that token reads the two roles and rewrites them only when a role names other certificates than
    /// <paramref name="issuingPem"/>, and is revoked when done. Returns false, writing nothing, on a host that keeps no recovery key of the zone
    /// (only the host of the zone's first node keeps one), and when both roles already take the listed issuing key: the refusal then has another
    /// cause, which the log names as an error. The node may be a standby: OpenBao passes each of these calls on to the active node.
    /// Design: docs/vaults.md#when-the-suites-keys-are-replaced
    /// </summary>
    public async Task<bool> RepinClusterRolesAsync(HostVaultNodeSettings node, string issuingPem, CancellationToken cancel)
    {
        if (secrets.RecoveryKey(node.Zone) is not { } held) return false;
        CryptographicOperations.ZeroMemory(held);
        using var http = client(node);
        var token = await RepinTokenAsync(http, node.Zone, cancel);
        var mount = DbDataKit.Trust.TrustZoneVault.CertificateMount;
        string[] roles = [DbDataKit.Trust.TrustZoneVault.NodesRole, DbDataKit.Trust.TrustZoneVault.ReconcilerRole];
        try
        {
            var stale = new List<string>();
            foreach (var role in roles)
                if (!SameCertificates(await RoleCertificateAsync(http, $"v1/auth/{mount}/certs/{role}", token, cancel), issuingPem)) stale.Add(role);
            if (stale.Count == 0)
            {
                log.LogError("The certificate of the zone {Zone}'s reconciler, made with the issuing key the key list names and not revoked, was refused at its role, but the roles dbdatakit-nodes and dbdatakit-reconciler already take that issuing key: the refusal has another cause, and the host rewrote nothing. The node's audit log and its own log say why it refused the sign-in.", node.Zone);
                return false;
            }
            var domain = Domain();
            await SendAsync(http, HttpMethod.Post, $"v1/auth/{mount}/certs/{roles[0]}", NodesRoleSettings(issuingPem, domain, node.Zone), token, cancel);
            await SendAsync(http, HttpMethod.Post, $"v1/auth/{mount}/certs/{roles[1]}", ReconcilerRoleSettings(issuingPem, domain, node.Zone), token, cancel);
            log.LogWarning("The certificate of the zone {Zone}'s reconciler, made with the issuing key the key list names, was refused at its role: {Stale} named another issuing key (a snapshot from before the keys were replaced?). The host rewrote the roles dbdatakit-nodes and dbdatakit-reconciler with the listed issuing key, using a token made from the recovery key.",
                node.Zone, string.Join(" and ", stale));
            return true;
        }
        finally
        {
            await RevokeAsync(http, token, node.Zone, $"the token it rewrote the cluster's own roles with, which ends within {RepinTtl} all the same");
        }
    }

    // the token RepinClusterRolesAsync writes with: made by a root token from the recovery key, which is revoked as soon as the token is made, an
    // orphan so it outlives the root token's revocation, with RepinPolicy alone, for RepinTtl at most and not renewable
    private async Task<string> RepinTokenAsync(HttpClient http, string zone, CancellationToken cancel)
    {
        var root = await RootFromRecoveryAsync(http, zone, "to rewrite the cluster's own roles, which refused the zone's reconciler", cancel);
        try
        {
            await SendAsync(http, HttpMethod.Put, $"v1/sys/policies/acl/{RepinPolicyName}", new JsonObject { ["policy"] = RepinPolicy }, root, cancel);
            var made = await SendAsync(http, HttpMethod.Post, "v1/auth/token/create-orphan", new JsonObject
            {
                ["policies"] = new JsonArray(RepinPolicyName),
                ["no_default_policy"] = true,
                ["ttl"] = RepinTtl,
                ["explicit_max_ttl"] = RepinTtl,
                ["renewable"] = false,
                ["display_name"] = "repin",
            }, root, cancel);
            return (string?)made["auth"]?["client_token"] ?? throw new OpenBaoCallException("auth/token/create-orphan answered no token");
        }
        finally
        {
            await RevokeAsync(http, root, zone, "the root token it made from the recovery key, which stays valid with no time limit until it is revoked");
        }
    }

    // the certificates a role takes, PEM, or null when the cluster holds no such role
    private static async Task<string?> RoleCertificateAsync(HttpClient http, string path, string token, CancellationToken cancel)
    {
        try { return (string?)(await SendAsync(http, HttpMethod.Get, path, null, token, cancel))["data"]?["certificate"]; }
        catch (OpenBaoCallException e) when (e.Status == 404)
        {
            // recovery: a role the cluster does not hold takes no certificate, so it is written
            return null;
        }
    }

    // whether two PEM texts hold the same certificates, whatever their order and line endings
    private static bool SameCertificates(string? held, string wanted)
    {
        if (held is null) return false;
        static HashSet<string> Prints(string pem)
        {
            var certificates = new System.Security.Cryptography.X509Certificates.X509Certificate2Collection();
            certificates.ImportFromPem(pem);
            var prints = certificates.Select(c => c.GetCertHashString(HashAlgorithmName.SHA256)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var each in certificates) each.Dispose();
            return prints;
        }
        try { return Prints(held).SetEquals(Prints(wanted)); }
        catch (CryptographicException)
        {
            // recovery: a role holding text that is no certificate takes none of the listed key's, so it is written
            return false;
        }
    }

    // revokes token with its own sign-in; a failure never replaces the error already on its way out: it is logged as an error, naming what stays valid
    private async Task<bool> RevokeAsync(HttpClient http, string token, string zone, string what)
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await SendAsync(http, HttpMethod.Post, "v1/auth/token/revoke-self", null, token, timeout.Token);
            return true;
        }
        catch (Exception e) when (e is HttpRequestException or OpenBaoCallException or OperationCanceledException)
        {
            // recovery: the work goes on, or its own error does; the token is named in the log as still valid
            log.LogError(e, "The host could not revoke {What}, at the OpenBao cluster of the zone {Zone}: {Problem}", what, zone, e.Message);
            return false;
        }
    }

    // a root token made from the recovery key with OpenBao's one-time-password flow: the token comes back encoded with the password, and is decoded
    // here; why says in the log what the token is made for
    private async Task<string> RootFromRecoveryAsync(HttpClient http, string zone, string why, CancellationToken cancel)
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
            log.LogInformation("The host made a root token of the zone {Zone}'s cluster from its recovery key, {Why}.", zone, why);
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
