using System.Text.RegularExpressions;

namespace DbDataKit.Secrets;

public enum CredentialFindingKind
{
    /// <summary>A key such as Password/Pwd/AccountKey holds a literal value.</summary>
    CredentialKey,
    /// <summary><c>Authentication=</c> selects a password-based mode (the value is not itself a secret).</summary>
    PasswordAuthenticationMode,
    /// <summary>A URL such as <c>scheme://user:password@host</c>.</summary>
    UrlUserInfo,
}

/// <param name="Key">The offending key (or "url-userinfo"). Never contains the value.</param>
/// <param name="Kind">What was found.</param>
public sealed record CredentialFinding(string Key, CredentialFindingKind Kind);

/// <summary>
/// Finds plaintext credentials in connection strings and property bags. Keys are matched as whole
/// keys (the token before '='), so a value that merely mentions a password is not flagged. A value
/// that is itself a <see cref="SecretRef"/> is not a plaintext credential.
/// </summary>
public static partial class CredentialKeyDetector
{
    /// <summary>Normalised (lower-case, no space/_/-/.) keys matched exactly.</summary>
    private static readonly HashSet<string> ExactKeys = new(StringComparer.Ordinal)
    {
        "password", "pwd", "passwd", "pass", "secret", "accountkey", "apikey", "token", "sas", "pat",
        "sastoken", "sharedaccesskey", "sharedaccesssignature", "accesskey", "secretkey", "clientsecret",
        "accesstoken", "authtoken", "bearertoken", "privatekey", "keypassword", "certificatepassword", "signingkey",
    };

    private static readonly string[] ContainsFragments =
        ["password", "passwd", "secret", "apikey", "accountkey", "sastoken", "accesstoken", "authtoken", "privatekey"];

    private static readonly string[] SuffixFragments = ["token", "pwd"];

    /// <summary>Regex alternation of connection-string credential keys, for scrubbing free text.</summary>
    public const string KeyPattern =
        @"pass[ _-]?word|pass[ _-]?wd|pwd|secret|account[ _-]?key|api[ _-]?key|access[ _-]?token|auth[ _-]?token|token|sas[ _-]?token|sas|shared[ _-]?access[ _-]?key|shared[ _-]?access[ _-]?signature|pat";

    private static string Normalize(string key) =>
        key.Trim().Replace(" ", "").Replace("_", "").Replace("-", "").Replace(".", "").ToLowerInvariant();

    /// <summary>True when the key names a credential (strict whole-key match: the connection-string rule).</summary>
    public static bool IsCredentialKey(string key) => ExactKeys.Contains(Normalize(key));

    /// <summary>Broader rule for property bags and config keys: also keys containing e.g. "password" ("DbPassword"). Keys ending in "Ref" are references, not secrets.</summary>
    public static bool IsCredentialPropertyKey(string key)
    {
        var n = Normalize(key);
        if (n.Length == 0) return false;
        if (ExactKeys.Contains(n)) return true;
        if (n.EndsWith("ref", StringComparison.Ordinal) || n.EndsWith("secretname", StringComparison.Ordinal)) return false;
        return ContainsFragments.Any(f => n.Contains(f, StringComparison.Ordinal))
            || SuffixFragments.Any(f => n.EndsWith(f, StringComparison.Ordinal));
    }

    public static bool ContainsCredential(string connectionString, bool allowReferences = true) =>
        FindInConnectionString(connectionString, allowReferences).Count > 0;

    public static IReadOnlyList<CredentialFinding> FindInConnectionString(string? connectionString, bool allowReferences = true)
    {
        var findings = new List<CredentialFinding>();
        if (string.IsNullOrWhiteSpace(connectionString)) return findings;

        foreach (var (key, value) in ConnectionStringParser.Parse(connectionString))
        {
            if (IsCredentialKey(key))
            {
                if (IsPlaintext(value, allowReferences)) findings.Add(new(key, CredentialFindingKind.CredentialKey));
            }
            else if (Normalize(key) == "authentication" && Normalize(value).Contains("password", StringComparison.Ordinal))
            {
                findings.Add(new(key, CredentialFindingKind.PasswordAuthenticationMode));
            }
        }
        if (UrlUserInfoRegex().IsMatch(connectionString))
            findings.Add(new("url-userinfo", CredentialFindingKind.UrlUserInfo));
        return findings;
    }

    /// <summary>Checks a property bag (e.g. a connection's <c>Properties</c>); values that are secret refs or empty pass.</summary>
    public static IReadOnlyList<CredentialFinding> FindInProperties(
        IEnumerable<KeyValuePair<string, string?>> properties, bool allowReferences = true)
    {
        var findings = new List<CredentialFinding>();
        foreach (var (key, value) in properties)
        {
            if (IsCredentialPropertyKey(key))
            {
                if (IsPlaintext(value, allowReferences)) findings.Add(new(key, CredentialFindingKind.CredentialKey));
            }
            else if (value is not null && value.Contains('=') && value.Contains(';'))
            {
                findings.AddRange(FindInConnectionString(value, allowReferences)); // nested connection string
            }
        }
        return findings;
    }

    /// <summary>
    /// Finds the keys of a YAML text whose value is a literal credential: a key that <see cref="IsCredentialKey"/> names (<c>password</c>,
    /// <c>certificatePassword</c>, <c>signingKey</c>) holding a value that is not a <see cref="SecretRef"/>, in block and in flow mappings. A boolean, a
    /// number or an empty value is not a credential. Reads lines, not the YAML tree, so it answers for a file the strict reader would refuse.
    /// </summary>
    public static IReadOnlyList<(string Key, int Line)> FindInYaml(string? text)
    {
        var findings = new List<(string, int)>();
        if (string.IsNullOrEmpty(text)) return findings;
        var lines = text.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            foreach (Match m in YamlPairRegex().Matches(lines[i]))
            {
                var key = m.Groups["key"].Value;
                if (!IsCredentialKey(key)) continue;
                var value = m.Groups["value"].Value.Trim();
                if (value.Length >= 2 && (value[0] == '\'' || value[0] == '"') && value[^1] == value[0]) value = value[1..^1];
                if (value.Length == 0 || value is "~" || bool.TryParse(value, out _) || value.Equals("null", StringComparison.OrdinalIgnoreCase)
                    || double.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out _)) continue;
                if (IsPlaintext(value, allowReferences: true)) findings.Add((key, i + 1));
            }
        }
        return findings;
    }

    /// <summary>
    /// The first secret's value written out in a YAML settings or configuration file, named by its key and line (never the value), or null when there
    /// is none: a credential key with a literal value (<see cref="FindInYaml"/>), or a connection string under <c>connection</c>,
    /// <c>connection_string</c> or <c>connectionString</c> whose credential key (<c>Password=</c>, <c>Pwd=</c>) holds a literal value, named as
    /// <c>connection: Password</c>. A value that is a secret reference is not one. This is the rule by which a secret's value never enters the console's
    /// configuration repository nor a backup.
    /// </summary>
    public static (string Key, int Line)? FindLiteralInYaml(string? text)
    {
        if (FindInYaml(text) is [var found, ..]) return found;
        var lines = (text ?? "").Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            // a block entry takes the rest of the line (a connection string may hold commas and braces); a flow mapping's entry ends at `,` or `}`
            var block = YamlConnectionLineRegex().Match(lines[i]);
            foreach (var match in block.Success ? [block] : YamlConnectionRegex().Matches(lines[i]).ToArray())
            {
                var value = match.Groups["value"].Value.Trim();
                if (value.Length >= 2 && (value[0] == '\'' || value[0] == '"') && value[^1] == value[0]) value = value[1..^1].Replace("''", "'", StringComparison.Ordinal);
                if (FindInConnectionString(value).FirstOrDefault(f => f.Kind != CredentialFindingKind.PasswordAuthenticationMode) is { } finding)
                    return ($"{match.Groups["key"].Value}: {finding.Key}", i + 1);
            }
        }
        return null;
    }

    [GeneratedRegex(@"(?:^|[\s{,-])(?<key>connection|connection_string|connectionString)\s*:\s+(?![{\[])(?<value>'(?:[^']|'')*'|""[^""]*""|[^,}#\r\n]*)")]
    private static partial Regex YamlConnectionRegex();

    [GeneratedRegex(@"^\s*(?:-\s+)?(?<key>connection|connection_string|connectionString)\s*:\s+(?![{\[])(?<value>.+?)\s*$")]
    private static partial Regex YamlConnectionLineRegex();

    [GeneratedRegex(@"(?:^|[\s{,-])(?<key>[A-Za-z_][\w-]*)\s*:\s+(?![{\[])(?<value>'[^']*'|""[^""]*""|[^,}#\r\n]*)")]
    private static partial Regex YamlPairRegex();

    private static bool IsPlaintext(string? value, bool allowReferences) =>
        !string.IsNullOrWhiteSpace(value) && !(allowReferences && SecretRef.LooksLikeRef(value.Trim()));

    [GeneratedRegex(@"://[^/:@\s]+:[^@/\s]+@")]
    private static partial Regex UrlUserInfoRegex();
}

/// <summary>Minimal connection-string tokenizer: ';' separated, values may be '...', "..." or {...} quoted.</summary>
internal static class ConnectionStringParser
{
    public static IEnumerable<(string Key, string Value)> Parse(string text)
    {
        foreach (var t in ParseSpans(text)) yield return (t.Key, t.Value);
    }

    /// <summary>Like <see cref="Parse"/> but also yields the span of the raw value token (quotes included).</summary>
    public static IEnumerable<(string Key, string Value, int Start, int End)> ParseSpans(string text)
    {
        var i = 0;
        while (i < text.Length)
        {
            var eq = -1;
            for (var j = i; j < text.Length && text[j] != ';'; j++)
            {
                if (text[j] == '=') { eq = j; break; }
            }
            if (eq < 0)
            {
                var skip = text.IndexOf(';', i);
                if (skip < 0) yield break;
                i = skip + 1;
                continue;
            }
            var key = text[i..eq].Trim();
            var k = eq + 1;
            while (k < text.Length && text[k] == ' ') k++;
            string value;
            int tokenEnd;
            if (k < text.Length && (text[k] == '"' || text[k] == '\'' || text[k] == '{'))
            {
                var close = text[k] == '{' ? '}' : text[k];
                var e = k + 1;
                while (e < text.Length)
                {
                    if (text[e] == close)
                    {
                        if (close != '}' && e + 1 < text.Length && text[e + 1] == close) { e += 2; continue; }
                        break;
                    }
                    e++;
                }
                e = Math.Min(e, text.Length);
                value = text[(k + 1)..e];
                tokenEnd = Math.Min(e + 1, text.Length);
                var next = text.IndexOf(';', e);
                i = next < 0 ? text.Length : next + 1;
            }
            else
            {
                var semi = text.IndexOf(';', k);
                tokenEnd = semi < 0 ? text.Length : semi;
                value = text[k..tokenEnd].Trim();
                i = semi < 0 ? text.Length : semi + 1;
            }
            if (key.Length > 0) yield return (key, value, k, tokenEnd);
        }
    }
}
