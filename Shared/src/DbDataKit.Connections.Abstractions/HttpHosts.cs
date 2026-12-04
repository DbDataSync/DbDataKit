using DbDataKit.Config;

namespace DbDataKit.Connections;

/// <summary>
/// The <c>hosts:</c> section of a connection of kind <c>http</c> (<c>connection/2</c>, additive): the hosts the connection may reach besides its endpoint's, the hosts carved out of a wildcard, and the hosts the sign-in also goes to.
/// <code>
/// hosts:
///   extra: [files.vendor-cdn.net, "*.blob.core.windows.net"]   # "*" alone: the connection reaches any host
///   deny: [backup.blob.core.windows.net]
///   sign_in: [auth.vendor.com]                                # the endpoint's host always gets the sign-in
/// </code>
/// Design: docs/integrations.md#which-hosts-an-http-connection-may-reach
/// </summary>
[ConfigSchema(Naming = KeyNaming.SnakeCase, Description = "The hosts an HTTP connection may reach besides its endpoint's (connection/2, kind http).")]
public sealed class HttpHostsSpec
{
    /// <summary>A host (<c>files.vendor-cdn.net</c>) or a wildcard (<c>*.blob.core.windows.net</c>, every name under it) the connection may reach besides its endpoint's host; <c>*</c> alone reaches any host.</summary>
    public List<string> Extra { get; set; } = [];

    /// <summary>A host or a wildcard the connection never reaches, even when an entry of <see cref="Extra"/> covers it.</summary>
    public List<string> Deny { get; set; } = [];

    /// <summary>A host or a wildcard of <see cref="Extra"/> that also gets the connection's sign-in. The endpoint's host always gets it; any other host gets it only when listed here.</summary>
    public List<string> SignIn { get; set; } = [];
}

/// <summary>Why a request's address is or is not one the connection may reach.</summary>
public enum HttpHostVerdict
{
    /// <summary>The endpoint's host, or a host an entry of <c>hosts.extra</c> covers and no entry of <c>hosts.deny</c> does.</summary>
    Allowed,

    /// <summary>No entry covers the host.</summary>
    NotListed,

    /// <summary>An entry of <c>hosts.deny</c> covers the host.</summary>
    Denied,

    /// <summary>The address is not <c>https</c>, nor the scheme of the endpoint.</summary>
    Scheme,
}

/// <summary>
/// The hosts one HTTP connection may reach and the hosts its sign-in goes to, made from its <see cref="HttpHostsSpec"/> and the address of its endpoint. A host is compared without case and without a trailing dot; a wildcard <c>*.example.com</c> covers every name that
/// ends in <c>.example.com</c> and not <c>example.com</c> itself; a deny entry wins over every other entry. An address on another host than the endpoint's must use <c>https</c>, or the endpoint's own scheme. The port is not compared: the outbound list of the service checks it.
/// </summary>
public sealed class HttpHostList
{
    /// <summary>The entry of <see cref="HttpHostsSpec.Extra"/> that makes an open connection.</summary>
    public const string AnyHost = "*";

    private readonly string _baseHost;
    private readonly string _baseScheme;
    private readonly string[] _extra;
    private readonly string[] _deny;
    private readonly string[] _signIn;

    public HttpHostList(Uri endpoint, HttpHostsSpec? spec = null)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        _baseHost = Normal(endpoint.Host);
        _baseScheme = endpoint.Scheme;
        _extra = [.. (spec?.Extra ?? []).Select(Normal)];
        _deny = [.. (spec?.Deny ?? []).Select(Normal)];
        _signIn = [.. (spec?.SignIn ?? []).Select(Normal)];
    }

    /// <summary>The endpoint's host, which is always reached and always signed in to.</summary>
    public string EndpointHost => _baseHost;

    /// <summary>True when <c>hosts.extra</c> holds <c>*</c>: the connection may reach any host but the denied ones.</summary>
    public bool IsOpen => _extra.Contains(AnyHost);

    /// <summary>Whether a definition's section makes an open connection (<c>hosts.extra</c> holds <c>*</c>).</summary>
    public static bool IsOpenSpec(HttpHostsSpec? spec) => spec?.Extra.Any(e => e.Trim() == AnyHost) == true;

    /// <summary>Whether the connection may send a request to <paramref name="address"/>, an absolute address.</summary>
    public HttpHostVerdict Check(Uri address)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (!address.IsAbsoluteUri) return HttpHostVerdict.Allowed;
        var host = Normal(address.Host);
        if (_deny.Any(d => Covers(d, host))) return HttpHostVerdict.Denied;
        if (host == _baseHost) return address.Scheme == _baseScheme || address.Scheme == Uri.UriSchemeHttps ? HttpHostVerdict.Allowed : HttpHostVerdict.Scheme;
        if (!_extra.Any(e => e == AnyHost || Covers(e, host))) return HttpHostVerdict.NotListed;
        return address.Scheme == Uri.UriSchemeHttps || address.Scheme == _baseScheme ? HttpHostVerdict.Allowed : HttpHostVerdict.Scheme;
    }

    /// <summary>Whether a request to <paramref name="address"/> carries the connection's sign-in: the endpoint's host, or a host an entry of <c>hosts.sign_in</c> covers. A relative address is the endpoint's.</summary>
    public bool SignsIn(Uri? address)
    {
        if (address is null || !address.IsAbsoluteUri) return true;
        var host = Normal(address.Host);
        return host == _baseHost || _signIn.Any(s => Covers(s, host));
    }

    /// <summary>Whether <paramref name="entry"/> (a host, or a wildcard <c>*.name</c>) covers <paramref name="host"/>; both already normal.</summary>
    public static bool Covers(string entry, string host) =>
        entry.StartsWith("*.", StringComparison.Ordinal) ? host.EndsWith(entry[1..], StringComparison.Ordinal) && host.Length > entry.Length - 1 : entry == host;

    /// <summary>A host or an entry as it is compared: trimmed, lower case, with no trailing dot.</summary>
    public static string Normal(string host) => host.Trim().TrimEnd('.').ToLowerInvariant();

    /// <summary>
    /// What is wrong with an entry of the section, or null: an entry is a host name (letters, digits, dashes and dots) or a wildcard <c>*.</c> followed by one; <c>*</c> alone is <paramref name="anyAllowed"/> only. No scheme, port, path or spaces: the endpoint's scheme and the
    /// service's outbound list say the rest.
    /// </summary>
    public static string? Problem(string entry, bool anyAllowed)
    {
        var text = entry.Trim();
        if (text == AnyHost) return anyAllowed ? null : "`*` (any host) belongs only to `hosts.extra`.";
        var name = text.StartsWith("*.", StringComparison.Ordinal) ? text[2..] : text;
        if (name.Length == 0 || name.Length > 253 || name.StartsWith('.') || name.StartsWith('-') || name.Contains("..", StringComparison.Ordinal)
            || !name.All(c => c is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '-' or '.'))
            return $"`{entry}` is not a host name or a wildcard such as `*.blob.core.windows.net`: write the host alone, with no scheme, port, path or spaces.";
        return null;
    }
}
