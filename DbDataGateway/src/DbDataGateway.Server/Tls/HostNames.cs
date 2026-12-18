using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using DbDataKit.Config.Git;
using DbDataKit.Config.Yaml;
using DbDataKit.Web.Trust;

namespace DbDataGateway.Server.Tls;

/// <summary>
/// One entry of the host-name list: a DNS name the Gateway answers for (<c>data.example.com</c>), or a wildcard that covers every name one label under it (<c>*.apps.example.com</c>), with the certificate served for it.
/// </summary>
/// <param name="Name">The name, in lower case.</param>
/// <param name="Certificate">A secret reference whose value is the name's certificate as a base64 PFX with its private key; null: the Gateway's certificate for the list.</param>
/// <param name="CertificatePassword">A secret reference holding the PFX's password, when it has one.</param>
public sealed record HostNameEntry(string Name, string? Certificate = null, string? CertificatePassword = null)
{
    /// <summary>Whether the entry is a wildcard (<c>*.apps.example.com</c>).</summary>
    public bool IsWildcard => Name.StartsWith("*.", StringComparison.Ordinal);

    /// <summary>Whether <paramref name="host"/> (in lower case) is this name, or, for a wildcard, a name exactly one label under it.</summary>
    public bool Covers(string host) => IsWildcard ? HostNames.UnderWildcard(host, Name) : host == Name;
}

/// <summary>
/// The group's host-name list (<c>gateway/host-names.yaml</c> of the Gateway's configuration): the names the Gateway answers for on its public and Flight SQL listeners, each with its certificate, and the two marks. The sign-in host is the identity home's address (the issuer apps check and the
/// name passkeys are tied to). The default app host is where links to apps point when no request gives a name. Either may be unset, and both may be the same name; a mark names a name on the list, never a wildcard.
/// Design: docs/serving-layer.md#host-names
/// </summary>
/// <param name="PublicPort">The port people reach the Gateway at, when it is not the port the listener listens on (a balancer in front listens on 443); null: the listener's port.</param>
public sealed record HostNameList(IReadOnlyList<HostNameEntry> Names, string? SignInHost = null, string? DefaultAppHost = null, int? PublicPort = null)
{
    /// <summary>A group that has not set a list yet.</summary>
    public static readonly HostNameList Empty = new([]);

    /// <summary>The entry that covers <paramref name="host"/>: the name itself when it is on the list, else the wildcard one label above it; null when the list does not cover it.</summary>
    public HostNameEntry? EntryFor(string? host)
    {
        if (string.IsNullOrWhiteSpace(host)) return null;
        var name = HostNames.Normalize(host);
        return Names.FirstOrDefault(e => !e.IsWildcard && e.Name == name) ?? Names.FirstOrDefault(e => e.IsWildcard && e.Covers(name));
    }

    /// <summary>Whether the list covers <paramref name="host"/>.</summary>
    public bool Covers(string? host) => EntryFor(host) is not null;

    /// <summary>The list as the management API answers it.</summary>
    public JsonObject ToJson() => new()
    {
        ["names"] = new JsonArray([.. Names.Select(e =>
        {
            var o = new JsonObject { ["name"] = e.Name };
            if (e.Certificate is not null) o["certificate"] = e.Certificate;
            if (e.CertificatePassword is not null) o["certificatePassword"] = e.CertificatePassword;
            return (JsonNode)o;
        })]),
        ["signInHost"] = SignInHost,
        ["defaultAppHost"] = DefaultAppHost,
        ["publicPort"] = PublicPort,
    };
}

/// <summary>Reading, checking and storing the host-name list, and matching names against it.</summary>
public static class HostNames
{
    /// <summary>The file of the Gateway's configuration folder that holds the list.</summary>
    public const string FileName = "gateway/host-names.yaml";

    /// <summary>The format the file names (<c>schema: host-names/1</c>).</summary>
    public const string Format = "host-names/1";

    /// <summary>The name an earlier release kept the list under in the group's state, which the Gateway removes at its start.</summary>
    public const string StateSetting = "host-names";

    /// <summary>Where a person edits the list, for the messages that send them there.</summary>
    public const string WhereEdited = "the host-name list (the Host names card of the Gateway's Server settings screen in the console, `PUT /api/v1/host-names` on the management API, or `gateway/host-names.yaml` of the Gateway's part of the console's configuration)";

    /// <summary>A name in the form it is compared in: trimmed, lower case, without a trailing dot.</summary>
    public static string Normalize(string host) => host.Trim().TrimEnd('.').ToLowerInvariant();

    /// <summary>Whether <paramref name="host"/> is exactly one label under the wildcard <paramref name="wildcard"/> (<c>sales.apps.example.com</c> under <c>*.apps.example.com</c>).</summary>
    public static bool UnderWildcard(string host, string wildcard)
    {
        var suffix = wildcard[1..];
        return host.Length > suffix.Length && host.EndsWith(suffix, StringComparison.Ordinal) && !host[..^suffix.Length].Contains('.');
    }

    /// <summary>
    /// Reads a list from its JSON form (<c>{"names": [{"name": ..., "certificate": ...}], "signInHost": ..., "defaultAppHost": ...}</c>) and checks it. Every problem is returned, each naming the entry; the list is null when there is one.
    /// </summary>
    public static (HostNameList? List, IReadOnlyList<string> Problems) Parse(JsonNode? json)
    {
        var problems = new List<string>();
        if (json is not JsonObject root)
            return (null, ["The host-name list is a JSON object: {\"names\": [{\"name\": \"data.example.com\"}], \"signInHost\": \"data.example.com\", \"defaultAppHost\": null, \"publicPort\": null}."]);
        foreach (var key in root.Select(p => p.Key))
            if (key is not ("names" or "signInHost" or "defaultAppHost" or "publicPort"))
                problems.Add($"`{key}` is not a field of the host-name list; its fields are `names`, `signInHost`, `defaultAppHost` and `publicPort`.");
        var entries = new List<HostNameEntry>();
        if (root["names"] is { } names and not JsonArray) problems.Add("`names` is a list of entries such as {\"name\": \"data.example.com\"}.");
        foreach (var (node, index) in (root["names"] as JsonArray ?? []).Select((n, i) => (n, i)))
        {
            if (node is not JsonObject entry || Text(entry["name"]) is not { } raw)
            {
                problems.Add($"Entry {index + 1} of `names` has no `name`.");
                continue;
            }
            foreach (var key in entry.Select(p => p.Key))
                if (key is not ("name" or "certificate" or "certificatePassword"))
                    problems.Add($"`{key}` of {raw} is not a field of an entry; an entry has `name`, `certificate` and `certificatePassword`.");
            var name = Normalize(raw);
            if (Problem(name) is { } problem) { problems.Add(problem); continue; }
            if (entries.Any(e => e.Name == name)) { problems.Add($"{name} is on the list twice."); continue; }
            var certificate = Text(entry["certificate"]);
            var password = Text(entry["certificatePassword"]);
            if (password is not null && certificate is null) problems.Add($"{name} has a `certificatePassword` and no `certificate`.");
            if (certificate is not null && !certificate.StartsWith("secret:", StringComparison.Ordinal))
                problems.Add($"The certificate of {name} is `{certificate}`, which is not a secret reference: keep the base64 PFX as a secret of the Gateway and write `secret:<name>`.");
            if (password is not null && !password.StartsWith("secret:", StringComparison.Ordinal))
                problems.Add($"The certificate password of {name} is not a secret reference: keep it as a secret of the Gateway and write `secret:<name>`.");
            entries.Add(new HostNameEntry(name, certificate, password));
        }
        var signIn = Mark(root, "signInHost", "sign-in host", entries, problems);
        var defaultApp = Mark(root, "defaultAppHost", "default app host", entries, problems);
        int? publicPort = null;
        if (root["publicPort"] is { } port)
        {
            if (port is JsonValue v && v.TryGetValue<int>(out var number) && number is >= 1 and <= 65535) publicPort = number;
            else problems.Add("`publicPort` is a port number from 1 to 65535, such as 443, or null for the port the listener listens on.");
        }
        return problems.Count > 0 ? (null, problems) : (new HostNameList(entries, signIn, defaultApp, publicPort), []);
    }

    /// <summary>What is wrong with <paramref name="name"/> as an entry of the list, or null when it is a DNS name or a wildcard over one.</summary>
    public static string? Problem(string name)
    {
        if (name.Length == 0) return "An entry of the list is empty.";
        if (IPAddress.TryParse(name.Trim('[', ']'), out _))
            return $"{name} is an IP address; the list holds DNS names. A client that connects by address gets the Gateway's own certificate.";
        var dns = name.StartsWith("*.", StringComparison.Ordinal) ? name[2..] : name;
        if (dns.Contains('*')) return $"{name} has a `*` that is not its whole first label; a wildcard is written `*.apps.example.com`.";
        if (name.StartsWith("*.", StringComparison.Ordinal) && !dns.Contains('.'))
            return $"{name} covers every name under a top-level domain; a wildcard needs at least two labels after `*.`, such as `*.apps.example.com`.";
        if (name.Length > 253 || dns.Split('.').Any(label => label.Length is 0 or > 63 || !label.All(c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-') || label.StartsWith('-') || label.EndsWith('-')))
            return $"{name} is not a DNS name: each label is letters, digits and hyphens, at most 63 characters, and does not start or end with a hyphen.";
        return null;
    }

    private static string? Mark(JsonObject root, string key, string what, List<HostNameEntry> entries, List<string> problems)
    {
        if (Text(root[key]) is not { } raw) return null;
        var name = Normalize(raw);
        if (name.StartsWith("*.", StringComparison.Ordinal)) problems.Add($"The {what} is {name}, a wildcard; mark one name of the list.");
        else if (!entries.Any(e => e.Name == name)) problems.Add($"The {what} is {name}, which is not on the list; add it to `names` first.");
        return name;
    }

    private static string? Text(JsonNode? node) =>
        node is JsonValue v && v.TryGetValue<string>(out var s) && !string.IsNullOrWhiteSpace(s) ? s.Trim() : null;

    /// <summary>The list in <c>gateway/host-names.yaml</c> of <paramref name="configDirectory"/>; <see cref="HostNameList.Empty"/> when there is no file. A file that does not read fails naming the file and the line.</summary>
    public static HostNameList ReadFile(string configDirectory)
    {
        var path = Path.Combine(configDirectory, FileName);
        if (!File.Exists(path)) return HostNameList.Empty;
        string text;
        using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        using (var reader = new StreamReader(stream)) text = reader.ReadToEnd();
        var (list, problem) = ParseFile(text, FileName);
        return list ?? throw new InvalidOperationException(problem);
    }

    /// <summary>
    /// Reads the text of a <c>gateway/host-names.yaml</c>: <c>schema: host-names/1</c> and the fields of the list as the management API has them. Returns the
    /// list, or the problem naming <paramref name="source"/> and the line.
    /// <code>
    /// schema: host-names/1
    /// names:
    ///   - name: data.example.com
    ///     certificate: secret:data-certificate
    ///   - name: "*.apps.example.com"
    /// signInHost: data.example.com
    /// defaultAppHost: data.example.com
    /// publicPort: 443
    /// </code>
    /// </summary>
    public static (HostNameList? List, string? Problem) ParseFile(string text, string source)
    {
        var diagnostics = new List<ConfigDiagnostic>();
        var root = StrictYamlReader.Read(text, source, diagnostics);
        if (diagnostics.FirstOrDefault(d => d.Severity == ConfigSeverity.Error) is { } error) return (null, $"{source} (line {error.Line}): {error.Message}");
        if (root is not YamlMapping map) return (null, $"{source}: the file is a mapping that starts with `schema: {Format}`.");
        if (map.GetEntry("schema") is not { } schema || schema.Value is not YamlScalar { Value: var format })
            return (null, $"{source}: the file has no `schema:` line; its first line is `schema: {Format}`.");
        if (format != Format) return (null, $"{source} (line {schema.Key.Line}): `schema: {format}` is not a format this Gateway reads; it reads `{Format}`.");
        var json = new JsonObject();
        foreach (var entry in map.Entries.Where(e => e.Key.Value != "schema")) json[entry.Key.Value] = Json(entry.Value);
        var (list, problems) = Parse(json);
        return list is null ? (null, $"{source}: {string.Join(" ", problems)}") : (list, null);
    }

    // a node of the file as the management API's JSON has it: a scalar that is not quoted reads as a number or null when it is one
    private static JsonNode? Json(YamlNode node) => node switch
    {
        YamlMapping m => new JsonObject(m.Entries.Select(e => KeyValuePair.Create(e.Key.Value, Json(e.Value)))),
        YamlSequence q => new JsonArray([.. q.Items.Select(Json)]),
        YamlScalar { Quoted: false, Value: "" or "null" or "~" } => null,
        YamlScalar { Quoted: false } v when int.TryParse(v.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var number) => JsonValue.Create(number),
        YamlScalar v => JsonValue.Create(v.Value),
        _ => null,
    };

    /// <summary>The text of <c>gateway/host-names.yaml</c> for <paramref name="list"/>.</summary>
    public static string ToFile(HostNameList list)
    {
        static string Quote(string value) => "\"" + value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";
        var text = new System.Text.StringBuilder();
        text.Append("schema: ").Append(Format).Append('\n');
        if (list.Names.Count == 0) text.Append("names: []\n");
        else
        {
            text.Append("names:\n");
            foreach (var entry in list.Names)
            {
                text.Append("  - name: ").Append(Quote(entry.Name)).Append('\n');
                if (entry.Certificate is not null) text.Append("    certificate: ").Append(Quote(entry.Certificate)).Append('\n');
                if (entry.CertificatePassword is not null) text.Append("    certificatePassword: ").Append(Quote(entry.CertificatePassword)).Append('\n');
            }
        }
        if (list.SignInHost is not null) text.Append("signInHost: ").Append(Quote(list.SignInHost)).Append('\n');
        if (list.DefaultAppHost is not null) text.Append("defaultAppHost: ").Append(Quote(list.DefaultAppHost)).Append('\n');
        if (list.PublicPort is { } port) text.Append("publicPort: ").Append(Port(port)).Append('\n');
        return text.ToString();
    }

    /// <summary>
    /// Removes the list an earlier release kept in the group's state, and says its value and where the list is kept now: the value is not carried over,
    /// so a person sets it again. Returns the line said, or null when the state held none.
    /// </summary>
    public static string? DropFromState(GroupSettings settings, Action<string> log)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (settings.Get(StateSetting) is not { } value || !settings.Remove(StateSetting)) return null;
        var line = $"The group's state held a host-name list ({value}), which this release no longer reads: the list is {FileName} of the Gateway's configuration. " +
            $"It was removed from the state; set it again in {WhereEdited}.";
        log(line);
        return line;
    }

    /// <summary>Whether <paramref name="certificate"/> is valid for <paramref name="name"/>: one of its DNS names is the name, or a wildcard covers it (a wildcard entry is covered by the same wildcard).</summary>
    public static bool CertificateCovers(System.Security.Cryptography.X509Certificates.X509Certificate2 certificate, string name)
    {
        var dns = DbDataKit.Hosting.Certificates.SelfSignedCertificateGenerator.ReadDnsNames(certificate).Select(Normalize).ToList();
        if (dns.Count == 0 && certificate.GetNameInfo(System.Security.Cryptography.X509Certificates.X509NameType.DnsName, false) is { Length: > 0 } cn) dns.Add(Normalize(cn));
        return dns.Any(d => d == name || (d.StartsWith("*.", StringComparison.Ordinal) && !name.StartsWith("*.", StringComparison.Ordinal) && UnderWildcard(name, d)));
    }

    internal static string Port(int port) => port.ToString(CultureInfo.InvariantCulture);
}

/// <summary>
/// The host-name list as this instance uses it: <c>gateway/host-names.yaml</c> of its configuration folder, read again when the file changes and at least
/// every <see cref="Lifetime"/>, so a list the console sends, or a file edited by hand, is used at once. A file that does not read leaves the last list read in use and says why
/// (<see cref="LastProblem"/>); before the first read succeeds, the list is empty. A change saved here is recorded in the person's name, for the console to
/// take into its repository and send to the group's other instances.
/// </summary>
public sealed class GatewayHostNames(string configDirectory, IConfigChangeLog? changes = null, TimeProvider? clock = null)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(3);

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly object _gate = new();
    private HostNameList _list = HostNameList.Empty;
    private DateTimeOffset _readAt = DateTimeOffset.MinValue;

    /// <summary>The file the list is kept in.</summary>
    public string FilePath { get; } = Path.Combine(configDirectory, HostNames.FileName);

    /// <summary>The list, read again when the copy held is older than <see cref="Lifetime"/>.</summary>
    public HostNameList Current()
    {
        lock (_gate)
        {
            var now = _clock.GetUtcNow();
            var stamp = Stamp();
            if (now - _readAt < Lifetime && stamp == _stamp) return _list;
            _stamp = stamp;
            try
            {
                _list = HostNames.ReadFile(configDirectory);
                LastProblem = null;
            }
            catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
            {
                // the file does not read: the last list read stays in use, and the next call tries again after the lifetime
                LastProblem = ex.Message;
            }
            _readAt = now;
            return _list;
        }
    }

    /// <summary>Why the last read failed, or null.</summary>
    public string? LastProblem { get; private set; }

    // when the file was last written and its length: a file the console just put in place is read at once, not after the lifetime
    private (DateTime, long) _stamp;

    private (DateTime, long) Stamp()
    {
        var file = new FileInfo(FilePath);
        return file.Exists ? (file.LastWriteTimeUtc, file.Length) : default;
    }

    /// <summary>Writes <paramref name="list"/> into the file, records the change in <paramref name="author"/>'s name and uses it here at once.</summary>
    public void Save(HostNameList list, GitAuthor author)
    {
        ArgumentNullException.ThrowIfNull(author);
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        var temporary = FilePath + ".tmp";
        File.WriteAllText(temporary, HostNames.ToFile(list));
        File.Move(temporary, FilePath, overwrite: true);
        changes?.CommitChanges([FilePath], $"Set the host-name list ({(list.Names.Count == 0 ? "no names" : string.Join(", ", list.Names.Select(n => n.Name)))})", author);
        lock (_gate)
        {
            _list = list;
            _stamp = Stamp();
            _readAt = _clock.GetUtcNow();
            LastProblem = null;
        }
    }
}
