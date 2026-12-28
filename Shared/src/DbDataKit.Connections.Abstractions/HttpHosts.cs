using DbDataKit.Config;
using DbDataKit.Secrets;

namespace DbDataKit.Connections;

/// <summary>
/// The <c>hosts:</c> section of a connection of kind <c>http</c> (<c>connection/2</c>, additive): the addresses the connection may reach besides its endpoint's, the addresses carved out of them, and the addresses the sign-in also goes to. Every
/// entry is an address pattern (<see cref="HttpAddressPattern"/>): a scheme, a host that may be a wildcard, an optional port and an optional path.
/// <code>
/// hosts:
///   extra: ["https://files.vendor-cdn.net/exports/*", "https://*.blob.core.windows.net"]   # "*" alone: any https address
///   deny: ["https://backup.blob.core.windows.net"]
///   sign_in: ["https://*.blob.core.windows.net"]                                           # the endpoint's host always gets the sign-in
/// </code>
/// Design: docs/integrations.md#which-hosts-an-http-connection-may-reach
/// </summary>
[ConfigSchema(Naming = KeyNaming.SnakeCase, Description = "The addresses an HTTP connection may reach besides its endpoint's (connection/2, kind http).")]
public sealed class HttpHostsSpec
{
    /// <summary>An address pattern (<c>https://files.vendor-cdn.net/exports/*</c>, <c>https://*.blob.core.windows.net</c>) the connection may reach besides its endpoint; <c>*</c> alone reaches any <c>https</c> address.</summary>
    public List<string> Extra { get; set; } = [];

    /// <summary>An address pattern the connection never reaches, even when an entry of <see cref="Extra"/> covers it.</summary>
    public List<string> Deny { get; set; } = [];

    /// <summary>An address pattern of <see cref="Extra"/> that also gets the connection's sign-in. The endpoint's host always gets it; any other address gets it only when an entry here covers it.</summary>
    public List<string> SignIn { get; set; } = [];
}

/// <summary>Why a request's address is or is not one the connection may reach.</summary>
public enum HttpHostVerdict
{
    /// <summary>An address under the endpoint, or one an entry of <c>hosts.extra</c> covers and no entry of <c>hosts.deny</c> does.</summary>
    Allowed,

    /// <summary>No entry covers the address.</summary>
    NotListed,

    /// <summary>An entry of <c>hosts.deny</c> covers the address.</summary>
    Denied,

    /// <summary>An address on the endpoint's host with another scheme than the endpoint's or <c>https</c>.</summary>
    Scheme,

    /// <summary>An address on the endpoint's host outside the endpoint's path that no entry of <c>hosts.extra</c> covers.</summary>
    OutsidePath,
}

/// <summary>
/// One entry of a <c>hosts:</c> list: <c>scheme://host[:port][/path]</c>. The scheme is <c>http</c> or <c>https</c>. The host is a name, or a wildcard <c>*.example.com</c> that covers every name ending in <c>.example.com</c> and not
/// <c>example.com</c> itself. With no port the entry covers the scheme's default port only. With no path, or the path <c>/</c> or <c>/*</c>, it covers every path; a path covers that path exactly, or every path that starts with it when it ends in <c>*</c>. The query is not
/// compared. <c>*</c> alone covers any <c>https</c> address on any host and port, and belongs only to <c>hosts.extra</c>.
/// Design: docs/integrations.md#which-hosts-an-http-connection-may-reach
/// </summary>
public sealed record HttpAddressPattern(string Scheme, string Host, int? Port, string? Path)
{
    /// <summary>The entry that covers any <c>https</c> address: an open connection.</summary>
    public const string AnyEntry = "*";

    private static readonly HttpAddressPattern Any = new(Uri.UriSchemeHttps, "*", null, null);

    /// <summary>True for <c>*</c> alone.</summary>
    public bool IsAny => Host == "*";

    /// <summary>The entry as it is compared, or a problem that says what to write; <paramref name="anyAllowed"/> says whether <c>*</c> alone may be written.</summary>
    public static (HttpAddressPattern? Pattern, string? Problem) Parse(string entry, bool anyAllowed)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var text = entry.Trim();
        if (text == AnyEntry) return anyAllowed ? (Any, null) : (null, "`*` (any address) belongs only to `hosts.extra`.");
        var form = $"`{entry}` is not an address pattern: write a scheme, a host and an optional port and path, such as `https://files.vendor-cdn.net/exports/*` or `https://*.blob.core.windows.net`.";
        var schemeEnd = text.IndexOf("://", StringComparison.Ordinal);
        if (schemeEnd < 0) return (null, form);
        var scheme = text[..schemeEnd].ToLowerInvariant();
        if (scheme is not ("http" or "https")) return (null, $"`{entry}` has the scheme `{text[..schemeEnd]}`: an HTTP connection reaches `https` or `http` addresses.");
        var rest = text[(schemeEnd + 3)..];
        var slash = rest.IndexOf('/', StringComparison.Ordinal);
        var authority = slash < 0 ? rest : rest[..slash];
        var path = slash < 0 ? null : rest[slash..];
        if (path is "/*" or "/") path = null;
        if (authority.Contains('@', StringComparison.Ordinal)) return (null, $"`{entry}` holds a user name: a login is never part of an address; it is the connection's `sign_in`.");
        if (path is not null && (path.Contains('?', StringComparison.Ordinal) || path.Contains('#', StringComparison.Ordinal) || path.Any(char.IsWhiteSpace)
            || path.IndexOf('*', StringComparison.Ordinal) is var star && star >= 0 && star != path.Length - 1 || path.Split('/').Contains("..")))
            return (null, $"`{entry}` has a path with a query, a space, `..` or a `*` before its end: a path is compared as it is, and `*` at its end covers every path under it.");
        int? port = null;
        var colon = authority.LastIndexOf(':');
        if (colon >= 0)
        {
            if (!int.TryParse(authority[(colon + 1)..], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var p) || p is < 1 or > 65535)
                return (null, $"`{entry}` has a port that is not a number from 1 to 65535.");
            port = p;
            authority = authority[..colon];
        }
        var name = authority.StartsWith("*.", StringComparison.Ordinal) ? authority[2..] : authority;
        if (name.Length == 0 || name.Length > DnsName.MaxLength || name.StartsWith('.') || name.StartsWith('-') || name.Contains("..", StringComparison.Ordinal)
            || !name.All(c => c is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '-' or '.'))
            return (null, form);
        return (new HttpAddressPattern(scheme, HttpHostList.Normal(authority), port == DefaultPort(scheme) ? null : port, path), null);
    }

    /// <summary>Whether the pattern covers <paramref name="address"/>, an absolute address.</summary>
    public bool Covers(Uri address)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (address.Scheme != Scheme) return false;
        if (IsAny) return true;
        if (!HttpHostList.Covers(Host, HttpHostList.Normal(address.Host))) return false;
        if (address.Port != (Port ?? DefaultPort(Scheme))) return false;
        return Path is null || (Path.EndsWith('*') ? address.AbsolutePath.StartsWith(Path[..^1], StringComparison.Ordinal) : address.AbsolutePath == Path);
    }

    /// <summary>Whether every address <paramref name="other"/> covers, this pattern covers too.</summary>
    public bool Contains(HttpAddressPattern other)
    {
        ArgumentNullException.ThrowIfNull(other);
        if (Scheme != other.Scheme) return false;
        if (IsAny) return true;
        if (other.IsAny) return false;
        var hosts = Host == other.Host
            || Host.StartsWith("*.", StringComparison.Ordinal) && (other.Host.StartsWith("*.", StringComparison.Ordinal) ? other.Host[1..].EndsWith(Host[1..], StringComparison.Ordinal) : HttpHostList.Covers(Host, other.Host));
        if (!hosts || Port != other.Port) return false;
        if (Path is null) return true;
        if (other.Path is null) return false;
        return Path.EndsWith('*') ? other.Path.TrimEnd('*').StartsWith(Path[..^1], StringComparison.Ordinal) : Path == other.Path;
    }

    /// <summary>Whether the pattern covers <paramref name="host"/> on any of its paths: what a client certificate, offered per host, may follow.</summary>
    internal bool CoversHost(string host) => !IsAny && Path is null && HttpHostList.Covers(Host, host);

    private static int DefaultPort(string scheme) => scheme == Uri.UriSchemeHttps ? 443 : 80;

    /// <summary>The entry as it reads: <c>https://files.vendor-cdn.net/exports/*</c>.</summary>
    public override string ToString() => IsAny ? AnyEntry : $"{Scheme}://{Host}{(Port is { } p ? ":" + p.ToString(System.Globalization.CultureInfo.InvariantCulture) : "")}{Path}";
}

/// <summary>
/// The addresses one HTTP connection may reach and the addresses its sign-in goes to, made from its <see cref="HttpHostsSpec"/> and the address of its endpoint. The endpoint's host is reached under the endpoint's path, with the
/// endpoint's scheme or <c>https</c>, on any port (the service's outbound list checks it); any other address only when an entry of <c>hosts.extra</c> covers it. A deny entry wins over every other entry. A host is compared without case
/// and without a trailing dot.
/// </summary>
public sealed class HttpHostList
{
    /// <summary>The entry of <see cref="HttpHostsSpec.Extra"/> that makes an open connection.</summary>
    public const string AnyHost = HttpAddressPattern.AnyEntry;

    private readonly string _baseHost;
    private readonly string _baseScheme;
    private readonly string _basePath;
    private readonly HttpAddressPattern[] _extra;
    private readonly HttpAddressPattern[] _deny;
    private readonly HttpAddressPattern[] _signIn;

    /// <param name="endpoint">The endpoint's address; for an API, with the trailing slash its relative paths are resolved under.</param>
    /// <param name="spec">The <c>hosts:</c> section, already checked by the loader: an entry that does not parse is left out.</param>
    public HttpHostList(Uri endpoint, HttpHostsSpec? spec = null)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        _baseHost = Normal(endpoint.Host);
        _baseScheme = endpoint.Scheme;
        _basePath = endpoint.AbsolutePath;
        _extra = Patterns(spec?.Extra, anyAllowed: true);
        _deny = Patterns(spec?.Deny, anyAllowed: false);
        _signIn = Patterns(spec?.SignIn, anyAllowed: false);
    }

    private static HttpAddressPattern[] Patterns(List<string>? entries, bool anyAllowed) =>
        [.. (entries ?? []).Select(e => HttpAddressPattern.Parse(e, anyAllowed).Pattern).OfType<HttpAddressPattern>()];

    /// <summary>The endpoint's host, which is always reached and always signed in to.</summary>
    public string EndpointHost => _baseHost;

    /// <summary>True when <c>hosts.extra</c> holds <c>*</c>: the connection may reach any <c>https</c> address but the denied ones.</summary>
    public bool IsOpen => _extra.Any(p => p.IsAny);

    /// <summary>Whether a definition's section makes an open connection (<c>hosts.extra</c> holds <c>*</c>).</summary>
    public static bool IsOpenSpec(HttpHostsSpec? spec) => spec?.Extra.Any(e => e.Trim() == AnyHost) == true;

    /// <summary>Whether the connection may send a request to <paramref name="address"/>; a relative address is the endpoint's.</summary>
    public HttpHostVerdict Check(Uri address)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (!address.IsAbsoluteUri) return HttpHostVerdict.Allowed;
        if (_deny.Any(d => d.Covers(address))) return HttpHostVerdict.Denied;
        var onEndpoint = Normal(address.Host) == _baseHost;
        if (onEndpoint)
        {
            if (address.Scheme != _baseScheme && address.Scheme != Uri.UriSchemeHttps) return HttpHostVerdict.Scheme;
            if (address.AbsolutePath.StartsWith(_basePath, StringComparison.Ordinal)) return HttpHostVerdict.Allowed;
        }
        if (_extra.Any(e => e.Covers(address))) return HttpHostVerdict.Allowed;
        return onEndpoint ? HttpHostVerdict.OutsidePath : HttpHostVerdict.NotListed;
    }

    /// <summary>Whether a request to <paramref name="address"/> carries the connection's sign-in: the endpoint's host, or an address an entry of <c>hosts.sign_in</c> covers. A relative address is the endpoint's.</summary>
    public bool SignsIn(Uri? address)
    {
        if (address is null || !address.IsAbsoluteUri) return true;
        return Normal(address.Host) == _baseHost || _signIn.Any(s => s.Covers(address));
    }

    /// <summary>Whether a TLS connection to <paramref name="host"/> is offered the connection's client certificate: the endpoint's host, or a host an entry of <c>hosts.sign_in</c> with no path covers (a certificate is offered per host, not per path).</summary>
    public bool SignsInHost(string host) => Normal(host) is var h && (h == _baseHost || _signIn.Any(s => s.CoversHost(h)));

    /// <summary>Whether <paramref name="entry"/> (a host, or a wildcard <c>*.name</c>) covers <paramref name="host"/>; both already normal.</summary>
    public static bool Covers(string entry, string host) =>
        entry.StartsWith("*.", StringComparison.Ordinal) ? host.EndsWith(entry[1..], StringComparison.Ordinal) && host.Length > entry.Length - 1 : entry == host;

    /// <summary>A host or an entry as it is compared: trimmed, lower case, with no trailing dot.</summary>
    public static string Normal(string host) => host.Trim().TrimEnd('.').ToLowerInvariant();
}
