using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DbDataKit.Secrets;

/// <summary>
/// Scrubs registered secrets from text: the exact value plus URL-encoded, base64 and JSON-escaped
/// variants (and, for a value with slashes, each long part of it, as an address carries it), and (always)
/// connection-string credential fragments such as <c>Password=...</c> and <c>scheme://user:password@host</c>. Thread-safe.
/// <para>Registered values are kept as strings inside the redactor for the life of the process; that is
/// the unavoidable cost of text replacement.</para>
/// <para><see cref="Process"/> is the process's one redactor: every secret value the process resolves is registered with it, and
/// every log line a host writes passes through it.</para>
/// Design: docs/error-handling.md#error-handling
/// </summary>
public sealed partial class Redactor : IRedactor
{
    public const string Replacement = "***";

    /// <summary>A part of a value with slashes (a webhook address's path) shorter than this is not registered on its own: it would blank ordinary words.</summary>
    public const int MinSegmentLength = 8;

    /// <summary>
    /// The process's one redactor. The secret resolvers register each value they resolve with it, the hosting library passes every log
    /// message and exception text through it, and code that shows a failure's words redacts them with it.
    /// </summary>
    public static Redactor Process { get; } = new();

    private readonly object _gate = new();
    private readonly HashSet<string> _needles = new(StringComparer.Ordinal);
    private volatile string[] _ordered = [];

    /// <summary>Values shorter than this are not registered (they would mangle ordinary text). Default 3.</summary>
    public int MinLength { get; init; } = 3;

    public void Register(SecretValue value) => Register(value.RevealString());

    public void Register(string value)
    {
        if (string.IsNullOrEmpty(value) || value.Length < MinLength) return;
        lock (_gate)
        {
            var changed = false;
            foreach (var v in Variants(value))
                if (v.Length > 0 && _needles.Add(v)) changed = true;
            if (changed) _ordered = [.. _needles.OrderByDescending(s => s.Length)];
        }
    }

    public string Redact(string text)
    {
        if (string.IsNullOrEmpty(text)) return text;
        foreach (var needle in _ordered)
            text = text.Replace(needle, Replacement, StringComparison.Ordinal);
        // a reference (`Password=secret:state-db`, `Pwd=env:NAME`) names where the value is, not the value: it stays, so a person sees which secret it is
        text = FragmentRegex().Replace(text, m => IsReference(m.Groups["value"].Value) ? m.Value : m.Groups["key"].Value + m.Groups["eq"].Value + Replacement);
        text = UserInfoRegex().Replace(text, m => m.Groups["pre"].Value + Replacement + "@");
        return text;
    }

    private static bool IsReference(string value)
    {
        var bare = value.Length >= 2 && value[0] is '"' or '\'' or '{' && value[^1] is '"' or '\'' or '}' ? value[1..^1] : value;
        return bare.Length > 0 && !bare.Any(char.IsWhiteSpace) && SecretRef.TryParse(bare, out _);
    }

    private static IEnumerable<string> Variants(string v)
    {
        yield return v;
        yield return Uri.EscapeDataString(v);
        // an address keeps the slashes of a path: the escaped value with its slashes, and each long part of it on its own
        yield return Uri.EscapeDataString(v).Replace("%2F", "/", StringComparison.Ordinal);
        foreach (var segment in v.Split('/'))
            if (segment.Length >= MinSegmentLength && segment.Length < v.Length) yield return segment;
        yield return WebUtility.UrlEncode(v);
        yield return Convert.ToBase64String(Encoding.UTF8.GetBytes(v));
        yield return JsonEncodedText.Encode(v).ToString();
        yield return JsonEncodedText.Encode(v, System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping).ToString();
    }

    // key = value, where value is quoted, braced, or runs to ';' / end of line.
    [GeneratedRegex("(?<key>(?<![A-Za-z0-9])(?:" + CredentialKeyDetector.KeyPattern + ")(?![A-Za-z0-9]))(?<eq>\\s*=\\s*)(?<value>\"[^\"]*\"|'[^']*'|\\{[^}]*\\}|[^;\\r\\n\"']*)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FragmentRegex();

    [GeneratedRegex(@"(?<pre>://[^/:@\s]+:)[^@/\s]+@")]
    private static partial Regex UserInfoRegex();
}
