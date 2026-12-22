using System.Text.Json.Serialization;
using DbDataKit.Config.Yaml;

namespace DbDataKit.Trust;

/// <summary>A policy file that cannot be used; the message names the file, the line and what is wrong.</summary>
public sealed class TrustPolicyException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Which members a rule is about: a kind, and a group or any group. Written <c>runner/eu</c>, <c>runner</c> or <c>runner/*</c> (any group).
/// </summary>
/// <param name="Kind">One of <see cref="SuiteKinds.All"/>.</param>
/// <param name="Group">The group; null for any.</param>
public sealed record MemberSelector(string Kind, string? Group)
{
    public bool Matches(SuiteName name) => name.Kind == Kind && (Group is null || Group == name.Group);

    public override string ToString() => Group is null ? Kind : Kind + "/" + Group;

    /// <summary>The selector in <paramref name="text"/>, or null with <paramref name="problem"/> saying why not.</summary>
    public static MemberSelector? Parse(string text, out string? problem)
    {
        var slash = text.IndexOf('/');
        var kind = slash < 0 ? text : text[..slash];
        var group = slash < 0 ? null : text[(slash + 1)..];
        problem = !SuiteKinds.All.Contains(kind) ? $"'{kind}' is not a kind of the suite's members ({string.Join(", ", SuiteKinds.All)})"
            : group is { Length: 0 } ? "a group is written after the slash, or * for any group"
            : group is not null && group != "*" && SuiteName.Parse($"{SuiteName.Scheme}:{kind}:{group}:x") is null ? $"'{group}' is not a group name (letters, digits and . _ -)"
            : null;
        return problem is null ? new MemberSelector(kind, group is null or "*" ? null : group) : null;
    }
}

/// <summary>
/// One rule of the trust policy: the members it is about (<see cref="Caller"/>) and what they may do, exactly one of calling a service
/// (<see cref="Call"/>, in <see cref="Areas"/> or any area), reading a source through an ODBC proxy (<see cref="ReadSource"/>, through
/// <see cref="Proxy"/> or any proxy), or reading secrets (<see cref="ReadSecrets"/>: paths, a trailing <c>*</c> takes every path that starts so).
/// </summary>
/// <param name="Caller">The members the rule is about.</param>
/// <param name="Call">The service they may call; null when the rule is of another sort.</param>
/// <param name="Areas">The areas of that service they may call; null for every area.</param>
/// <param name="ReadSource">The proxy source they may read; null when the rule is of another sort.</param>
/// <param name="Proxy">The proxies the source may be read through; null for any.</param>
/// <param name="ReadSecrets">The secrets they may read; null when the rule is of another sort.</param>
/// <param name="Line">The line of the rule in its file, for messages; 0 when it came from a bundle.</param>
public sealed record TrustRule(
    [property: JsonConverter(typeof(SelectorJson))] MemberSelector Caller,
    [property: JsonConverter(typeof(SelectorJson))] MemberSelector? Call = null,
    IReadOnlyList<string>? Areas = null,
    string? ReadSource = null,
    [property: JsonConverter(typeof(SelectorJson))] MemberSelector? Proxy = null,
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
public sealed record TrustZone(
    string Name,
    [property: JsonConverter(typeof(SelectorListJson))] IReadOnlyList<MemberSelector> Groups,
    IReadOnlyList<string> Secrets,
    IReadOnlyList<string> CopyTo,
    [property: JsonIgnore] int Line = 0)
{
    /// <summary>Whether the zone holds the secrets <paramref name="path"/> names (a path, or a pattern with a trailing <c>*</c>).</summary>
    public bool Holds(string path) => Secrets.Any(p => p.EndsWith('*') ? path.TrimEnd('*').StartsWith(p[..^1], StringComparison.Ordinal) : !path.EndsWith('*') && p == path);

    public bool Has(MemberSelector group) => Groups.Any(g => g == group);
}

/// <summary>
/// The trust policy (<c>trust-policy/1</c>): what each member may do on another, in the file <c>trust-policy.yaml</c> of the console's configuration
/// repository. The console reads it, and publishes it to every member signed (<see cref="PublishedPolicy"/>); each member decides by its local copy. Nothing is
/// allowed that no rule allows, except that the console may call every member (it manages them) and every member may call the console (to renew its
/// certificate and fetch the policy). When the policy names zones, a rule that reads a secret or a source names its caller's group, and grants only
/// what a zone of that group holds: a rule outside the group's zones is refused when the policy is read, naming its line.
/// <code>
/// schema: trust-policy/1
/// stale_days: 7                  # a member whose copy is older refuses secret reads, source reads and calls from peers
/// zones:
///   - name: work
///     groups: [runner/eu, gateway/main, proxy/windows]
///     secrets: [connections/erp/*]
///     copy_to: []                # the zones it may copy secrets to; none by default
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

    /// <summary>How many days old a member's copy of the policy may be before it refuses secret reads, source reads and calls from peers, unless the policy says.</summary>
    public const int DefaultStaleDays = 7;

    /// <summary>The longest staleness ceiling: a member's certificate's life, past which a member cut off from the console cannot renew anyway.</summary>
    public const int MaxStaleDays = 30;

    /// <summary>The policy with no rules: only the console's calls and the calls to the console.</summary>
    public static TrustPolicy Empty { get; } = new([]);

    /// <summary>The zones; none for an install with one zone, which holds everything.</summary>
    public IReadOnlyList<TrustZone> Zones { get; init; } = [];

    /// <summary>How many days old a member's copy may be before it refuses secret reads, source reads and calls from peers.</summary>
    public int StaleDays { get; init; } = DefaultStaleDays;

    private static readonly string[] Keys = ["schema", "stale_days", "zones", "rules"];
    private static readonly string[] RuleKeys = ["caller", "call", "areas", "read_source", "proxy", "read_secrets"];
    private static readonly string[] ZoneKeys = ["name", "groups", "secrets", "copy_to"];

    /// <summary>Whether <paramref name="caller"/> may call <paramref name="service"/> in <paramref name="area"/> (null: the service as a whole).</summary>
    public bool MayCall(SuiteName caller, SuiteName service, string? area = null) =>
        caller.Kind == SuiteKinds.Console || service.Kind == SuiteKinds.Console
        || Rules.Any(r => r.Call is { } call && r.Caller.Matches(caller) && call.Matches(service) && (r.Areas is null || (area is not null && r.Areas.Contains(area))));

    /// <summary>Whether <paramref name="caller"/> may read <paramref name="source"/> through the proxy <paramref name="proxy"/>.</summary>
    public bool MayReadSource(SuiteName caller, SuiteName proxy, string source) =>
        Rules.Any(r => r.ReadSource == source && r.Caller.Matches(caller) && (r.Proxy is null || r.Proxy.Matches(proxy)));

    /// <summary>Whether <paramref name="caller"/> may read the secret at <paramref name="path"/>.</summary>
    public bool MayReadSecret(SuiteName caller, string path) =>
        Rules.Any(r => r.ReadSecrets is { } paths && r.Caller.Matches(caller) && paths.Any(p => p.EndsWith('*') ? path.StartsWith(p[..^1], StringComparison.Ordinal) : p == path));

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
        if (map.Entries.FirstOrDefault(e => !Keys.Contains(e.Key.Value)) is { } unknown)
            throw Problem(file, unknown.Key.Line, $"the key '{unknown.Key.Value}' is not one of {Schema} ({string.Join(", ", Keys)})");
        var staleDays = DefaultStaleDays;
        if (map.Get("stale_days") is { } days && (days is not YamlScalar { Value: var d } || !int.TryParse(d, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out staleDays) || staleDays is < 1 or > MaxStaleDays))
            throw Problem(file, days.Line, $"'stale_days' is a whole number of days from 1 to {MaxStaleDays}, the life of a member's certificate");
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
        return new TrustPolicy(rules) { Zones = zones, StaleDays = staleDays };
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
        if (SuiteName.Parse($"{SuiteName.Scheme}:{SuiteKinds.Vault}:{name}:x") is null) throw Problem(file, zone.GetEntry("name")!.Value.Line, $"'{name}' is not a zone name (letters, digits and . _ -)");
        var groups = new List<MemberSelector>();
        foreach (var text in List(zone, "groups", file) ?? [])
        {
            var group = MemberSelector.Parse(text, out var problem) ?? throw Problem(file, zone.GetEntry("groups")!.Value.Line, $"'groups': {problem}");
            if (group.Group is null) throw Problem(file, zone.GetEntry("groups")!.Value.Line, $"'groups': '{text}' names no group; a zone holds groups, such as {group.Kind}/eu");
            groups.Add(group);
        }
        return new TrustZone(name, groups, List(zone, "secrets", file) ?? [], List(zone, "copy_to", file) ?? [], zone.Line);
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

    private static MemberSelector? Selector(YamlMapping map, string key, string file)
    {
        if (Scalar(map, key, file) is not { } text) return null;
        return MemberSelector.Parse(text, out var problem) ?? throw Problem(file, map.GetEntry(key)!.Value.Line, $"'{key}': {problem}");
    }

    private static TrustPolicyException Problem(string file, int line, string what) => new($"The trust policy '{file}', line {line}: {what}.");
}

/// <summary>A list of selectors in JSON, as their texts.</summary>
internal sealed class SelectorListJson : JsonConverter<IReadOnlyList<MemberSelector>>
{
    public override IReadOnlyList<MemberSelector>? Read(ref System.Text.Json.Utf8JsonReader reader, Type typeToConvert, System.Text.Json.JsonSerializerOptions options) =>
        System.Text.Json.JsonSerializer.Deserialize<string[]>(ref reader, options) is { } texts
            ? [.. texts.Select(t => MemberSelector.Parse(t, out var problem) ?? throw new System.Text.Json.JsonException(problem))]
            : null;

    public override void Write(System.Text.Json.Utf8JsonWriter writer, IReadOnlyList<MemberSelector> value, System.Text.Json.JsonSerializerOptions options) =>
        System.Text.Json.JsonSerializer.Serialize(writer, value.Select(v => v.ToString()).ToArray(), options);
}

/// <summary>A selector in JSON, as its text.</summary>
internal sealed class SelectorJson : JsonConverter<MemberSelector>
{
    public override MemberSelector? Read(ref System.Text.Json.Utf8JsonReader reader, Type typeToConvert, System.Text.Json.JsonSerializerOptions options) =>
        reader.GetString() is { } text ? MemberSelector.Parse(text, out var problem) ?? throw new System.Text.Json.JsonException(problem) : null;

    public override void Write(System.Text.Json.Utf8JsonWriter writer, MemberSelector value, System.Text.Json.JsonSerializerOptions options) => writer.WriteStringValue(value.ToString());
}
