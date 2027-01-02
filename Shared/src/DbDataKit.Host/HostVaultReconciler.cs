using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using DbDataKit.Trust;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace DbDataKit.Host;

/// <summary>
/// The OpenBao rules of a zone, made from the zone's part of the signed policy: for each group a rule lets read secrets of the zone, an ACL policy that
/// reads those secrets in the zone's key-value engine and nothing else, and a certificate role of the same name that takes a certificate made with the
/// issuing key the part's key list names, naming a peer of that group. Every name starts with <see cref="Prefix"/>, so the read rules never touch the
/// cluster's own roles (<c>dbdatakit-nodes</c>, <c>dbdatakit-reconciler</c>); those are rewritten with the same issuing key (<see cref="ClusterRoles"/>),
/// so a certificate made with an issuing key that was replaced signs in at no role. A group with no rule has no role, so its certificate does not sign
/// in. The serials the part lists as revoked (<see cref="Revoked"/>) become the sign-in's revocation list (<see cref="RevocationList"/>), which OpenBao
/// checks at every role, the nodes' and the reconciler's included.
/// Design: docs/vaults.md#the-zones-rules
/// </summary>
/// <param name="Policies">Each policy's name and text (HCL).</param>
/// <param name="Roles">Each certificate role's name and settings.</param>
public sealed partial record HostVaultRules(IReadOnlyDictionary<string, string> Policies, IReadOnlyDictionary<string, JsonObject> Roles)
{
    /// <summary>The start of the name of every policy and role the reconciler writes: <c>dbdatakit-read-runner-eu</c>.</summary>
    public const string Prefix = "dbdatakit-read-";

    /// <summary>The serials of the suite certificates the part lists as revoked (upper-case hex), in order: what the revocation list holds.</summary>
    public IReadOnlyList<string> Revoked { get; init; } = [];

    /// <summary>
    /// The cluster's own roles, the nodes' and the reconciler's, with the issuing key of the part's key list: written every pass, the reconciler's
    /// last, and never removed.
    /// </summary>
    public IReadOnlyDictionary<string, JsonObject> ClusterRoles { get; init; } = new Dictionary<string, JsonObject>();

    /// <summary>
    /// The certificates a role takes, PEM: the issuing key's certificate the part's key list names (<see cref="PublishedPolicy.Issuing"/> holds only
    /// that one). Throws <see cref="ArgumentException"/> for a part that names none.
    /// </summary>
    public static string IssuingPem(PublishedPolicy part) =>
        part.Issuing.Count == 0 ? throw new ArgumentException("The zone's part of the policy names no issuing key its key list lists, so no role can take a certificate.", nameof(part))
            : string.Concat(part.Issuing.Select(c => c.ExportCertificatePem() + "\n"));

    /// <summary>The name of the policy and the role of <paramref name="group"/>: <c>dbdatakit-read-runner-eu</c>, <c>dbdatakit-read-gateway</c> for every Gateway.</summary>
    public static string NameOf(PeerSelector group) => Prefix + group.Kind + (group.Group is { } g ? "-" + g : "");

    /// <summary>
    /// The rules of <paramref name="zone"/> from its part of the policy (<paramref name="part"/>, <c>reconciler/&lt;zone&gt;</c>): each rule that reads
    /// secrets grants its caller's group a read of those paths in <paramref name="mount"/> (a trailing <c>*</c> takes every path that starts so), and a
    /// role takes the group's certificates made with the issuing key of the part's key list (<see cref="IssuingPem"/>). A path that is not letters,
    /// digits, <c>. _ - /</c> with an optional trailing <c>*</c> is left out and named in <paramref name="skipped"/>, so no text of the policy reaches the
    /// cluster's rules unchecked; so is a revoked serial that is not hexadecimal, and a rule whose caller is not a server
    /// (<see cref="SuiteKinds.Servers"/>), so a console, a host, a vault node or a reconciler never gets a read role. A role takes the names of the suite's trust domain
    /// <paramref name="domain"/> only.
    /// </summary>
    public static HostVaultRules From(PublishedPolicy part, string domain, string zone, string mount, out IReadOnlyList<string> skipped)
    {
        if (part.For != new PeerSelector(SuiteKinds.Reconciler, zone).ToString())
            throw new ArgumentException($"The policy is the part for {part.For ?? "the console"}, not the zone '{zone}''s reconciler.", nameof(part));
        var issuingPem = IssuingPem(part);
        var paths = new Dictionary<string, SortedSet<string>>(StringComparer.Ordinal);
        var groups = new Dictionary<string, PeerSelector>(StringComparer.Ordinal);
        var left = new List<string>();
        foreach (var rule in part.Policy.Rules)
        {
            if (rule.ReadSecrets is not { } secrets) continue;
            if (!SuiteKinds.IsServer(rule.Caller.Kind))
            {
                left.Add($"the rule of {rule.Caller}: a {rule.Caller.Kind} reads no secrets, only {string.Join(", ", SuiteKinds.Servers)} do");
                continue;
            }
            var name = NameOf(rule.Caller);
            groups[name] = rule.Caller;
            var kept = paths.TryGetValue(name, out var set) ? set : paths[name] = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var path in secrets)
                if (SecretPath().IsMatch(path) && !path.Split('/').Contains("..")) kept.Add(path);
                else left.Add($"{path} (for {rule.Caller})");
        }
        var revoked = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var entry in part.Revoked)
            if (Serial().IsMatch(entry.Serial)) revoked.Add(entry.Serial.ToUpperInvariant());
            else left.Add($"the revoked serial {entry.Serial} (of {entry.Name})");
        skipped = left;
        var policies = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var roles = new SortedDictionary<string, JsonObject>(StringComparer.Ordinal);
        foreach (var (name, set) in paths)
        {
            if (set.Count == 0) continue;
            var text = new StringBuilder($"# The secrets {groups[name]} may read in the zone '{zone}', written by the zone's reconciler from the suite's signed policy.\n");
            foreach (var path in set) text.Append($"\npath \"{mount}/data/{path}\" {{\n  capabilities = [\"read\"]\n}}\n");
            policies[name] = text.ToString();
            roles[name] = new JsonObject
            {
                ["certificate"] = issuingPem,
                ["allowed_uri_sans"] = TrustZoneVault.AnyInstance(domain, groups[name].Kind, groups[name].Group),
                ["token_policies"] = name,
                ["token_no_default_policy"] = true,
                ["token_ttl"] = HostVaultSetUp.SignInTtl,
                ["token_max_ttl"] = HostVaultSetUp.SignInTtl,
            };
        }
        var cluster = new Dictionary<string, JsonObject>(StringComparer.Ordinal)
        {
            [TrustZoneVault.NodesRole] = HostVaultSetUp.NodesRoleSettings(issuingPem, domain, zone),
            [TrustZoneVault.ReconcilerRole] = HostVaultSetUp.ReconcilerRoleSettings(issuingPem, domain, zone),
        };
        return new HostVaultRules(policies, roles) { Revoked = [.. revoked], ClusterRoles = cluster };
    }

    /// <summary>
    /// The revocation list OpenBao's certificate sign-in reads (<c>auth/cert/crls/dbdatakit</c>), as PEM: an X.509 CRL with one entry per serial of
    /// <see cref="Revoked"/>, numbered <paramref name="number"/> (the policy's). OpenBao refuses a sign-in whose certificate's serial is on any list it
    /// holds and does not check the list's issuer or signature, so the list is signed with a key made for it and thrown away; what makes it the
    /// suite's is that only the zone's reconciler may write it, from the signed policy.
    /// </summary>
    public string RevocationList(long number, DateTimeOffset now)
    {
        var builder = new System.Security.Cryptography.X509Certificates.CertificateRevocationListBuilder();
        foreach (var serial in Revoked) builder.AddEntry(Convert.FromHexString(serial), now);
        using var key = System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256);
        var keyId = System.Security.Cryptography.SHA1.HashData(key.ExportSubjectPublicKeyInfo());
        var der = builder.Build(new System.Security.Cryptography.X509Certificates.X500DistinguishedName("CN=dbdatakit reconciler"),
            System.Security.Cryptography.X509Certificates.X509SignatureGenerator.CreateForECDsa(key), new System.Numerics.BigInteger(Math.Max(number, 1)),
            now + PublishedPolicy.UpdateEvery, System.Security.Cryptography.HashAlgorithmName.SHA256,
            System.Security.Cryptography.X509Certificates.X509AuthorityKeyIdentifierExtension.CreateFromSubjectKeyIdentifier(keyId), now);
        return System.Security.Cryptography.PemEncoding.WriteString("X509 CRL", der) + "\n";
    }

    [GeneratedRegex(@"^(\*|[A-Za-z0-9._-]+(/[A-Za-z0-9._-]+)*(/\*|\*)?)$")]
    private static partial Regex SecretPath();

    // a certificate's serial as the policy lists it: whole bytes of hexadecimal
    [GeneratedRegex(@"^([0-9A-Fa-f]{2}){1,20}$")]
    private static partial Regex Serial();
}

/// <summary>What one pass of the reconciler changed in the cluster: the policies and roles written or changed, and those removed.</summary>
/// <param name="Written">The policies written or changed.</param>
/// <param name="Removed">The policies and roles removed.</param>
/// <param name="Revoked">The serials on the revocation list when the pass wrote a changed one; null when the list was the one written before.</param>
/// <param name="Left">The nodes the pass removed from the Raft cluster because the policy no longer places them there.</param>
public sealed record HostVaultRulesApplied(IReadOnlyList<string> Written, IReadOnlyList<string> Removed, IReadOnlyList<string>? Revoked = null,
    IReadOnlyList<string>? Left = null)
{
    /// <summary>Why the pass removed the zone's read roles: the newest rules it could write are past the policy's staleness ceiling; null otherwise.</summary>
    public string? Stale { get; init; }
}

/// <summary>
/// The zone's reconciler on the host of a machine that holds one of its nodes: every <see cref="Interval"/> it fetches the zone's part of the signed policy
/// with the reconciler's certificate (<see cref="SuiteTrustKeeper.ZonePartAsync"/>), signs in to its node under the role <c>dbdatakit-reconciler</c> with
/// that certificate and the issuing certificate beside it, writes the sign-in's revocation list first, then each reading group's policy and
/// certificate role (<see cref="HostVaultRules"/>), removes the ones the policy no longer names, and ends its sign-in. Each host of the zone does the
/// same; writing the same rules twice changes nothing, and a reconciler whose own certificate another host's pass put on the list signs in no more.
/// Then it removes from the Raft cluster each node the part's zone no longer places (<c>sys/storage/raft/remove-peer</c>), so a machine taken out of
/// the zone is no longer a voter. It writes only from a part inside its staleness ceiling, and records in the cluster until when the rules it wrote
/// stand (<see cref="UntilPolicy"/>). Once that time has passed and the pass has no fresh part (the console does not answer, or answers with a part
/// past the ceiling or older than the one the host holds), it removes every <c>dbdatakit-read-</c> role and policy and fails the link as an error,
/// until a fresh part restores them. So a console that keeps answering with an old part cannot keep a revoked peer's reads for ever.
/// Each pass is recorded as the link <see cref="DbDataKit.Monitoring.LinkNames.VaultRules"/>. A failure is logged and tried again at the next look;
/// the cluster keeps the rules it was given last.
/// Design: docs/vaults.md#the-zones-rules
/// </summary>
/// <param name="secrets">Where the host keeps the reconciler's certificate and key.</param>
/// <param name="part">Fetches the zone's part of the policy with the reconciler's credential.</param>
/// <param name="client">A client of the node's API that takes only the node's own certificate and presents the given one with its issuing certificate.</param>
/// <param name="clock">The clock.</param>
/// <param name="log">Where changes and failures are written; never a token.</param>
/// <param name="links">The host's link health, which hears of each pass; null records none.</param>
/// <param name="refusal">Why the host does not use the zone's cluster yet, or null when it does (<see cref="HostVaultSetUp.RefusalAsync"/>): while it
/// says why, the pass writes nothing and fails the link, at once as an error when someone else initialised the cluster. Null writes into any cluster.</param>
/// <param name="repin">Rewrites the cluster's own roles with an issuing key when they name another, with a token made from the recovery key
/// (<see cref="HostVaultSetUp.RepinClusterRolesAsync"/>), when the reconciler's listed, unrevoked certificate is refused at its role: once per key
/// list until a sign-in succeeds; null never does.</param>
public sealed partial class HostVaultReconciler(HostVaultSecrets secrets, Func<SuiteCredential, CancellationToken, Task<PublishedPolicy>> part,
    Func<HostVaultNodeSettings, System.Security.Cryptography.X509Certificates.X509Certificate2, System.Security.Cryptography.X509Certificates.X509Certificate2Collection, HttpClient> client,
    TimeProvider? clock = null, ILogger? log = null, DbDataKit.Monitoring.LinkBook? links = null,
    Func<HostVaultNodeSettings, CancellationToken, Task<HostVaultRefusal?>>? refusal = null,
    Func<HostVaultNodeSettings, string, CancellationToken, Task<bool>>? repin = null)
{
    /// <summary>What the link <c>vault-rules</c> says stops, when someone other than the host initialised the zone's cluster.</summary>
    public const string RefusedStops = "no service of the zone gets a role in its cluster";

    /// <summary>How often the reconciler writes the zone's rules: as often as the host fetches the policy.</summary>
    public static readonly TimeSpan Interval = SuiteTrustKeeper.Interval;

    /// <summary>
    /// The cluster's policy that records until when the zone's read rules stand: the latest part's staleness ceiling. Every host of the zone reads and
    /// writes it, so a host that alone cannot reach the console leaves the rules another host still keeps fresh. No role names it, so it grants nothing.
    /// </summary>
    public const string UntilPolicy = "dbdatakit-rules-until";

    private readonly TimeProvider clock = clock ?? TimeProvider.System;
    private readonly ILogger log = log ?? NullLogger.Instance;
    private DateTimeOffset lookedAt = DateTimeOffset.MinValue;

    /// <summary>
    /// Whether the reconciler's certificate was made with an issuing key the last part's key list no longer names: the host then renews it, after the
    /// pass that moved the cluster's roles to the new issuing key with the old certificate's sign-in, and looks again with the new one.
    /// Design: docs/vaults.md#when-the-suites-keys-are-replaced
    /// </summary>
    public bool Replaced { get; private set; }
    // the revocation list this process last wrote, so an unchanged one is not reported again; every pass writes it
    private string? listWritten;
    // the number of the key list the reconciler last asked the cluster's roles to be rewritten under, until a sign-in at its role succeeds
    private long? repinAsked;

    /// <summary>
    /// One pass, when <see cref="Interval"/> has passed since the last or <paramref name="now"/> asks for one; what it changed, or null when it did not run
    /// or failed (the log says why).
    /// </summary>
    public async Task<HostVaultRulesApplied?> LookAsync(HostVaultNodeSettings node, CancellationToken cancel, bool now = false)
    {
        var at = clock.GetUtcNow();
        if (!now && at - lookedAt < Interval) return null;
        lookedAt = at;
        if (refusal is not null && await refusal(node, cancel) is { } refused)
        {
            log.Log(refused.Error ? LogLevel.Error : LogLevel.Information, "The host writes none of the OpenBao rules of the zone {Zone}: {Why}", node.Zone, refused.Why);
            links?.Failed(DbDataKit.Monitoring.LinkNames.VaultRules, node.ApiAddress,
                refused.Error ? DbDataKit.Monitoring.LinkFailure.Refused : DbDataKit.Monitoring.LinkFailure.Answer, refused.Why);
            // a cluster someone else initialised is an error at once: the link's deadline is now
            if (refused.Error) links?.Deadline(DbDataKit.Monitoring.LinkNames.VaultRules, node.ApiAddress, at, RefusedStops);
            else
            {
                ClearDeadline(node);
                // the host writes nothing into a cluster it does not use yet, and still takes away read rules that are past their ceiling
                await ExpireAsync(node, cancel);
            }
            return null;
        }
        ClearDeadline(node);
        using var credential = secrets.ReconcilerCredential();
        if (credential is null)
        {
            log.LogDebug("The host holds no certificate of the zone {Zone}'s reconciler yet, so it writes none of the cluster's rules.", node.Zone);
            links?.Failed(DbDataKit.Monitoring.LinkNames.VaultRules, node.ApiAddress, DbDataKit.Monitoring.LinkFailure.Certificate,
                $"the host holds no certificate of the zone '{node.Zone}''s reconciler to write the cluster's rules with");
            return null;
        }
        try
        {
            var applied = await ApplyAsync(node, credential, cancel);
            if (applied.Stale is null) links?.Succeeded(DbDataKit.Monitoring.LinkNames.VaultRules, node.ApiAddress);
            return applied;
        }
        catch (Exception e) when (e is HttpRequestException or OpenBaoCallException or SuiteTrustException or ArgumentException
            || (e is TaskCanceledException && !cancel.IsCancellationRequested))
        {
            // retry: the next look writes the rules again; the cluster keeps the rules it was given last
            log.LogWarning(e, "The host could not write the OpenBao rules of the zone {Zone} from the policy: {Problem}", node.Zone, e.Message);
            links?.Failed(DbDataKit.Monitoring.LinkNames.VaultRules, node.ApiAddress, Classify(e), e.Message);
            return null;
        }
    }

    // a refusal's deadline goes once the host uses the cluster again, or waits for its set-up, so the link is no longer an error
    private void ClearDeadline(HostVaultNodeSettings node)
    {
        if (links?.All().Any(l => l.Link == DbDataKit.Monitoring.LinkNames.VaultRules && l.Peer == node.ApiAddress && l.Deadline is not null) == true)
            links.Deadline(DbDataKit.Monitoring.LinkNames.VaultRules, node.ApiAddress, null, null);
    }

    private async Task<HostVaultRulesApplied> ApplyAsync(HostVaultNodeSettings node, SuiteCredential credential, CancellationToken cancel)
    {
        PublishedPolicy? policy = null;
        SuiteTrustException? unread = null;
        try { policy = await part(credential, cancel); }
        // recovery: rules past their ceiling are taken away whatever the console answers, so the failure waits until that is done
        catch (SuiteTrustException e) { unread = e; }
        // set before the sign-in: a certificate another host's pass already moved the roles away from signs in no more, and is renewed all the same
        Replaced = policy?.Keys is { } keys && !keys.ListsIssuing(credential.Issuing);
        var old = policy?.Expired(clock.GetUtcNow());
        // a certificate of the listed issuing key, not revoked, refused at the reconciler's own role: the roles may name a replaced key (a snapshot
        // from before the keys were replaced), and the host that keeps the recovery key rewrites the two roles when they do, and signs in again.
        // Asked once per key list until a sign-in succeeds, so a refusal with another cause does not use the recovery key at every pass
        Func<CancellationToken, Task<bool>>? repinned = repin is null || policy?.Keys is not { } listed || old is not null || Replaced
            || repinAsked == listed.Number
            || policy.Revoked.Any(r => string.Equals(r.Serial, credential.Certificate.SerialNumber, StringComparison.OrdinalIgnoreCase))
            ? null : c =>
            {
                repinAsked = listed.Number;
                return repin(node, HostVaultRules.IssuingPem(policy), c);
            };
        return await SignedInAsync(node, credential, async (http, token) =>
        {
            if (policy is not null && old is null) return await WriteAsync(node, credential, policy, http, token, cancel);
            var mount = TrustZoneVault.CertificateMount;
            var until = await UntilAsync(http, token, cancel);
            var passed = until is { } held ? clock.GetUtcNow() > held.Until + SuiteClock.Tolerance : policy is not null;
            if (!passed)
                throw unread ?? new SuiteTrustException($"the console answered with a part of the zone '{node.Zone}''s policy that is past its staleness ceiling ({old}), so the host writes none of it and the cluster keeps the rules written last", refused: false);
            var why = $"the rules of the zone '{node.Zone}' stood until {until?.Until ?? policy!.ExpiresAt:u}, the staleness ceiling of the policy they were written from, and the host has no newer part of the policy: {unread?.Message ?? old}";
            var removed = await RemoveReadRulesAsync(http, token, mount, cancel);
            if (removed.Count > 0) log.LogError("The host removed the read rules of the zone {Zone}: {Removed}. {Why}", node.Zone, string.Join(", ", removed), why);
            else log.LogWarning("The host keeps the zone {Zone} without read rules: {Why}", node.Zone, why);
            links?.Failed(DbDataKit.Monitoring.LinkNames.VaultRules, node.ApiAddress, DbDataKit.Monitoring.LinkFailure.Answer, why);
            links?.Deadline(DbDataKit.Monitoring.LinkNames.VaultRules, node.ApiAddress, until?.Until ?? policy!.ExpiresAt, RefusedStops);
            return new HostVaultRulesApplied([], removed) { Stale = why };
        }, cancel, repinned);
    }

    // takes away read rules past their ceiling from a cluster the host writes nothing else into: the node is up and the reconciler's sign-in works, or
    // nothing happens and the next pass tries again
    private async Task ExpireAsync(HostVaultNodeSettings node, CancellationToken cancel)
    {
        using var credential = secrets.ReconcilerCredential();
        if (credential is null) return;
        try
        {
            await SignedInAsync(node, credential, async (http, token) =>
            {
                if (await UntilAsync(http, token, cancel) is not { } held || clock.GetUtcNow() <= held.Until + SuiteClock.Tolerance) return new HostVaultRulesApplied([], []);
                var removed = await RemoveReadRulesAsync(http, token, TrustZoneVault.CertificateMount, cancel);
                if (removed.Count > 0)
                    log.LogError("The host removed the read rules of the zone {Zone}: {Removed}. They stood until {Until:u}, the staleness ceiling of the policy they were written from.", node.Zone, string.Join(", ", removed), held.Until);
                return new HostVaultRulesApplied([], removed);
            }, cancel);
        }
        catch (Exception e) when (e is HttpRequestException or OpenBaoCallException || (e is TaskCanceledException && !cancel.IsCancellationRequested))
        {
            // retry: a node that does not answer or does not take the sign-in yet is asked again at the next pass
            log.LogDebug(e, "The host could not check whether the zone {Zone}'s read rules are past their ceiling: {Problem}", node.Zone, e.Message);
        }
    }

    // one sign-in under the reconciler's role, ended when the work is done
    // with repinned, a sign-in refused at the role is tried once more after the roles were rewritten
    private async Task<HostVaultRulesApplied> SignedInAsync(HostVaultNodeSettings node, SuiteCredential credential,
        Func<HttpClient, string, Task<HostVaultRulesApplied>> work, CancellationToken cancel, Func<CancellationToken, Task<bool>>? repinned = null)
    {
        using var presented = credential.WithKey();
        var intermediates = new System.Security.Cryptography.X509Certificates.X509Certificate2Collection(System.Security.Cryptography.X509Certificates.X509CertificateLoader.LoadCertificate(credential.Issuing.RawData));
        using var http = client(node, presented, intermediates);
        var request = new JsonObject { ["name"] = TrustZoneVault.ReconcilerRole };
        JsonObject login;
        try { login = await HostVaultSetUp.SendAsync(http, HttpMethod.Post, $"v1/auth/{TrustZoneVault.CertificateMount}/login", request, null, cancel); }
        catch (OpenBaoCallException e) when (e.Status is 400 or 401 or 403 && repinned is not null)
        {
            if (!await repinned(cancel)) throw;
            login = await HostVaultSetUp.SendAsync(http, HttpMethod.Post, $"v1/auth/{TrustZoneVault.CertificateMount}/login", request.DeepClone().AsObject(), null, cancel);
        }
        var token = (string?)login["auth"]?["client_token"] ?? throw new OpenBaoCallException("the certificate sign-in answered no token");
        repinAsked = null;
        try
        {
            return await work(http, token);
        }
        finally
        {
            await RevokeAsync(http, token, node);
        }
    }

    private async Task<HostVaultRulesApplied> WriteAsync(HostVaultNodeSettings node, SuiteCredential credential, PublishedPolicy policy, HttpClient http, string token, CancellationToken cancel)
    {
        var rules = HostVaultRules.From(policy, credential.Name.Domain, node.Zone, DbDataKit.Connections.VaultSpec.DefaultMount, out var skipped);
        foreach (var item in skipped) log.LogWarning("The OpenBao rules of the zone {Zone} leave out {Item}: a secret's path is letters, digits, . _ - and /, with a trailing * at most, a serial is hexadecimal, and only a server's rule reads secrets.", node.Zone, item);
        var mount = TrustZoneVault.CertificateMount;
        // the revocation list first, so a peer the policy revoked is refused before any rule changes; written every pass, so a list another
        // writer changed is put back
        var list = rules.RevocationList(policy.Sequence, clock.GetUtcNow());
        await HostVaultSetUp.SendAsync(http, HttpMethod.Post, $"v1/auth/{mount}/crls/{TrustZoneVault.RevocationList}", new JsonObject { ["crl"] = list }, token, cancel);
        var listed = string.Join(",", rules.Revoked);
        IReadOnlyList<string>? revoked = listWritten == listed ? null : rules.Revoked;
        listWritten = listed;
        var written = new List<string>();
        var removed = new List<string>();
        foreach (var (name, text) in rules.Policies)
        {
            var held = await ReadAsync(http, $"v1/sys/policies/acl/{name}", token, cancel);
            if ((string?)held?["data"]?["policy"] == text) continue;
            await HostVaultSetUp.SendAsync(http, HttpMethod.Put, $"v1/sys/policies/acl/{name}", new JsonObject { ["policy"] = text }, token, cancel);
            written.Add(name);
        }
        foreach (var (name, settings) in rules.Roles)
        {
            // a role is written every pass: OpenBao answers its settings in another shape than they are written, and a write of the same settings changes nothing
            await HostVaultSetUp.SendAsync(http, HttpMethod.Post, $"v1/auth/{mount}/certs/{name}", settings.DeepClone().AsObject(), token, cancel);
        }
        foreach (var name in await ListAsync(http, $"v1/auth/{mount}/certs", token, cancel))
            if (name.StartsWith(HostVaultRules.Prefix, StringComparison.Ordinal) && !rules.Roles.ContainsKey(name))
            {
                await HostVaultSetUp.SendAsync(http, HttpMethod.Delete, $"v1/auth/{mount}/certs/{name}", null, token, cancel);
                removed.Add(name);
            }
        foreach (var name in await ListAsync(http, "v1/sys/policies/acl", token, cancel))
            if (name.StartsWith(HostVaultRules.Prefix, StringComparison.Ordinal) && !rules.Policies.ContainsKey(name))
            {
                await HostVaultSetUp.SendAsync(http, HttpMethod.Delete, $"v1/sys/policies/acl/{name}", null, token, cancel);
                if (!removed.Contains(name)) removed.Add(name);
            }
        await KeepUntilAsync(node, policy, http, token, cancel);
        var left = await RemoveDepartedAsync(node, credential, policy, http, token, cancel);
        // the cluster's own roles last, the reconciler's after the nodes': once they take only the listed issuing key, a reconciler's certificate made
        // with a replaced one signs in no more, and this pass's sign-in has done its work
        foreach (var name in new[] { TrustZoneVault.NodesRole, TrustZoneVault.ReconcilerRole })
            await HostVaultSetUp.SendAsync(http, HttpMethod.Post, $"v1/auth/{mount}/certs/{name}", rules.ClusterRoles[name].DeepClone().AsObject(), token, cancel);
        if (written.Count > 0 || removed.Count > 0 || revoked is not null)
            log.LogInformation("The host wrote the OpenBao rules of the zone {Zone} from policy number {Sequence}: written {Written}; removed {Removed}; revoked serials {Revoked}.", node.Zone,
                policy.Sequence, written.Count > 0 ? string.Join(", ", written) : "none", removed.Count > 0 ? string.Join(", ", removed) : "none",
                revoked is null ? "unchanged" : revoked.Count > 0 ? string.Join(", ", revoked) : "none");
        return new HostVaultRulesApplied(written, removed, revoked, left);
    }

    // removes every read role, then every read policy, so a token signed in before reads nothing more; answers what it removed
    private static async Task<IReadOnlyList<string>> RemoveReadRulesAsync(HttpClient http, string token, string mount, CancellationToken cancel)
    {
        var removed = new List<string>();
        foreach (var name in await ListAsync(http, $"v1/auth/{mount}/certs", token, cancel))
            if (name.StartsWith(HostVaultRules.Prefix, StringComparison.Ordinal))
            {
                await HostVaultSetUp.SendAsync(http, HttpMethod.Delete, $"v1/auth/{mount}/certs/{name}", null, token, cancel);
                removed.Add(name);
            }
        foreach (var name in await ListAsync(http, "v1/sys/policies/acl", token, cancel))
            if (name.StartsWith(HostVaultRules.Prefix, StringComparison.Ordinal))
            {
                await HostVaultSetUp.SendAsync(http, HttpMethod.Delete, $"v1/sys/policies/acl/{name}", null, token, cancel);
                if (!removed.Contains(name)) removed.Add(name);
            }
        return removed;
    }

    // until when the read rules in the cluster stand, with the number of the policy they were written from; null when no host recorded it
    private static async Task<(long Sequence, DateTimeOffset Until)?> UntilAsync(HttpClient http, string token, CancellationToken cancel)
    {
        var held = await ReadAsync(http, $"v1/sys/policies/acl/{UntilPolicy}", token, cancel);
        if ((string?)held?["data"]?["policy"] is not { } text || UntilLine().Match(text) is not { Success: true } found) return null;
        return (long.Parse(found.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture),
            DateTimeOffset.Parse(found.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind));
    }

    // records until when the rules just written stand; a host whose part is older than the one already recorded does not shorten or lengthen it
    private static async Task KeepUntilAsync(HostVaultNodeSettings node, PublishedPolicy policy, HttpClient http, string token, CancellationToken cancel)
    {
        if (await UntilAsync(http, token, cancel) is { } held && (held.Sequence > policy.Sequence || (held.Sequence == policy.Sequence && held.Until >= policy.ExpiresAt)))
            return;
        var text = $"# The read rules of the zone '{node.Zone}', written from policy number {policy.Sequence}, stand until {policy.ExpiresAt.ToUniversalTime():O}.\n"
            + $"path \"sys/policies/acl/{UntilPolicy}\" {{\n  capabilities = [\"deny\"]\n}}\n";
        await HostVaultSetUp.SendAsync(http, HttpMethod.Put, $"v1/sys/policies/acl/{UntilPolicy}", new JsonObject { ["policy"] = text }, token, cancel);
    }

    // removes from the Raft cluster each server the zone's part no longer places; nothing when the part does not say which machines the zone has, or
    // does not place this one. Each removal is committed by a majority of the voters left after it, so a removal goes ahead only while the voters
    // left that answer now are a majority of them; the servers that do not answer go first, and the pass stops at the first removal it holds back
    // or that fails. Design: docs/vaults.md#a-node-that-leaves-the-zone
    private async Task<IReadOnlyList<string>> RemoveDepartedAsync(HostVaultNodeSettings node, SuiteCredential credential, PublishedPolicy policy, HttpClient http, string token,
        CancellationToken cancel)
    {
        if (policy.Policy.ZonesOrDefault.FirstOrDefault(z => z.Name == node.Zone) is not { Keeps.Provider: DbDataKit.Secrets.VaultKinds.OpenBao } zone) return [];
        // a zone that names no machine has one node on the console's machine; only that node's host, which sees no other in the policy either, knows its name
        IReadOnlyList<string> placed = zone.Keeps.Nodes.Count > 0 ? [.. zone.Keeps.Nodes.Select(n => n.Machine)]
            : node.First && node.Peers.Count == 0 ? [node.Node] : [];
        if (!placed.Contains(node.Node, StringComparer.OrdinalIgnoreCase)) return [];
        var servers = await RaftServersAsync(http, token, cancel);
        var departed = servers.Keys.Where(s => !placed.Contains(s, StringComparer.OrdinalIgnoreCase)).ToList();
        if (departed.Count == 0) return [];
        var answering = await AnsweringAsync(node, credential, servers.Keys, http, token, cancel);
        var removed = new List<string>();
        foreach (var server in departed.OrderBy(s => answering.Contains(s)).ThenBy(s => s, StringComparer.Ordinal))
        {
            // the configuration as the cluster has it now: the removal before this one is in it, and a server another host removed is skipped
            if (removed.Count > 0) servers = await RaftServersAsync(http, token, cancel);
            if (!servers.TryGetValue(server, out var voter)) continue;
            if (voter)
            {
                var left = servers.Where(s => s.Value && s.Key != server).Select(s => s.Key).ToList();
                var up = left.Count(answering.Contains);
                if (up * 2 <= left.Count)
                {
                    log.LogWarning("The host keeps the node {Node} in the OpenBao cluster of the zone {Zone} for now: policy number {Sequence} no longer places it there, "
                        + "but {Up} of the {Left} voters left after its removal answer and are up to date ({Answering}), which is no majority. The next pass tries again.",
                        server, node.Zone, policy.Sequence, up, left.Count, string.Join(", ", left.Where(answering.Contains)));
                    break;
                }
            }
            await HostVaultSetUp.SendAsync(http, HttpMethod.Post, "v1/sys/storage/raft/remove-peer", new JsonObject { ["server_id"] = server }, token, cancel);
            removed.Add(server);
            log.LogWarning("The host removed the node {Node} from the OpenBao cluster of the zone {Zone}: policy number {Sequence} no longer places it there.", server, node.Zone, policy.Sequence);
        }
        return removed;
    }

    // each server of the Raft configuration by its node id, and whether it votes
    private static async Task<Dictionary<string, bool>> RaftServersAsync(HttpClient http, string token, CancellationToken cancel)
    {
        var configuration = await HostVaultSetUp.SendAsync(http, HttpMethod.Get, "v1/sys/storage/raft/configuration", null, token, cancel);
        var servers = new Dictionary<string, bool>(StringComparer.Ordinal);
        foreach (var server in configuration["data"]?["config"]?["servers"] as JsonArray ?? [])
            if ((string?)server?["node_id"] is { } id) servers[id] = (bool?)server["voter"] ?? true;
        return servers;
    }

    // how long a node of the zone has to answer the reconciler's look at its health before the pass counts it as not answering
    private static readonly TimeSpan AnswerTimeout = TimeSpan.FromSeconds(5);

    // the servers that take part in the cluster now: the leader's autopilot calls each healthy, and each answers this host at its own address,
    // unsealed, with its node certificate, and has applied the Raft log as far as this host's node knows it committed, read now. The autopilot
    // alone still calls a node healthy for seconds after it stopped, this host alone can reach a node the leader cannot, and a node that answers
    // may not be receiving the leader's log yet, as just after a restart: the pass's own sign-in and writes are committed by then, so such a node
    // is behind. This host's own node answered the calls just made
    private async Task<HashSet<string>> AnsweringAsync(HostVaultNodeSettings node, SuiteCredential credential, IEnumerable<string> servers, HttpClient http, string token,
        CancellationToken cancel)
    {
        var state = await HostVaultSetUp.SendAsync(http, HttpMethod.Get, "v1/sys/storage/raft/autopilot/state", null, token, cancel);
        var health = (state["data"] as JsonObject ?? state)["servers"] as JsonObject ?? [];
        var others = servers.Where(s => s != node.Node && (bool?)health[s]?["healthy"] == true).ToList();
        var leader = await HostVaultSetUp.SendAsync(http, HttpMethod.Get, "v1/sys/leader", null, token, cancel);
        var committed = (long?)leader["raft_committed_index"] ?? throw new OpenBaoCallException("GET v1/sys/leader answered no raft_committed_index");
        var answers = await Task.WhenAll(others.Select(s => AnswersAsync(node with { Node = s, Address = s, Peers = [] }, credential, committed, cancel)));
        var answering = new HashSet<string>(StringComparer.Ordinal) { node.Node };
        for (var i = 0; i < others.Count; i++)
            if (answers[i]) answering.Add(others[i]);
        return answering;
    }

    // true when, within AnswerTimeout, the node answers its health unsealed and initialised, as the active node or a standby, and has applied
    // the Raft entry committed; a node the leader reaches gets there within a heartbeat
    private async Task<bool> AnswersAsync(HostVaultNodeSettings peer, SuiteCredential credential, long committed, CancellationToken cancel)
    {
        long? applied = null;
        try
        {
            using var presented = credential.WithKey();
            var intermediates = new System.Security.Cryptography.X509Certificates.X509Certificate2Collection(System.Security.Cryptography.X509Certificates.X509CertificateLoader.LoadCertificate(credential.Issuing.RawData));
            using var http = client(peer, presented, intermediates);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            timeout.CancelAfter(AnswerTimeout);
            using var answer = await http.GetAsync("v1/sys/health?standbyok=true&perfstandbyok=true", timeout.Token);
            if (answer.StatusCode != System.Net.HttpStatusCode.OK) return false;
            while (true)
            {
                applied = (long?)(await HostVaultSetUp.SendAsync(http, HttpMethod.Get, "v1/sys/leader", null, null, timeout.Token))["raft_applied_index"];
                if (applied >= committed) return true;
                await Task.Delay(AppliedPoll, timeout.Token);
            }
        }
        catch (Exception e) when (e is HttpRequestException or OpenBaoCallException or System.Security.Authentication.AuthenticationException
            || (e is OperationCanceledException && !cancel.IsCancellationRequested))
        {
            // recovery: a node that does not answer, or is behind, is counted as gone, which holds back any removal that would need its vote
            log.LogDebug(e, "The vault node {Node} of the zone {Zone} did not answer the reconciler with the log applied to entry {Committed} (applied: {Applied}): {Problem}",
                peer.Node, peer.Zone, committed, applied, e.Message);
            return false;
        }
    }

    // how often a node that answers but is behind the committed entry is asked again, within AnswerTimeout
    private static readonly TimeSpan AppliedPoll = TimeSpan.FromMilliseconds(200);

    [GeneratedRegex(@"written from policy number (\d+), stand until (\S+?)\.\n")]
    private static partial Regex UntilLine();

    // a refused sign-in or call is the node's refusal, a refused part the console's; the rest as any link classifies them
    private static DbDataKit.Monitoring.LinkFailure Classify(Exception e) => e switch
    {
        OpenBaoCallException { Status: 400 or 401 or 403 } => DbDataKit.Monitoring.LinkFailure.Refused,
        OpenBaoCallException or ArgumentException => DbDataKit.Monitoring.LinkFailure.Answer,
        SuiteTrustException trust => trust.Failure,
        _ => DbDataKit.Monitoring.LinkBook.Classify(e),
    };

    // a read that answers null when there is nothing at the path
    private static async Task<JsonObject?> ReadAsync(HttpClient http, string path, string token, CancellationToken cancel)
    {
        try { return await HostVaultSetUp.SendAsync(http, HttpMethod.Get, path, null, token, cancel); }
        catch (OpenBaoCallException e) when (e.Status == 404)
        {
            // recovery: nothing is kept at the path yet, so it is written
            return null;
        }
    }

    // the keys OpenBao lists at path; none when it answers 404, as it does for an empty list
    private static async Task<IReadOnlyList<string>> ListAsync(HttpClient http, string path, string token, CancellationToken cancel)
    {
        JsonObject answer;
        try { answer = await HostVaultSetUp.SendAsync(http, new HttpMethod("LIST"), path, null, token, cancel); }
        catch (OpenBaoCallException e) when (e.Status == 404)
        {
            // recovery: OpenBao answers an empty list with 404
            return [];
        }
        return answer["data"]?["keys"] is JsonArray keys ? [.. keys.Select(k => (string?)k).OfType<string>()] : [];
    }

    // the sign-in ends now rather than at its hour; a failure leaves it to end by itself
    private async Task RevokeAsync(HttpClient http, string token, HostVaultNodeSettings node)
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await HostVaultSetUp.SendAsync(http, HttpMethod.Post, "v1/auth/token/revoke-self", null, token, timeout.Token);
        }
        catch (Exception e) when (e is HttpRequestException or OpenBaoCallException or TaskCanceledException)
        {
            // recovery: the token ends with its sign-in's time limit
            log.LogDebug(e, "The reconciler could not revoke its sign-in at {Node}; it ends within {Ttl}: {Problem}", node.ApiAddress, HostVaultSetUp.SignInTtl, e.Message);
        }
    }
}
