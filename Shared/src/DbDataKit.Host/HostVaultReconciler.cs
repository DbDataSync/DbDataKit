using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using DbDataKit.Trust;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace DbDataKit.Host;

/// <summary>
/// The OpenBao rules of a zone, made from the zone's part of the signed policy: for each group a rule lets read secrets of the zone, an ACL policy that
/// reads those secrets in the zone's key-value engine and nothing else, and a certificate role of the same name that takes a certificate under the suite's
/// root naming a peer of that group. Every name starts with <see cref="Prefix"/>, so the rules the reconciler writes never touch the cluster's own
/// (<c>dbdatakit-nodes</c>, <c>dbdatakit-reconciler</c>). A group with no rule has no role, so its certificate does not sign in.
/// Design: docs/vaults.md#the-zones-rules
/// </summary>
/// <param name="Policies">Each policy's name and text (HCL).</param>
/// <param name="Roles">Each certificate role's name and settings.</param>
public sealed partial record HostVaultRules(IReadOnlyDictionary<string, string> Policies, IReadOnlyDictionary<string, JsonObject> Roles)
{
    /// <summary>The start of the name of every policy and role the reconciler writes: <c>dbdatakit-read-runner-eu</c>.</summary>
    public const string Prefix = "dbdatakit-read-";

    /// <summary>The name of the policy and the role of <paramref name="group"/>: <c>dbdatakit-read-runner-eu</c>, <c>dbdatakit-read-gateway</c> for every Gateway.</summary>
    public static string NameOf(PeerSelector group) => Prefix + group.Kind + (group.Group is { } g ? "-" + g : "");

    /// <summary>
    /// The rules of <paramref name="zone"/> from its part of the policy (<paramref name="part"/>, <c>reconciler/&lt;zone&gt;</c>): each rule that reads
    /// secrets grants its caller's group a read of those paths in <paramref name="mount"/> (a trailing <c>*</c> takes every path that starts so), and a
    /// role takes the group's certificates under <paramref name="rootPem"/>. A path that is not letters, digits, <c>. _ - /</c> with an optional trailing
    /// <c>*</c> is left out and named in <paramref name="skipped"/>, so no text of the policy reaches the cluster's rules unchecked.
    /// </summary>
    public static HostVaultRules From(PublishedPolicy part, string zone, string rootPem, string mount, out IReadOnlyList<string> skipped)
    {
        if (part.For != PolicyParts.KeyOf(SuiteName.Of(SuiteKinds.Reconciler, zone, "any")))
            throw new ArgumentException($"The policy is the part for {part.For ?? "the console"}, not the zone '{zone}''s reconciler.", nameof(part));
        var paths = new Dictionary<string, SortedSet<string>>(StringComparer.Ordinal);
        var groups = new Dictionary<string, PeerSelector>(StringComparer.Ordinal);
        var left = new List<string>();
        foreach (var rule in part.Policy.Rules)
        {
            if (rule.ReadSecrets is not { } secrets) continue;
            var name = NameOf(rule.Caller);
            groups[name] = rule.Caller;
            var kept = paths.TryGetValue(name, out var set) ? set : paths[name] = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var path in secrets)
                if (SecretPath().IsMatch(path) && !path.Split('/').Contains("..")) kept.Add(path);
                else left.Add($"{path} (for {rule.Caller})");
        }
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
                ["certificate"] = rootPem,
                ["allowed_uri_sans"] = UriOf(groups[name]),
                ["token_policies"] = name,
                ["token_no_default_policy"] = true,
                ["token_ttl"] = HostVaultSetUp.SignInTtl,
                ["token_max_ttl"] = HostVaultSetUp.SignInTtl,
            };
        }
        return new HostVaultRules(policies, roles);
    }

    // the URI names of a group's certificates: dbdatakit:runner:eu:* for one group, dbdatakit:gateway:* for every group of the kind
    private static string UriOf(PeerSelector group)
    {
        const string any = "any";
        return group.Group is { } g ? SuiteName.Of(group.Kind, g, any).ToString()[..^any.Length] + "*" : $"{SuiteName.Scheme}:{group.Kind}:*";
    }

    [GeneratedRegex(@"^(\*|[A-Za-z0-9._-]+(/[A-Za-z0-9._-]+)*(/\*|\*)?)$")]
    private static partial Regex SecretPath();
}

/// <summary>What one pass of the reconciler changed in the cluster: the policies and roles written or changed, and those removed.</summary>
public sealed record HostVaultRulesApplied(IReadOnlyList<string> Written, IReadOnlyList<string> Removed);

/// <summary>
/// The zone's reconciler on the host of a machine that holds one of its nodes: every <see cref="Interval"/> it fetches the zone's part of the signed policy
/// with the reconciler's certificate (<see cref="SuiteTrustKeeper.ZonePartAsync"/>), signs in to its node under the role <c>dbdatakit-reconciler</c> with
/// that certificate and the issuing certificate beside it, writes each reading group's policy and certificate role (<see cref="HostVaultRules"/>), removes
/// the ones the policy no longer names, and ends its sign-in. Each host of the zone does the same; writing the same rules twice changes nothing.
/// A failure is logged and tried again at the next look; the cluster keeps the rules it was given last.
/// Design: docs/vaults.md#the-zones-rules
/// </summary>
/// <param name="secrets">Where the host keeps the reconciler's certificate and key.</param>
/// <param name="part">Fetches the zone's part of the policy with the reconciler's credential.</param>
/// <param name="client">A client of the node's API that takes only the node's own certificate and presents the given one with its issuing certificate.</param>
/// <param name="clock">The clock.</param>
/// <param name="log">Where changes and failures are written; never a token.</param>
public sealed class HostVaultReconciler(HostVaultSecrets secrets, Func<SuiteCredential, CancellationToken, Task<PublishedPolicy>> part,
    Func<HostVaultNodeSettings, System.Security.Cryptography.X509Certificates.X509Certificate2, System.Security.Cryptography.X509Certificates.X509Certificate2Collection, HttpClient> client,
    TimeProvider? clock = null, ILogger? log = null)
{
    /// <summary>How often the reconciler writes the zone's rules: as often as the host fetches the policy.</summary>
    public static readonly TimeSpan Interval = SuiteTrustKeeper.Interval;

    private readonly TimeProvider clock = clock ?? TimeProvider.System;
    private readonly ILogger log = log ?? NullLogger.Instance;
    private DateTimeOffset lookedAt = DateTimeOffset.MinValue;

    /// <summary>
    /// One pass, when <see cref="Interval"/> has passed since the last or <paramref name="now"/> asks for one; what it changed, or null when it did not run
    /// or failed (the log says why).
    /// </summary>
    public async Task<HostVaultRulesApplied?> LookAsync(HostVaultNodeSettings node, CancellationToken cancel, bool now = false)
    {
        var at = clock.GetUtcNow();
        if (!now && at - lookedAt < Interval) return null;
        lookedAt = at;
        using var credential = secrets.ReconcilerCredential();
        if (credential is null)
        {
            log.LogDebug("The host holds no certificate of the zone {Zone}'s reconciler yet, so it writes none of the cluster's rules.", node.Zone);
            return null;
        }
        try { return await ApplyAsync(node, credential, cancel); }
        catch (Exception e) when (e is HttpRequestException or OpenBaoCallException or SuiteTrustException or ArgumentException
            || (e is TaskCanceledException && !cancel.IsCancellationRequested))
        {
            // retry: the next look writes the rules again; the cluster keeps the rules it was given last
            log.LogWarning(e, "The host could not write the OpenBao rules of the zone {Zone} from the policy: {Problem}", node.Zone, e.Message);
            return null;
        }
    }

    private async Task<HostVaultRulesApplied> ApplyAsync(HostVaultNodeSettings node, SuiteCredential credential, CancellationToken cancel)
    {
        var policy = await part(credential, cancel);
        var rules = HostVaultRules.From(policy, node.Zone, credential.Root.ExportCertificatePem(), DbDataKit.Connections.VaultSpec.DefaultMount, out var skipped);
        foreach (var path in skipped) log.LogWarning("The OpenBao rules of the zone {Zone} leave out the secret {Path}: a path is letters, digits, . _ - and /, with a trailing * at most.", node.Zone, path);
        using var presented = credential.WithKey();
        var intermediates = new System.Security.Cryptography.X509Certificates.X509Certificate2Collection(System.Security.Cryptography.X509Certificates.X509CertificateLoader.LoadCertificate(credential.Issuing.RawData));
        using var http = client(node, presented, intermediates);
        var mount = TrustZoneVault.CertificateMount;
        var login = await HostVaultSetUp.SendAsync(http, HttpMethod.Post, $"v1/auth/{mount}/login", new JsonObject { ["name"] = TrustZoneVault.ReconcilerRole }, null, cancel);
        var token = (string?)login["auth"]?["client_token"] ?? throw new OpenBaoCallException("the certificate sign-in answered no token");
        try
        {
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
            if (written.Count > 0 || removed.Count > 0)
                log.LogInformation("The host wrote the OpenBao rules of the zone {Zone} from policy number {Sequence}: written {Written}; removed {Removed}.", node.Zone,
                    policy.Sequence, written.Count > 0 ? string.Join(", ", written) : "none", removed.Count > 0 ? string.Join(", ", removed) : "none");
            return new HostVaultRulesApplied(written, removed);
        }
        finally
        {
            await RevokeAsync(http, token, node);
        }
    }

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
