using System.Text.Json.Serialization;
using DbDataKit.Config.Yaml;

namespace DbDataKit.Trust;

/// <summary>A policy file that cannot be used; the message names the file, the line and what is wrong.</summary>
public sealed class TrustPolicyException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Which parts a rule is about: a kind, and a group or any group. Written <c>runner/eu</c>, <c>runner</c> or <c>runner/*</c> (any group).
/// </summary>
/// <param name="Kind">One of <see cref="SuiteKinds.All"/>.</param>
/// <param name="Group">The group; null for any.</param>
public sealed record PartSelector(string Kind, string? Group)
{
    public bool Matches(SuiteName name) => name.Kind == Kind && (Group is null || Group == name.Group);

    public override string ToString() => Group is null ? Kind : Kind + "/" + Group;

    /// <summary>The selector in <paramref name="text"/>, or null with <paramref name="problem"/> saying why not.</summary>
    public static PartSelector? Parse(string text, out string? problem)
    {
        var slash = text.IndexOf('/');
        var kind = slash < 0 ? text : text[..slash];
        var group = slash < 0 ? null : text[(slash + 1)..];
        problem = !SuiteKinds.All.Contains(kind) ? $"'{kind}' is not a kind of the suite's parts ({string.Join(", ", SuiteKinds.All)})"
            : group is { Length: 0 } ? "a group is written after the slash, or * for any group"
            : group is not null && group != "*" && SuiteName.Parse($"{SuiteName.Scheme}:{kind}:{group}:x") is null ? $"'{group}' is not a group name (letters, digits and . _ -)"
            : null;
        return problem is null ? new PartSelector(kind, group is null or "*" ? null : group) : null;
    }
}

/// <summary>
/// One rule of the trust policy: the parts it is about (<see cref="Caller"/>) and what they may do, exactly one of calling a service
/// (<see cref="Call"/>, in <see cref="Areas"/> or any area), reading a source through an ODBC proxy (<see cref="ReadSource"/>, through
/// <see cref="Proxy"/> or any proxy), or reading secrets (<see cref="ReadSecrets"/>: paths, a trailing <c>*</c> takes every path that starts so).
/// </summary>
/// <param name="Caller">The parts the rule is about.</param>
/// <param name="Call">The service they may call; null when the rule is of another sort.</param>
/// <param name="Areas">The areas of that service they may call; null for every area.</param>
/// <param name="ReadSource">The proxy source they may read; null when the rule is of another sort.</param>
/// <param name="Proxy">The proxies the source may be read through; null for any.</param>
/// <param name="ReadSecrets">The secrets they may read; null when the rule is of another sort.</param>
/// <param name="Line">The line of the rule in its file, for messages; 0 when it came from a bundle.</param>
public sealed record TrustRule(
    [property: JsonConverter(typeof(SelectorJson))] PartSelector Caller,
    [property: JsonConverter(typeof(SelectorJson))] PartSelector? Call = null,
    IReadOnlyList<string>? Areas = null,
    string? ReadSource = null,
    [property: JsonConverter(typeof(SelectorJson))] PartSelector? Proxy = null,
    IReadOnlyList<string>? ReadSecrets = null,
    [property: JsonIgnore] int Line = 0);

/// <summary>
/// The trust policy (<c>trust-policy/1</c>): what each part may do on another, in the file <c>trust-policy.yaml</c> of the console's configuration
/// repository. The console reads it, and publishes it to every part signed (<see cref="PublishedPolicy"/>); each part decides by its local copy. Nothing is
/// allowed that no rule allows, except that the console may call every part (it manages them) and every part may call the console (to renew its
/// certificate and fetch the bundle).
/// <code>
/// schema: trust-policy/1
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

    /// <summary>The policy with no rules: only the console's calls and the calls to the console.</summary>
    public static TrustPolicy Empty { get; } = new([]);

    private static readonly string[] Keys = ["schema", "rules"];
    private static readonly string[] RuleKeys = ["caller", "call", "areas", "read_source", "proxy", "read_secrets"];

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
        var rules = new List<TrustRule>();
        switch (map.Get("rules"))
        {
            case null: break;
            case YamlSequence list:
                foreach (var item in list.Items) rules.Add(Rule(item, file));
                break;
            case var other: throw Problem(file, other.Line, "'rules' is a list of rules");
        }
        return new TrustPolicy(rules);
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

    private static PartSelector? Selector(YamlMapping map, string key, string file)
    {
        if (Scalar(map, key, file) is not { } text) return null;
        return PartSelector.Parse(text, out var problem) ?? throw Problem(file, map.GetEntry(key)!.Value.Line, $"'{key}': {problem}");
    }

    private static TrustPolicyException Problem(string file, int line, string what) => new($"The trust policy '{file}', line {line}: {what}.");
}

/// <summary>A selector in JSON, as its text.</summary>
internal sealed class SelectorJson : JsonConverter<PartSelector>
{
    public override PartSelector? Read(ref System.Text.Json.Utf8JsonReader reader, Type typeToConvert, System.Text.Json.JsonSerializerOptions options) =>
        reader.GetString() is { } text ? PartSelector.Parse(text, out var problem) ?? throw new System.Text.Json.JsonException(problem) : null;

    public override void Write(System.Text.Json.Utf8JsonWriter writer, PartSelector value, System.Text.Json.JsonSerializerOptions options) => writer.WriteStringValue(value.ToString());
}
