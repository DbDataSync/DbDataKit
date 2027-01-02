using System.Text.Json.Serialization;
using DbDataKit.Config.Yaml;

namespace DbDataKit.Trust;

/// <summary>A policy file that cannot be used; the message names the file, the line and what is wrong.</summary>
public sealed class TrustPolicyException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Which peers a rule is about: a kind, and a group or any group. Written <c>runner/eu</c>, <c>runner</c> or <c>runner/*</c> (any group).
/// </summary>
/// <param name="Kind">One of <see cref="SuiteKinds.All"/>.</param>
/// <param name="Group">The group; null for any.</param>
public sealed record PeerSelector(string Kind, string? Group)
{
    public bool Matches(SuiteName name) => Matches(name.Kind, name.Group);

    /// <summary>Whether the selector takes a peer of <paramref name="kind"/> in <paramref name="group"/> (null: a peer in no group).</summary>
    public bool Matches(string kind, string? group) => kind == Kind && (Group is null || Group == group);

    public override string ToString() => Group is null ? Kind : Kind + "/" + Group;

    /// <summary>The selector in <paramref name="text"/>, or null with <paramref name="problem"/> saying why not.</summary>
    public static PeerSelector? Parse(string text, out string? problem)
    {
        var slash = text.IndexOf('/');
        var kind = slash < 0 ? text : text[..slash];
        var group = slash < 0 ? null : text[(slash + 1)..];
        problem = !SuiteKinds.All.Contains(kind) ? $"'{kind}' is not a kind of the suite's peers ({string.Join(", ", SuiteKinds.All)})"
            : group is { Length: 0 } ? "a group is written after the slash, or * for any group"
            : group is not null && !SuiteKinds.Grouped(kind) ? $"a {kind} is in no group, so it is written '{kind}' alone"
            : group is not null && group != "*" && !SuiteName.IsGroup(group) ? $"'{group}' is not a group name (letters, digits and . _ -)"
            : null;
        return problem is null ? new PeerSelector(kind, group is null or "*" ? null : group) : null;
    }
}

/// <summary>
/// One rule of the trust policy: the peers it is about (<see cref="Caller"/>) and what they may do, exactly one of calling a service
/// (<see cref="Call"/>, in <see cref="Areas"/> or any area), reading a source through an ODBC proxy (<see cref="ReadSource"/>, through
/// <see cref="Proxy"/> or any proxy), or reading secrets (<see cref="ReadSecrets"/>: paths, a trailing <c>*</c> takes every path that starts so).
/// </summary>
/// <param name="Caller">The peers the rule is about.</param>
/// <param name="Call">The service they may call; null when the rule is of another sort.</param>
/// <param name="Areas">The areas of that service they may call; null for every area.</param>
/// <param name="ReadSource">The proxy source they may read; null when the rule is of another sort.</param>
/// <param name="Proxy">The proxies the source may be read through; null for any.</param>
/// <param name="ReadSecrets">The secrets they may read; null when the rule is of another sort.</param>
/// <param name="Line">The line of the rule in its file, for messages; 0 when it came from a bundle.</param>
public sealed record TrustRule(
    [property: JsonConverter(typeof(SelectorJson))] PeerSelector Caller,
    [property: JsonConverter(typeof(SelectorJson))] PeerSelector? Call = null,
    IReadOnlyList<string>? Areas = null,
    string? ReadSource = null,
    [property: JsonConverter(typeof(SelectorJson))] PeerSelector? Proxy = null,
    IReadOnlyList<string>? ReadSecrets = null,
    [property: JsonIgnore] int Line = 0);

/// <summary>
/// A zone of the policy: the groups that belong to it, the secrets its vault holds (paths, a trailing <c>*</c> takes every path that starts so), and
/// the zones it may copy secrets to (none unless named).
/// </summary>
/// <param name="Name">The zone's name; a vault node's certificate names it as its group.</param>
/// <param name="Groups">The groups of the zone, each a kind and a group (<c>runner/eu</c>).</param>
/// <param name="Secrets">The secrets the zone's vault holds.</param>
/// <param name="CopyTo">The zones this zone may copy secrets to.</param>
/// <param name="Line">The line of the zone in its file, for messages; 0 when it came from a published policy.</param>
/// <param name="Vault">Where the zone keeps its secrets; null only for the one zone of a policy that names no zones and no <c>vault:</c>, which has no node yet.</param>
public sealed record TrustZone(
    string Name,
    [property: JsonConverter(typeof(SelectorListJson))] IReadOnlyList<PeerSelector> Groups,
    IReadOnlyList<string> Secrets,
    IReadOnlyList<string> CopyTo,
    [property: JsonIgnore] int Line = 0,
    TrustZoneVault? Vault = null)
{
    /// <summary>Where the zone keeps its secrets: OpenBao with no node when the policy names none.</summary>
    [JsonIgnore]
    public TrustZoneVault Keeps => Vault ?? TrustZoneVault.Unplaced;

    /// <summary>Whether the zone holds the secrets <paramref name="path"/> names (a path, or a pattern with a trailing <c>*</c>).</summary>
    public bool Holds(string path) => Secrets.Any(p => p.EndsWith('*') ? path.TrimEnd('*').StartsWith(p[..^1], StringComparison.Ordinal) : !path.EndsWith('*') && p == path);

    public bool Has(PeerSelector group) => Groups.Any(g => g == group);
}

/// <summary>
/// The vault a zone keeps its secrets in (<c>vault:</c> of a zone): an OpenBao cluster the suite runs (<see cref="Secrets.VaultKinds.OpenBao"/>), on
/// the machines <see cref="Nodes"/> names, or a vault the customer runs (<see cref="Secrets.VaultKinds.HashiCorpVault"/>,
/// <see cref="Secrets.VaultKinds.AzureKeyVault"/>), which names no node. The policy names the machine of every OpenBao node: no node runs anywhere
/// the policy does not name.
/// Design: docs/vaults.md#a-zones-vault
/// </summary>
/// <param name="Provider">One of <see cref="Secrets.VaultKinds.All"/>.</param>
/// <param name="Nodes">The OpenBao nodes, each on a machine of its own; empty for another provider.</param>
public sealed record TrustZoneVault(string Provider, IReadOnlyList<TrustVaultNode> Nodes)
{
    /// <summary>The vault of the one zone of a policy that names no zones and no <c>vault:</c>: OpenBao, with no node on any machine yet.</summary>
    public static TrustZoneVault Unplaced { get; } = new(Secrets.VaultKinds.OpenBao, []);

    /// <summary>The port of OpenBao's API on a node's machine, where services read and the nodes forward requests.</summary>
    public const int ApiPort = 8200;

    /// <summary>The port of OpenBao's cluster traffic between the nodes of a zone (Raft and request forwarding).</summary>
    public const int ClusterPort = 8201;

    /// <summary>The mount of OpenBao's certificate sign-in, where the suite's services and the zone's nodes sign in with their suite certificates.</summary>
    public const string CertificateMount = "cert";

    /// <summary>
    /// The role and the policy of the certificate sign-in that the zone's own nodes use: the host that sets the cluster up makes both, for the
    /// certificates whose suite name is a node of the zone.
    /// </summary>
    public const string NodesRole = "dbdatakit-nodes";

    /// <summary>The URI name of the certificates the <see cref="NodesRole"/> takes: every node of <paramref name="zone"/> in the trust domain <paramref name="domain"/>.</summary>
    public static string NodesOf(string domain, string zone) => AnyInstance(domain, SuiteKinds.Vault, zone);

    /// <summary>
    /// The pattern of OpenBao's <c>allowed_uri_sans</c> that takes every instance of <paramref name="kind"/> in <paramref name="group"/> (every group when
    /// null) of the trust domain <paramref name="domain"/>: <c>spiffe://suite.example.com/runner/eu/*</c>. The group is checked as a group of a suite name,
    /// so the pattern cannot be widened by it.
    /// </summary>
    public static string AnyInstance(string domain, string kind, string? group)
    {
        const string any = "any";
        if (group is null && SuiteKinds.Grouped(kind)) return SuiteName.Of(domain, kind, "g", any).ToString()[..^("g/".Length + any.Length)] + "*";
        return SuiteName.Of(domain, kind, group, any).ToString()[..^any.Length] + "*";
    }

    /// <summary>
    /// The role and the policy of the certificate sign-in that writes the cluster's rules: the cluster's ACL policies and the certificate roles of
    /// its sign-in, nothing else. The host that sets the cluster up makes both; they take a certificate of the kind
    /// <see cref="SuiteKinds.Reconciler"/> for the zone, which is not the node's own.
    /// Design: docs/vaults.md#what-a-node-may-do-when-it-signs-in
    /// </summary>
    public const string ReconcilerRole = "dbdatakit-reconciler";

    /// <summary>
    /// The name of the revocation list of the certificate sign-in (<c>auth/cert/crls/dbdatakit</c>): the serials of the suite certificates the signed
    /// policy lists as revoked, which the zone's reconciler writes at each pass and the sign-in refuses at every role.
    /// Design: docs/vaults.md#the-zones-rules
    /// </summary>
    public const string RevocationList = "dbdatakit";

    /// <summary>The URI name of the certificates the <see cref="ReconcilerRole"/> takes: a reconciler of <paramref name="zone"/> on any machine.</summary>
    public static string ReconcilersOf(string domain, string zone) => AnyInstance(domain, SuiteKinds.Reconciler, zone);


    /// <summary>The voters a cluster may have: Raft accepts writes while a majority is up, so three survive one lost machine and five survive two.</summary>
    public static readonly IReadOnlyList<int> VoterCounts = [1, 3, 5];

    /// <summary>Whether the suite runs this vault (OpenBao), so its nodes are machines of the suite.</summary>
    [JsonIgnore]
    public bool RunBySuite => Provider == Secrets.VaultKinds.OpenBao;

    /// <summary>
    /// Whether <paramref name="node"/> is the cluster's first node: the zone's first voting node. Its host is given the cluster's seal key by the
    /// signer and initialises the cluster; the other nodes join it.
    /// </summary>
    public bool IsFirst(TrustVaultNode node) =>
        string.Equals(Nodes.FirstOrDefault(n => n.Voter)?.Machine, node.Machine, StringComparison.OrdinalIgnoreCase);
}

/// <summary>An OpenBao node of a zone: the machine whose host runs it, by the name the console knows the machine by, and whether it votes.</summary>
/// <param name="Machine">The machine's name, as it joined the console (<c>runner-1.example.com</c>); also the node's name in its cluster.</param>
/// <param name="Voter">False for a node that keeps a copy and answers reads but does not vote.</param>
public sealed record TrustVaultNode(string Machine, bool Voter = true);

/// <summary>
/// The trust policy (<c>trust-policy/1</c>): what each peer may do on another, in the file <c>trust-policy.yaml</c> of the console's configuration
/// repository. The console reads it, and publishes it to every peer signed (<see cref="PublishedPolicy"/>); each peer decides by its local copy. Nothing is
/// allowed that no rule allows, except that the console may call every peer (it manages them) and every peer may call the console (to renew its
/// certificate and fetch the policy). When the policy names zones, a rule that reads a secret or a source names its caller's group, and grants only
/// what a zone of that group holds: a rule outside the group's zones is refused when the policy is read, naming its line.
/// <code>
/// schema: trust-policy/1
/// stale_days: 7                  # a peer whose copy is older refuses secret reads, source reads and calls from peers
/// # vault:                       # a policy that names no zones names its one zone's vault here, in the form of a zone's
/// groups:
///   gateway/dmz:
///     stale_days: 2              # a group's own ceiling, in place of stale_days
/// zones:
///   - name: work
///     groups: [runner/eu, gateway/main, proxy/windows]
///     secrets: [connections/erp/*]
///     copy_to: []                # the zones it may copy secrets to; none by default
///     vault:                     # where its secrets are kept
///       provider: openbao        # or hashicorp-vault, azure-key-vault (the customer's own)
///       nodes:                   # OpenBao's machines: one, three or five voters; an openbao zone names at least one
///         - machine: runner-1.example.com
///         - machine: runner-2.example.com
///         - machine: runner-3.example.com
/// rules:
///   - caller: runner/eu          # the Runners of group eu
///     call: gateway/main         # may call the Gateways of group main
///     areas: [flight]            # on their Flight listener only
///   - caller: runner/eu
///     read_source: erp           # may read the source erp
///     proxy: proxy/windows       # through the proxies of group windows
///   - caller: gateway            # every Gateway
///     read_secrets: [connections/erp/*]
/// </code>
/// Design: docs/suite-trust.md#the-policy
/// </summary>
public sealed record TrustPolicy(IReadOnlyList<TrustRule> Rules)
{
    public const string Schema = "trust-policy/1";
    public const string FileName = "trust-policy.yaml";

    /// <summary>How many days old a peer's copy of the policy may be before it refuses secret reads, source reads and calls from peers, unless the policy says.</summary>
    public const int DefaultStaleDays = 7;

    /// <summary>The longest staleness ceiling: a peer's certificate's life, past which a peer cut off from the console cannot renew anyway.</summary>
    public const int MaxStaleDays = 30;

    /// <summary>The policy with no rules: only the console's calls and the calls to the console.</summary>
    public static TrustPolicy Empty { get; } = new([]);

    /// <summary>The zones; none for an install with one zone, which holds everything.</summary>
    public IReadOnlyList<TrustZone> Zones { get; init; } = [];

    /// <summary>The name of the one zone of a policy that names none.</summary>
    public const string DefaultZone = "main";

    /// <summary>
    /// The vault of the one zone of a policy that names no zones (<c>vault:</c> at the top of the file); null when the policy names zones, or names
    /// none and no vault yet, when no node runs. Setup writes the console's machine here.
    /// </summary>
    public TrustZoneVault? DefaultVault { get; init; }

    /// <summary>The zones, or for a policy that names none its one zone, <see cref="DefaultZone"/>, which holds every secret in <see cref="DefaultVault"/>.</summary>
    public IReadOnlyList<TrustZone> ZonesOrDefault => Zones.Count > 0 ? Zones : [new TrustZone(DefaultZone, [], ["*"], [], Vault: DefaultVault)];

    /// <summary>
    /// The zone whose OpenBao node the policy places on <paramref name="machine"/> (a machine's name as it joined the console), and that node; null when
    /// it names no node there. Only the machines the policy names hold a node, the console's own included, and a machine holds the node of one zone at
    /// most: the policy refuses a machine named by two zones.
    /// Design: docs/vaults.md#a-zones-vault
    /// </summary>
    public (TrustZone Zone, TrustVaultNode Node)? VaultNodeOn(string machine)
    {
        foreach (var zone in ZonesOrDefault)
            if (zone.Keeps is { RunBySuite: true } vault && vault.Nodes.FirstOrDefault(n => string.Equals(n.Machine, machine, StringComparison.OrdinalIgnoreCase)) is { } node)
                return (zone, node);
        return null;
    }

    /// <summary>How many days old a peer's copy may be before it refuses secret reads, source reads and calls from peers.</summary>
    public int StaleDays { get; init; } = DefaultStaleDays;

    /// <summary>The staleness ceilings of the groups that set their own (<c>groups: &lt;kind/group&gt;: stale_days:</c>), by <c>kind/group</c>.</summary>
    public IReadOnlyDictionary<string, int> GroupStaleDays { get; init; } = new Dictionary<string, int>();

    /// <summary>The staleness ceiling of the peers of <paramref name="group"/>: the group's own, or <see cref="StaleDays"/>.</summary>
    public int StaleDaysOf(PeerSelector group) => GroupStaleDays.TryGetValue(group.ToString(), out var days) ? days : StaleDays;

    private static readonly string[] Keys = ["schema", "stale_days", "vault", "groups", "zones", "rules"];

    /// <summary>The key a signed policy lists the peers' role ceilings under, which a policy's text may not hold (<see cref="PublishedPolicy.Ceilings"/>).</summary>
    public const string CeilingsKey = "ceilings";
    private static readonly string[] GroupKeys = ["stale_days"];
    private static readonly string[] RuleKeys = ["caller", "call", "areas", "read_source", "proxy", "read_secrets"];
    private static readonly string[] ZoneKeys = ["name", "groups", "secrets", "copy_to", "vault"];
    private static readonly string[] VaultKeys = ["provider", "nodes"];
    private static readonly string[] NodeKeys = ["machine", "voter"];

    /// <summary>Whether <paramref name="caller"/> may call <paramref name="service"/> in <paramref name="area"/> (null: the service as a whole).</summary>
    public bool MayCall(SuiteName caller, SuiteName service, string? area = null) => MayCall(caller.Kind, caller.Group, service.Kind, service.Group, area);

    /// <summary>Whether a peer of <paramref name="callerKind"/> in <paramref name="callerGroup"/> may call one of <paramref name="serviceKind"/> in
    /// <paramref name="serviceGroup"/> in <paramref name="area"/> (null: the service as a whole): what a screen asks of two groups.</summary>
    public bool MayCall(string callerKind, string? callerGroup, string serviceKind, string? serviceGroup, string? area = null) =>
        callerKind == SuiteKinds.Console || serviceKind == SuiteKinds.Console
        || Rules.Any(r => r.Call is { } call && r.Caller.Matches(callerKind, callerGroup) && call.Matches(serviceKind, serviceGroup) && (r.Areas is null || (area is not null && r.Areas.Contains(area))));

    /// <summary>Whether <paramref name="caller"/> may read <paramref name="source"/> through the proxy <paramref name="proxy"/>: only a server
    /// (<see cref="SuiteKinds.Servers"/>) reads a source, whatever a rule says, so a published policy that carries another caller's rule grants nothing.</summary>
    public bool MayReadSource(SuiteName caller, SuiteName proxy, string source) =>
        SuiteKinds.IsServer(caller.Kind) && Rules.Any(r => r.ReadSource == source && r.Caller.Matches(caller) && (r.Proxy is null || r.Proxy.Matches(proxy)));

    /// <summary>Whether <paramref name="caller"/> may read the secret at <paramref name="path"/>: only a server (<see cref="SuiteKinds.Servers"/>)
    /// reads a secret, whatever a rule says.</summary>
    public bool MayReadSecret(SuiteName caller, string path) =>
        SuiteKinds.IsServer(caller.Kind) && Rules.Any(r => r.ReadSecrets is { } paths && r.Caller.Matches(caller) && paths.Any(p => p.EndsWith('*') ? path.StartsWith(p[..^1], StringComparison.Ordinal) : p == path));

    /// <summary>
    /// Whether <paramref name="caller"/> may read the secret at <paramref name="path"/> from the vault of <paramref name="zone"/>: a rule grants it
    /// (<see cref="MayReadSecret"/>) and, when the policy names zones, the zone has the caller's group and holds the path.
    /// </summary>
    public bool MayReadSecretFrom(SuiteName caller, string zone, string path) =>
        MayReadSecret(caller, path)
        && (Zones.Count == 0 || Zones.Any(z => z.Name == zone && caller.Group is { } group && z.Has(new PeerSelector(caller.Kind, group)) && z.Holds(path)));

    /// <summary>Reads the policy in <paramref name="text"/>, from the file <paramref name="file"/> (for messages); throws <see cref="TrustPolicyException"/> naming the file and line.</summary>
    public static TrustPolicy Read(string text, string file)
    {
        var diagnostics = new List<ConfigDiagnostic>();
        var node = StrictYamlReader.Read(text.TrimStart('\uFEFF'), file, diagnostics);
        if (diagnostics.Count > 0) throw new TrustPolicyException($"The trust policy '{file}' is not valid YAML: {diagnostics[0]}");
        if (node is not YamlMapping map) throw new TrustPolicyException($"The trust policy '{file}' is empty; it starts with 'schema: {Schema}'.");
        var schema = (map.Get("schema") as YamlScalar)?.Value;
        if (schema != Schema)
            throw new TrustPolicyException(schema is null ? $"The trust policy '{file}' has no 'schema'; this program reads {Schema}." : $"The trust policy '{file}' is {schema}; this program reads {Schema}.");
        // the peers' role ceilings are the signer's to write, from the join tokens it recorded, never the console's policy text
        if (map.GetEntry(CeilingsKey) is { } ceilings)
            throw Problem(file, ceilings.Key.Line, $"the key '{CeilingsKey}' is not the policy's to set: the signer writes each peer's role ceiling from the join token it recorded, and a new join changes it");
        if (map.Entries.FirstOrDefault(e => !Keys.Contains(e.Key.Value)) is { } unknown)
            throw Problem(file, unknown.Key.Line, $"the key '{unknown.Key.Value}' is not one of {Schema} ({string.Join(", ", Keys)})");
        var staleDays = DefaultStaleDays;
        if (map.Get("stale_days") is { } days && (days is not YamlScalar { Value: var d } || !int.TryParse(d, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out staleDays) || staleDays is < 1 or > MaxStaleDays))
            throw Problem(file, days.Line, $"'stale_days' is a whole number of days from 1 to {MaxStaleDays}, the life of a peer's certificate");
        var groupStale = new Dictionary<string, int>(StringComparer.Ordinal);
        switch (map.Get("groups"))
        {
            case null: break;
            case YamlMapping groups:
                foreach (var entry in groups.Entries)
                {
                    if (PeerSelector.Parse(entry.Key.Value, out var problem) is not { } group) throw Problem(file, entry.Key.Line, problem!);
                    if (group.Group is null) throw Problem(file, entry.Key.Line, $"'{entry.Key.Value}' names no group; a group's settings name one, such as {group.Kind}/eu");
                    if (entry.Value is not YamlMapping settings) throw Problem(file, entry.Key.Line, $"the settings of {group} are a mapping, such as 'stale_days: 2'");
                    if (settings.Entries.FirstOrDefault(e => !GroupKeys.Contains(e.Key.Value)) is { } other)
                        throw Problem(file, other.Key.Line, $"the key '{other.Key.Value}' is not a setting of a group ({string.Join(", ", GroupKeys)})");
                    if (settings.Get("stale_days") is { } own)
                    {
                        if (own is not YamlScalar { Value: var o } || !int.TryParse(o, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var ownDays) || ownDays is < 1 or > MaxStaleDays)
                            throw Problem(file, own.Line, $"the 'stale_days' of {group} is a whole number of days from 1 to {MaxStaleDays}, the life of a peer's certificate");
                        groupStale[group.ToString()] = ownDays;
                    }
                }
                break;
            case var other: throw Problem(file, other.Line, "'groups' maps each group (kind/group) to its settings");
        }
        var zones = new List<TrustZone>();
        switch (map.Get("zones"))
        {
            case null: break;
            case YamlSequence list:
                foreach (var item in list.Items) zones.Add(Zone(item, file));
                break;
            case var other: throw Problem(file, other.Line, "'zones' is a list of zones");
        }
        if (zones.GroupBy(z => z.Name).FirstOrDefault(g => g.Count() > 1) is { } twice) throw Problem(file, twice.Last().Line, $"the zone '{twice.Key}' is named twice");
        TrustZoneVault? defaultVault = null;
        var vaultLine = 0;
        if (map.GetEntry("vault") is { } top)
        {
            vaultLine = top.Key.Line;
            if (zones.Count > 0)
                throw Problem(file, top.Key.Line, $"'vault' names the vault of the one zone '{DefaultZone}' of a policy that names no zones; with 'zones', each zone names its own under 'vault'");
            defaultVault = ZoneVault(map, DefaultZone, file);
        }
        // a machine's host runs one vault node, so a machine holds the node of one zone
        var placing = zones.Count > 0 || defaultVault is null ? zones : [new TrustZone(DefaultZone, [], ["*"], [], vaultLine, defaultVault)];
        if (placing.SelectMany(z => z.Keeps.Nodes.Select(n => (Zone: z, Node: n))).GroupBy(p => p.Node.Machine, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1) is { } shared)
            throw Problem(file, shared.Last().Zone.Line, $"the machine '{shared.Key}' holds a vault node of {(shared.Select(p => p.Zone.Name).Distinct().Count() == 1 ? $"the zone '{shared.First().Zone.Name}' twice" : $"the zones '{shared.First().Zone.Name}' and '{shared.Last().Zone.Name}'")}; a machine holds one node");
        foreach (var zone in zones)
            if (zone.CopyTo.FirstOrDefault(t => t == zone.Name || zones.All(z => z.Name != t)) is { } bad)
                throw Problem(file, zone.Line, $"the zone '{zone.Name}' copies to '{bad}', which is {(bad == zone.Name ? "itself" : "not a zone of the policy")}");
        var rules = new List<TrustRule>();
        switch (map.Get("rules"))
        {
            case null: break;
            case YamlSequence list:
                foreach (var item in list.Items) rules.Add(InZones(Rule(item, file), zones, file));
                break;
            case var other: throw Problem(file, other.Line, "'rules' is a list of rules");
        }
        return new TrustPolicy(rules) { Zones = zones, DefaultVault = defaultVault, StaleDays = staleDays, GroupStaleDays = groupStale };
    }

    // a rule that reads a secret or a source grants only what a zone of its caller's group holds
    private static TrustRule InZones(TrustRule rule, IReadOnlyList<TrustZone> zones, string file)
    {
        if (zones.Count == 0 || (rule.ReadSecrets is null && rule.ReadSource is null)) return rule;
        if (rule.Caller.Group is null)
            throw Problem(file, rule.Line, $"the rule reads a {(rule.ReadSecrets is null ? "source" : "secret")} for every group of {rule.Caller.Kind}; with zones, name the caller's group, such as {rule.Caller.Kind}/eu");
        var own = zones.Where(z => z.Has(rule.Caller)).ToList();
        if (own.Count == 0) throw Problem(file, rule.Line, $"the caller {rule.Caller} is in no zone, so it may read nothing; add it to a zone's groups");
        if (rule.ReadSecrets is { } paths && paths.FirstOrDefault(p => !own.Any(z => z.Holds(p))) is { } outside)
            throw Problem(file, rule.Line, $"the secret '{outside}' is not held by a zone of {rule.Caller} ({string.Join(", ", own.Select(z => z.Name))})");
        if (rule.ReadSource is not null)
        {
            if (rule.Proxy?.Group is null) throw Problem(file, rule.Line, "with zones, a rule that reads a source names the proxy's group, such as proxy/windows");
            if (!own.Any(z => z.Has(rule.Proxy)))
                throw Problem(file, rule.Line, $"the proxy {rule.Proxy} is not in a zone of {rule.Caller} ({string.Join(", ", own.Select(z => z.Name))})");
        }
        return rule;
    }

    private static TrustZone Zone(YamlNode node, string file)
    {
        if (node is not YamlMapping zone) throw Problem(file, node.Line, "a zone is a mapping with 'name' and 'groups'");
        if (zone.Entries.FirstOrDefault(e => !ZoneKeys.Contains(e.Key.Value)) is { } unknown)
            throw Problem(file, unknown.Key.Line, $"the key '{unknown.Key.Value}' is not one of a zone ({string.Join(", ", ZoneKeys)})");
        var name = Scalar(zone, "name", file) ?? throw Problem(file, zone.Line, "the zone has no 'name'");
        if (!SuiteName.IsGroup(name)) throw Problem(file, zone.GetEntry("name")!.Value.Line, $"'{name}' is not a zone name (letters, digits and . _ -)");
        var groups = new List<PeerSelector>();
        foreach (var text in List(zone, "groups", file) ?? [])
        {
            var group = PeerSelector.Parse(text, out var problem) ?? throw Problem(file, zone.GetEntry("groups")!.Value.Line, $"'groups': {problem}");
            if (group.Group is null) throw Problem(file, zone.GetEntry("groups")!.Value.Line, $"'groups': '{text}' names no group; a zone holds groups, such as {group.Kind}/eu");
            groups.Add(group);
        }
        var vault = ZoneVault(zone, name, file)
            ?? throw Problem(file, zone.Line, $"the zone '{name}' names no vault; name the machines of its OpenBao nodes under 'vault: nodes', such as '- machine: runner-1.example.com', or the customer's vault under 'vault: provider'");
        return new TrustZone(name, groups, List(zone, "secrets", file) ?? [], List(zone, "copy_to", file) ?? [], zone.Line, vault);
    }

    // the vault a zone, or the file for its one zone, names; an OpenBao vault names the machine of each node, since no node runs where the policy names none
    private static TrustZoneVault? ZoneVault(YamlMapping zone, string name, string file)
    {
        switch (zone.Get("vault"))
        {
            case null: return null;
            case YamlMapping vault:
                if (vault.Entries.FirstOrDefault(e => !VaultKeys.Contains(e.Key.Value)) is { } unknown)
                    throw Problem(file, unknown.Key.Line, $"the key '{unknown.Key.Value}' is not one of a zone's vault ({string.Join(", ", VaultKeys)})");
                var provider = Scalar(vault, "provider", file) ?? Secrets.VaultKinds.OpenBao;
                if (!Secrets.VaultKinds.All.Contains(provider))
                    throw Problem(file, vault.GetEntry("provider")!.Value.Line, $"the zone '{name}' keeps its secrets in '{provider}', which is not a vault the suite reads ({string.Join(", ", Secrets.VaultKinds.All)})");
                var nodes = new List<TrustVaultNode>();
                switch (vault.Get("nodes"))
                {
                    case null: break;
                    case YamlSequence list when provider != Secrets.VaultKinds.OpenBao:
                        throw Problem(file, list.Line, $"the zone '{name}' keeps its secrets in {provider}, which the customer runs; only an openbao zone names the machines of its nodes");
                    case YamlSequence list:
                        foreach (var item in list.Items) nodes.Add(Node(item, file));
                        break;
                    case var other: throw Problem(file, other.Line, "'nodes' is a list of nodes, each with 'machine'");
                }
                if (provider == Secrets.VaultKinds.OpenBao && nodes.Count == 0)
                    throw Problem(file, vault.Line, $"the zone '{name}' keeps its secrets in openbao and names no node; name the machine of each node under 'nodes', such as '- machine: runner-1.example.com'");
                if (vault.GetEntry("nodes") is { } listed)
                {
                    var voters = nodes.Count(n => n.Voter);
                    if (!TrustZoneVault.VoterCounts.Contains(voters))
                        throw Problem(file, listed.Key.Line, $"the zone '{name}' has {voters} voting node{(voters == 1 ? "" : "s")}; a cluster has one, three or five, so that a majority stays up (mark the others 'voter: false')");
                }
                return new TrustZoneVault(provider, nodes);
            case var other: throw Problem(file, other.Line, "'vault' is a mapping with 'provider' and, for openbao, 'nodes'");
        }
    }

    private static TrustVaultNode Node(YamlNode node, string file)
    {
        if (node is not YamlMapping map) throw Problem(file, node.Line, "a node is a mapping with 'machine', such as '- machine: runner-1.example.com'");
        if (map.Entries.FirstOrDefault(e => !NodeKeys.Contains(e.Key.Value)) is { } unknown)
            throw Problem(file, unknown.Key.Line, $"the key '{unknown.Key.Value}' is not one of a node ({string.Join(", ", NodeKeys)})");
        var machine = Scalar(map, "machine", file) ?? throw Problem(file, map.Line, "the node has no 'machine'");
        // the machine is also the node's name in its certificate (spiffe://<trust domain>/vault/<zone>/<machine>), so an IPv6 address, which holds ':', is not one
        if (Uri.CheckHostName(machine) is not (UriHostNameType.Dns or UriHostNameType.IPv4) || !SuiteName.IsInstance(machine))
            throw Problem(file, map.GetEntry("machine")!.Value.Line, $"'{machine}' is not a machine's name: a DNS name or an IPv4 address, as the machine joined the console");
        var voter = Scalar(map, "voter", file) switch
        {
            null or "true" => true,
            "false" => false,
            var other => throw Problem(file, map.GetEntry("voter")!.Value.Line, $"'voter' is '{other}'; write true or false"),
        };
        return new TrustVaultNode(machine.ToLowerInvariant(), voter);
    }

    /// <summary>Reads the policy file at <paramref name="path"/>; <see cref="Empty"/> when there is none.</summary>
    public static TrustPolicy ReadFile(string path)
    {
        if (!File.Exists(path)) return Empty;
        try { return Read(File.ReadAllText(path), path); }
        catch (IOException ex) { throw new TrustPolicyException($"The trust policy '{path}' cannot be read: {ex.Message}", ex); }
    }

    private static TrustRule Rule(YamlNode node, string file)
    {
        if (node is not YamlMapping rule) throw Problem(file, node.Line, "a rule is a mapping with 'caller' and one of 'call', 'read_source' or 'read_secrets'");
        if (rule.Entries.FirstOrDefault(e => !RuleKeys.Contains(e.Key.Value)) is { } unknown)
            throw Problem(file, unknown.Key.Line, $"the key '{unknown.Key.Value}' is not one of a rule ({string.Join(", ", RuleKeys)})");
        var caller = Selector(rule, "caller", file) ?? throw Problem(file, rule.Line, "the rule has no 'caller'");
        var call = Selector(rule, "call", file);
        var source = Scalar(rule, "read_source", file);
        var secrets = List(rule, "read_secrets", file);
        var sorts = (call is null ? 0 : 1) + (source is null ? 0 : 1) + (secrets is null ? 0 : 1);
        if (sorts != 1) throw Problem(file, rule.Line, "a rule has exactly one of 'call', 'read_source' or 'read_secrets'");
        var areas = List(rule, "areas", file);
        if (areas is not null && call is null) throw Problem(file, rule.GetEntry("areas")!.Key.Line, "'areas' belongs to a rule with 'call'");
        var proxy = Selector(rule, "proxy", file);
        if (proxy is not null && (source is null || proxy.Kind != SuiteKinds.Proxy))
            throw Problem(file, rule.GetEntry("proxy")!.Key.Line, "'proxy' belongs to a rule with 'read_source', and names proxies (proxy or proxy/<group>)");
        if (secrets is not null && secrets.Count == 0) throw Problem(file, rule.GetEntry("read_secrets")!.Key.Line, "'read_secrets' names at least one path");
        if ((source is not null || secrets is not null) && !SuiteKinds.IsServer(caller.Kind))
            throw Problem(file, rule.Line, $"a {caller.Kind} reads no {(secrets is null ? "source" : "secret")}: a rule with '{(secrets is null ? "read_source" : "read_secrets")}' names a caller of the kinds {string.Join(", ", SuiteKinds.Servers)}");
        return new TrustRule(caller, call, areas, source, proxy, secrets, rule.Line);
    }

    private static string? Scalar(YamlMapping map, string key, string file) => map.Get(key) switch
    {
        null => null,
        YamlScalar { Value.Length: > 0 } s => s.Value,
        var other => throw Problem(file, other.Line, $"'{key}' is a single value"),
    };

    private static List<string>? List(YamlMapping map, string key, string file) => map.Get(key) switch
    {
        null => null,
        YamlSequence s => [.. s.Items.Select(i => i is YamlScalar { Value.Length: > 0 } v ? v.Value : throw Problem(file, i.Line, $"each item of '{key}' is a single value"))],
        var other => throw Problem(file, other.Line, $"'{key}' is a list"),
    };

    private static PeerSelector? Selector(YamlMapping map, string key, string file)
    {
        if (Scalar(map, key, file) is not { } text) return null;
        return PeerSelector.Parse(text, out var problem) ?? throw Problem(file, map.GetEntry(key)!.Value.Line, $"'{key}': {problem}");
    }

    private static TrustPolicyException Problem(string file, int line, string what) => new($"The trust policy '{file}', line {line}: {what}.");
}

/// <summary>A list of selectors in JSON, as their texts.</summary>
internal sealed class SelectorListJson : JsonConverter<IReadOnlyList<PeerSelector>>
{
    public override IReadOnlyList<PeerSelector>? Read(ref System.Text.Json.Utf8JsonReader reader, Type typeToConvert, System.Text.Json.JsonSerializerOptions options) =>
        System.Text.Json.JsonSerializer.Deserialize<string[]>(ref reader, options) is { } texts
            ? [.. texts.Select(t => PeerSelector.Parse(t, out var problem) ?? throw new System.Text.Json.JsonException(problem))]
            : null;

    public override void Write(System.Text.Json.Utf8JsonWriter writer, IReadOnlyList<PeerSelector> value, System.Text.Json.JsonSerializerOptions options) =>
        System.Text.Json.JsonSerializer.Serialize(writer, value.Select(v => v.ToString()).ToArray(), options);
}

/// <summary>A selector in JSON, as its text.</summary>
internal sealed class SelectorJson : JsonConverter<PeerSelector>
{
    public override PeerSelector? Read(ref System.Text.Json.Utf8JsonReader reader, Type typeToConvert, System.Text.Json.JsonSerializerOptions options) =>
        reader.GetString() is { } text ? PeerSelector.Parse(text, out var problem) ?? throw new System.Text.Json.JsonException(problem) : null;

    public override void Write(System.Text.Json.Utf8JsonWriter writer, PeerSelector value, System.Text.Json.JsonSerializerOptions options) => writer.WriteStringValue(value.ToString());
}
