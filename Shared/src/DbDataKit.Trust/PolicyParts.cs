namespace DbDataKit.Trust;

/// <summary>The part of the policy one group of peers is sent: what it says, the certificates it lists and the proxies it names.</summary>
/// <param name="Policy">The zones, rules and staleness ceiling of the part.</param>
/// <param name="Revoked">The revoked certificates of the peers the part names.</param>
/// <param name="Certificates">The issued certificates of the peers the part names.</param>
/// <param name="Proxies">The ODBC proxies the part names.</param>
public sealed record PolicyPart(TrustPolicy Policy, IReadOnlyList<RevokedCertificate> Revoked, IReadOnlyList<IssuedCertificate> Certificates, IReadOnlyList<JoinedProxy> Proxies)
{
    /// <summary>The role ceilings of the peers the part is for, by name (<see cref="PublishedPolicy.Ceilings"/>): a group's part holds only its own peers'.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> Ceilings { get; init; } = new Dictionary<string, IReadOnlyList<string>>();
}

/// <summary>
/// The part of the policy each peer is sent: a peer holds only what concerns its zones, so a peer of one DbDataKit security zone learns no rule,
/// certificate or secret name of another zone unless a rule of its own names that zone's group. The console holds the whole policy; every other peer
/// holds the part for its group (<c>runner/eu</c>), and a machine's host the part for hosts (<c>host</c>).
/// <list type="bullet">
/// <item>A group's part keeps the zones its group is in, the rules that name its group (as the caller, the service called or the proxy), for a proxy
/// also the rules that read a source through any proxy whose caller shares a zone with it, the certificates and proxies of the groups those zones and
/// rules name, the certificates of the console and the hosts, and the vault nodes of its zones. Its staleness ceiling is the group's own
/// (<see cref="TrustPolicy.StaleDaysOf"/>).</item>
/// <item>A call rule may cross zones, so a rule that names a group of another zone, or every group of a kind (<c>runner</c>), brings those groups'
/// certificates into the part.</item>
/// <item>The hosts' part keeps each zone's name and vault, which tell a host the vault nodes it runs, and no group, secret or rule; and the
/// certificates of the console, the hosts and the vault nodes.</item>
/// <item>A zone's reconciler (<c>reconciler/work</c>) holds the zone with its groups and secrets, each rule that reads a secret for a group of the zone
/// with only the secrets the zone holds, the certificates of the console, the hosts and the zone's vault nodes and reconcilers, and the revoked
/// certificates of those and of the groups that read the zone's secrets: what it writes the cluster's rules and revocation list from.</item>
/// <item>A policy that names no zones has one zone that holds everything, so a group's part keeps all of it but the other groups' own ceilings.</item>
/// </list>
/// Design: docs/suite-trust.md#each-peers-part-of-the-policy
/// </summary>
public static class PolicyParts
{
    /// <summary>The key of the hosts' part.</summary>
    public const string Hosts = SuiteKinds.Host;

    /// <summary>
    /// The part <paramref name="name"/> is sent: <c>kind/group</c> (<c>kind</c> for a peer with no group), <see cref="Hosts"/> for a host; null for the
    /// console, which holds the whole policy.
    /// </summary>
    public static string? KeyOf(SuiteName name) => KeyOf(name.Kind, name.Group);

    /// <summary>The part a peer of <paramref name="kind"/> in <paramref name="group"/> (none: null or empty) is sent, as <see cref="KeyOf(SuiteName)"/>.</summary>
    public static string? KeyOf(string kind, string? group) => kind switch
    {
        SuiteKinds.Console => null,
        SuiteKinds.Host => Hosts,
        _ => new PeerSelector(kind, string.IsNullOrEmpty(group) ? null : group).ToString(),
    };

    /// <summary>
    /// The part for <paramref name="key"/> (<see cref="KeyOf(SuiteName)"/>) of the policy and the lists the signer signs with it; of
    /// <paramref name="ceilings"/> (the peers' role ceilings by name) the part keeps those of the peers it is for.
    /// </summary>
    public static PolicyPart For(string key, TrustPolicy policy, IReadOnlyList<RevokedCertificate> revoked, IReadOnlyList<IssuedCertificate> certificates,
        IReadOnlyList<JoinedProxy> proxies, IReadOnlyDictionary<string, IReadOnlyList<string>>? ceilings = null)
    {
        var own = (ceilings ?? new Dictionary<string, IReadOnlyList<string>>()).Where(c => SuiteName.Parse(c.Key) is { } name && KeyOf(name) == key)
            .ToDictionary(c => c.Key, c => c.Value, StringComparer.Ordinal);
        return Part(key, policy, revoked, certificates, proxies) with { Ceilings = own };
    }

    private static PolicyPart Part(string key, TrustPolicy policy, IReadOnlyList<RevokedCertificate> revoked, IReadOnlyList<IssuedCertificate> certificates,
        IReadOnlyList<JoinedProxy> proxies)
    {
        if (key == Hosts)
        {
            var zones = policy.Zones.Select(z => z with { Groups = [], Secrets = [], CopyTo = [] }).ToList();
            bool Kept(string kind) => kind is SuiteKinds.Console or SuiteKinds.Host or SuiteKinds.Vault;
            return new PolicyPart(new TrustPolicy([]) { Zones = zones, DefaultVault = policy.DefaultVault, StaleDays = policy.StaleDays },
                [.. revoked.Where(r => SuiteName.Parse(r.Name) is { } n && Kept(n.Kind))], [.. certificates.Where(c => Kept(c.Kind))], []);
        }
        var self = PeerSelector.Parse(key, out var problem) ?? throw new ArgumentException($"'{key}' is not a part of the policy: {problem}.", nameof(key));
        if (self.Kind == SuiteKinds.Reconciler) return ForZone(self, policy, revoked, certificates);
        var own = new TrustPolicy(policy.Rules) { Zones = policy.Zones, DefaultVault = policy.DefaultVault, StaleDays = policy.StaleDaysOf(self) };
        if (policy.Zones.Count == 0) return new PolicyPart(own, revoked, certificates, proxies);

        var mine = policy.Zones.Where(z => z.Has(self)).ToList();
        // a rule that reads a source through any proxy reaches a proxy's part only when its caller shares a zone with the proxy
        var rules = policy.Rules.Where(r => Names(r.Caller, self) || (r.Call is { } call && Names(call, self)) || (r.Proxy is { } proxy && Names(proxy, self))
            || (r.ReadSource is not null && r.Proxy is null && self.Kind == SuiteKinds.Proxy && mine.Any(z => z.Has(r.Caller)))).ToList();
        var groups = mine.SelectMany(z => z.Groups).Concat(rules.SelectMany(r => new[] { r.Caller, r.Call, r.Proxy }.OfType<PeerSelector>())).Append(self).Distinct().ToList();
        var zoneNames = mine.Select(z => z.Name).ToHashSet(StringComparer.Ordinal);
        bool Listed(string kind, string? group) =>
            kind is SuiteKinds.Console or SuiteKinds.Host
            || (kind == SuiteKinds.Vault && group is not null && zoneNames.Contains(group))
            || groups.Any(g => g.Kind == kind && (g.Group is null || g.Group == group));
        return new PolicyPart(new TrustPolicy(rules) { Zones = mine, StaleDays = own.StaleDays },
            [.. revoked.Where(r => SuiteName.Parse(r.Name) is { } n && Listed(n.Kind, n.Group))],
            [.. certificates.Where(c => Listed(c.Kind, c.Group))],
            [.. proxies.Where(p => Listed(SuiteKinds.Proxy, p.Group))]);
    }

    // a zone's reconciler: the zone with its groups and secrets, and each rule that reads a secret for a group of the zone, with only the secrets the
    // zone holds; the certificates of the console, the hosts, and the zone's vault nodes and reconcilers, and the revoked ones of the zone's groups and
    // of the rules' callers. A policy that names no zones has one,
    // which holds every secret and every rule that reads one.
    private static PolicyPart ForZone(PeerSelector self, TrustPolicy policy, IReadOnlyList<RevokedCertificate> revoked, IReadOnlyList<IssuedCertificate> certificates)
    {
        if (self.Group is not { } name) throw new ArgumentException("A reconciler's part of the policy names its zone (reconciler/<zone>).", nameof(self));
        var zone = policy.ZonesOrDefault.FirstOrDefault(z => z.Name == name);
        var zones = zone is null || policy.Zones.Count == 0 ? [] : new List<TrustZone> { zone with { CopyTo = [] } };
        var rules = zone is null ? [] : policy.Rules
            .Where(r => r.ReadSecrets is not null && (policy.Zones.Count == 0 || zone.Groups.Any(g => Names(r.Caller, g) || Names(g, r.Caller))))
            .Select(r => r with { ReadSecrets = [.. r.ReadSecrets!.Where(zone.Holds)] }).Where(r => r.ReadSecrets!.Count > 0).ToList();
        bool Kept(string kind, string? group) => kind is SuiteKinds.Console or SuiteKinds.Host || (kind is SuiteKinds.Vault or SuiteKinds.Reconciler && group == name);
        // the revoked certificates of the groups that may sign in to the zone's vault too: the reconciler writes them into the vault's own revocation list
        var readers = (zone?.Groups ?? []).Concat(rules.Select(r => r.Caller)).ToList();
        bool Reads(string kind, string? group) => readers.Any(g => Names(g, new PeerSelector(kind, group)));
        return new PolicyPart(new TrustPolicy(rules) { Zones = zones, DefaultVault = policy.Zones.Count == 0 ? policy.DefaultVault : null, StaleDays = policy.StaleDays },
            [.. revoked.Where(r => SuiteName.Parse(r.Name) is { } n && (Kept(n.Kind, n.Group) || Reads(n.Kind, n.Group)))], [.. certificates.Where(c => Kept(c.Kind, c.Group))], []);
    }

    // whether a rule's selector names the group: the same kind, and the group itself or every group of the kind
    private static bool Names(PeerSelector selector, PeerSelector group) => selector.Kind == group.Kind && (selector.Group is null || selector.Group == group.Group);
}
