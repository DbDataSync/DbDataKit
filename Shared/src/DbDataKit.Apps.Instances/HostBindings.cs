using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using DbDataKit.Config.Yaml;
using DbDataKit.Secrets;

namespace DbDataKit.Apps;

/// <summary>One host binding: the app instance served at the root of a host name.</summary>
/// <param name="Name">The host name, in lower case with no trailing dot (<c>sales.example.com</c>).</param>
/// <param name="Instance">The app instance served there (<c>sales</c>).</param>
public sealed record HostBinding(string Name, string Instance);

/// <summary>
/// The group's host bindings (<c>gateway/host-bindings.yaml</c> of the Gateway's configuration folder): which app instance answers at the root of which host name. A name is bound once; an instance may have several names.
/// The Gateway checks each name against its host-name list (a name on the list, or one a wildcard of the list covers) and each instance against the published instances before it saves the file.
/// Design: docs/apps.md#host-bindings
/// </summary>
public sealed record HostBindingList(IReadOnlyList<HostBinding> Bindings)
{
    /// <summary>A group with no bindings.</summary>
    public static readonly HostBindingList Empty = new([]);

    /// <summary>The binding of <paramref name="host"/>, or null when nothing is bound there.</summary>
    public HostBinding? Find(string? host)
    {
        if (string.IsNullOrWhiteSpace(host)) return null;
        var name = HostBindings.Normalize(host);
        return Bindings.FirstOrDefault(b => b.Name == name);
    }

    /// <summary>The names bound to <paramref name="instance"/>, in the order of the file.</summary>
    public IReadOnlyList<string> NamesOf(string instance) => [.. Bindings.Where(b => b.Instance == instance).Select(b => b.Name)];

    /// <summary>The list as the management API answers it: <c>{"bindings": [{"name", "instance"}]}</c>.</summary>
    public JsonObject ToJson() => new()
    {
        ["bindings"] = new JsonArray([.. Bindings.Select(b => (JsonNode)new JsonObject { ["name"] = b.Name, ["instance"] = b.Instance })]),
    };
}

/// <summary>Reading, checking and writing the host bindings. The file name and the format are defined here once, for every program that reads or writes the file.</summary>
public static class HostBindings
{
    /// <summary>The file of the Gateway's configuration folder that holds the bindings, beside <c>gateway/host-names.yaml</c>.</summary>
    public const string FileName = "gateway/host-bindings.yaml";

    /// <summary>The format the file names (<c>schema: host-bindings/1</c>).</summary>
    public const string Format = "host-bindings/1";

    /// <summary>Where a person edits the bindings, for the messages that send them there.</summary>
    public const string WhereEdited = "the host bindings (the Host names part of an instance on the Gateway's Apps screen in the console, `PUT /api/v1/host-bindings` on the management API, or `gateway/host-bindings.yaml` of the Gateway's configuration folder in the console's configuration repository)";

    /// <summary>The most bindings a group keeps.</summary>
    public const int Maximum = 500;

    private static readonly Regex Label = new("^[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?$", RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>A name in the form it is compared in: trimmed, lower case, without a trailing dot.</summary>
    public static string Normalize(string host) => host.Trim().TrimEnd('.').ToLowerInvariant();

    /// <summary>What is wrong with <paramref name="name"/> as a bound name, or null when it is a DNS name of at least two labels (not an IP address, not a wildcard).</summary>
    public static string? NameProblem(string name)
    {
        if (name.Length == 0) return "A binding names no host name.";
        if (name.Contains('*')) return $"{name} is a wildcard; bind a name the wildcard covers, such as sales.{name.TrimStart('*', '.')}.";
        if (IPAddress.TryParse(name.Trim('[', ']'), out _)) return $"{name} is an IP address; a binding names a DNS name.";
        var labels = name.Split('.');
        if (name.Length > DnsName.MaxLength || labels.Length < 2 || !labels.All(Label.IsMatch))
            return $"{name} is not a DNS name: two or more labels of letters, digits and hyphens, each at most 63 characters, none starting or ending with a hyphen.";
        return null;
    }

    /// <summary>
    /// Reads bindings from their JSON form (<c>{"bindings": [{"name": "sales.example.com", "instance": "sales"}]}</c>) and checks what needs nothing outside the list: the fields, each name's form, an instance name's form and a name bound twice.
    /// Every problem is returned, each naming the binding; the list is null when there is one.
    /// </summary>
    public static (HostBindingList? List, IReadOnlyList<string> Problems) Parse(JsonNode? json)
    {
        var problems = new List<string>();
        if (json is not JsonObject root)
            return (null, ["The host bindings are a JSON object: {\"bindings\": [{\"name\": \"sales.example.com\", \"instance\": \"sales\"}]}."]);
        foreach (var key in root.Select(p => p.Key))
            if (key != "bindings") problems.Add($"`{key}` is not a field of the host bindings; their one field is `bindings`.");
        if (root["bindings"] is not null and not JsonArray) problems.Add("`bindings` is a list of entries such as {\"name\": \"sales.example.com\", \"instance\": \"sales\"}.");
        var bindings = new List<HostBinding>();
        foreach (var (node, index) in (root["bindings"] as JsonArray ?? []).Select((n, i) => (n, i)))
        {
            if (node is not JsonObject entry || Text(entry["name"]) is not { } raw)
            {
                problems.Add($"Binding {index + 1} of `bindings` has no `name`.");
                continue;
            }
            var name = Normalize(raw);
            foreach (var key in entry.Select(p => p.Key))
                if (key is not ("name" or "instance")) problems.Add($"`{key}` of the binding of {name} is not a field of a binding; a binding has `name` and `instance`.");
            if (NameProblem(name) is { } problem) { problems.Add(problem); continue; }
            if (Text(entry["instance"]) is not { } instance) { problems.Add($"The binding of {name} names no `instance`."); continue; }
            if (!AppManifestLoader.NameRule.IsMatch(instance)) { problems.Add($"The binding of {name} names '{instance}', which is not an instance name."); continue; }
            if (bindings.FirstOrDefault(b => b.Name == name) is { } held) { problems.Add($"{name} is bound twice, to '{held.Instance}' and to '{instance}'; a name serves one instance."); continue; }
            bindings.Add(new HostBinding(name, instance));
        }
        if (bindings.Count > Maximum) problems.Add($"A group has at most {Maximum} host bindings; these are {bindings.Count}.");
        return problems.Count > 0 ? (null, problems) : (new HostBindingList(bindings), []);
    }

    /// <summary>
    /// What stops <paramref name="list"/> from being served, each problem naming the binding: a name that the host-name list does not hold or cover (<paramref name="covered"/>), and an instance that cannot be bound, in the words
    /// <paramref name="instanceProblem"/> gives (<see cref="AppInstanceStore.BindingProblem"/>), null for one that can.
    /// </summary>
    public static IReadOnlyList<string> Check(HostBindingList list, Func<string, bool> covered, Func<string, string?> instanceProblem, string whereNamesAreEdited)
    {
        var problems = new List<string>();
        foreach (var binding in list.Bindings)
        {
            if (!covered(binding.Name)) problems.Add($"{binding.Name} is not on the host-name list and no wildcard of it covers the name; add it to {whereNamesAreEdited} first.");
            if (instanceProblem(binding.Instance) is { } problem) problems.Add($"{binding.Name} is bound to '{binding.Instance}': {problem}");
        }
        return problems;
    }

    /// <summary>The bindings in <c>gateway/host-bindings.yaml</c> of <paramref name="configDirectory"/>; <see cref="HostBindingList.Empty"/> when there is no file. A file that does not read fails naming the file and the line.</summary>
    public static HostBindingList ReadFile(string configDirectory)
    {
        var path = Path.Combine(configDirectory, FileName);
        if (!File.Exists(path)) return HostBindingList.Empty;
        string text;
        using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        using (var reader = new StreamReader(stream)) text = reader.ReadToEnd();
        var (list, problem) = ParseFile(text, FileName);
        return list ?? throw new InvalidOperationException(problem);
    }

    /// <summary>
    /// Reads the text of a <c>gateway/host-bindings.yaml</c>: <c>schema: host-bindings/1</c> and the bindings. Returns the list, or the problem naming <paramref name="source"/> (and the line, for a file that is not YAML).
    /// <code>
    /// schema: host-bindings/1
    /// bindings:
    ///   - name: sales.example.com
    ///     instance: sales
    ///   - name: portal.example.com
    ///     instance: hub
    /// </code>
    /// </summary>
    public static (HostBindingList? List, string? Problem) ParseFile(string text, string source)
    {
        var diagnostics = new List<ConfigDiagnostic>();
        var root = StrictYamlReader.Read(text, source, diagnostics);
        if (diagnostics.FirstOrDefault(d => d.Severity == ConfigSeverity.Error) is { } error) return (null, $"{source} (line {error.Line}): {error.Message}");
        if (root is not YamlMapping map) return (null, $"{source}: the file is a mapping that starts with `schema: {Format}`.");
        if (map.GetEntry("schema") is not { } schema || schema.Value is not YamlScalar { Value: var format })
            return (null, $"{source}: the file has no `schema:` line; its first line is `schema: {Format}`.");
        if (format != Format) return (null, $"{source} (line {schema.Key.Line}): `schema: {format}` is not a format this program reads; it reads `{Format}`.");
        var json = new JsonObject();
        foreach (var entry in map.Entries.Where(e => e.Key.Value != "schema")) json[entry.Key.Value] = Json(entry.Value);
        var (list, problems) = Parse(json);
        return list is null ? (null, $"{source}: {string.Join(" ", problems)}") : (list, null);
    }

    /// <summary>The text of <c>gateway/host-bindings.yaml</c> for <paramref name="list"/>.</summary>
    public static string ToFile(HostBindingList list)
    {
        static string Quote(string value) => "\"" + value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";
        var text = new StringBuilder();
        text.Append("schema: ").Append(Format).Append('\n');
        if (list.Bindings.Count == 0) return text.Append("bindings: []\n").ToString();
        text.Append("bindings:\n");
        foreach (var binding in list.Bindings)
            text.Append("  - name: ").Append(Quote(binding.Name)).Append('\n').Append("    instance: ").Append(Quote(binding.Instance)).Append('\n');
        return text.ToString();
    }

    // a node of the file as the management API's JSON has it; every scalar is text (a name and an instance are never numbers)
    private static JsonNode? Json(YamlNode node) => node switch
    {
        YamlMapping m => new JsonObject(m.Entries.Select(e => KeyValuePair.Create(e.Key.Value, Json(e.Value)))),
        YamlSequence q => new JsonArray([.. q.Items.Select(Json)]),
        YamlScalar { Quoted: false, Value: "" or "null" or "~" } => null,
        YamlScalar v => JsonValue.Create(v.Value),
        _ => null,
    };

    private static string? Text(JsonNode? node) =>
        node is JsonValue v && v.TryGetValue<string>(out var s) && !string.IsNullOrWhiteSpace(s) ? s.Trim() : null;
}
