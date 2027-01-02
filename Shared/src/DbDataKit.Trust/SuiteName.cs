using System.Text.RegularExpressions;
using DbDataKit.Hosting.Startup;
using DbDataKit.Secrets;

namespace DbDataKit.Trust;

/// <summary>
/// The kinds of the suite's peers, as a suite certificate names them. A join names its product (<c>runner</c>, <c>proxy-x64</c>); <see cref="ForProduct"/>
/// turns it into the kind its certificate carries, so the ODBC proxy's two programs are both <see cref="Proxy"/>.
/// Design: docs/suite-trust.md#a-trusted-suite-peers-certificate
/// </summary>
public static class SuiteKinds
{
    public const string Console = "console";
    public const string Gateway = "gateway";
    public const string Runner = "runner";
    public const string Workspace = "workspace";
    public const string Proxy = "proxy";
    public const string Host = "host";

    /// <summary>An OpenBao node; its group is its zone. Copying secrets to another zone is a job of the source zone's vault nodes, under this kind.</summary>
    public const string Vault = "vault";

    /// <summary>
    /// The program on the host of a machine that holds a vault node, which writes the zone's OpenBao rules from the signed policy; its group is its zone.
    /// Its certificate is the only one the cluster's role for writing rules takes, and its key stays in the host's key folder, never in the node's container.
    /// Design: docs/vaults.md#the-zones-rules
    /// </summary>
    public const string Reconciler = "reconciler";

    /// <summary>The group an ODBC proxy joins when its join token names none: a caller's connection names a proxy by its group, so a proxy always has one.</summary>
    public const string ProxyDefaultGroup = "windows";

    /// <summary>
    /// The group a peer of <paramref name="kind"/> is in when neither it nor its join token names one: <see cref="ProxyDefaultGroup"/> for a proxy,
    /// the group a server's settings default to (<see cref="ServerGroup.Default"/>, <c>main</c>) for a Gateway and a Runner, none for the kinds that
    /// have no group. A vault node's and a reconciler's group is their zone, which is always named.
    /// </summary>
    public static string? DefaultGroup(string? kind) => kind switch
    {
        Proxy => ProxyDefaultGroup,
        Gateway or Runner => ServerGroup.Default,
        _ => null,
    };

    /// <summary>
    /// Whether a peer of <paramref name="kind"/> is always in a group, so its name has a group segment: a Gateway, a Runner, an ODBC proxy, a vault
    /// node and a reconciler (whose group is their zone). A console, a host and a Workspace are in none, so their names never have one.
    /// </summary>
    public static bool Grouped(string? kind) => kind is Gateway or Runner or Proxy or Vault or Reconciler;

    /// <summary>
    /// The group segment of the name of a peer of <paramref name="kind"/> that joined in <paramref name="group"/>: the group, or
    /// <see cref="DefaultGroup"/> when none was named, for a kind that has groups; null for a kind that has none (a Workspace's entry may carry a group
    /// its server's settings name, and its name still has no group segment).
    /// </summary>
    public static string? NameGroup(string kind, string? group) => Grouped(kind) ? (string.IsNullOrEmpty(group) ? DefaultGroup(kind) : group) : null;

    /// <summary>Every kind, in the order the docs list them.</summary>
    public static IReadOnlyList<string> All { get; } = [Console, Gateway, Runner, Workspace, Proxy, Host, Vault, Reconciler];

    /// <summary>
    /// The kinds a server joins as by its own join token: the signer's server join issues a certificate only for one of these, and only one of these
    /// may read secrets or proxy sources by the policy. A host joins by the machine's join, and a console, a vault node and a reconciler are issued
    /// their certificates by calls of their own, so a token of any other kind never makes one of theirs.
    /// Design: docs/suite-trust.md#joining
    /// </summary>
    public static IReadOnlyList<string> Servers { get; } = [Gateway, Runner, Workspace, Proxy];

    /// <summary>Whether <paramref name="kind"/> is one of <see cref="Servers"/>.</summary>
    public static bool IsServer([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] string? kind) => kind is not null && Servers.Contains(kind);

    /// <summary>The kind of a peer that joins as <paramref name="product"/> (a service's data folder: <c>gateway</c>, <c>proxy-x32</c>); null for a product that is no peer.</summary>
    public static string? ForProduct(string? product) =>
        product == SuiteServices.Gateway.DataFolder ? Gateway
        : product == SuiteServices.Runner.DataFolder ? Runner
        : product == SuiteServices.Workspace.DataFolder ? Workspace
        : product == SuiteServices.OdbcProxy64.DataFolder || product == SuiteServices.OdbcProxy32.DataFolder ? Proxy
        : product == Host ? Host
        : null;
}

/// <summary>
/// The suite's trust domain: the name every peer's SPIFFE ID starts with (<c>spiffe://suite.example.com/...</c>). The administrator gives it when the
/// signer first makes the suite's root, or the signer makes one (<c>dbdatakit-7f3a9c21e0b4</c>). The root's certificate carries it as its one URI,
/// <c>spiffe://&lt;trust domain&gt;</c>, so every peer reads it from the root it already pins, and it never changes while the root stands.
/// Design: docs/suite-trust.md#a-trusted-suite-peers-certificate
/// </summary>
public static partial class SuiteTrustDomain
{
    /// <summary>The longest trust domain, in bytes, as SPIFFE allows.</summary>
    public const int MaxLength = 255;

    /// <summary>Null when <paramref name="domain"/> is a trust domain (lower-case letters, digits, <c>.</c>, <c>-</c> and <c>_</c>, at most
    /// <see cref="MaxLength"/>); otherwise why not, in words that end in what to write.</summary>
    public static string? Problem(string? domain) =>
        string.IsNullOrEmpty(domain) ? "the trust domain is empty: give a name such as suite.example.com"
        : domain.Length > MaxLength ? $"the trust domain '{domain[..32]}...' is longer than {MaxLength} characters"
        : !Pattern().IsMatch(domain) ? $"the trust domain '{domain}' is not lower-case letters, digits and . - _ (such as suite.example.com)"
        : domain.Split('.').Any(p => p.Length == 0) ? $"the trust domain '{domain}' has an empty part between dots (such as suite.example.com)"
        : null;

    /// <summary>A new trust domain for a suite whose administrator named none: <c>dbdatakit-</c> and 12 random hex digits.</summary>
    public static string Generate() => "dbdatakit-" + Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(6));

    /// <summary>The URI the suite's root carries: <c>spiffe://&lt;trust domain&gt;</c>.</summary>
    public static string Uri(string domain) => SuiteName.Scheme + "://" + domain;

    /// <summary>The trust domain in <paramref name="uri"/> (<c>spiffe://suite.example.com</c>), or null when it is not one.</summary>
    public static string? Parse(string? uri)
    {
        var prefix = SuiteName.Scheme + "://";
        if (uri is null || !uri.StartsWith(prefix, StringComparison.Ordinal)) return null;
        var domain = uri[prefix.Length..];
        return Problem(domain) is null ? domain : null;
    }

    [GeneratedRegex("^[a-z0-9._-]+$")]
    private static partial Regex Pattern();
}

/// <summary>
/// Who a suite certificate is: its SPIFFE ID, <c>spiffe://&lt;trust domain&gt;/&lt;kind&gt;/&lt;group&gt;/&lt;instance&gt;</c>, such as
/// <c>spiffe://suite.example.com/runner/eu/runner-4f2a</c>. A kind has a group or has none, always the same (<see cref="SuiteKinds.Grouped"/>): a
/// console, a host and a Workspace have no group segment (<c>spiffe://suite.example.com/workspace/workspace-91c0</c>). A group or an instance is
/// letters, digits and <c>. _ -</c>, never <c>.</c> or <c>..</c> alone, and has no <c>/</c> and no glob character (<c>* ? [ ]</c>), so a name reads
/// back one way only and a rule that matches names by pattern (OpenBao's <c>allowed_uri_sans</c>) cannot be widened by one.
/// Design: docs/suite-trust.md#a-trusted-suite-peers-certificate
/// </summary>
/// <param name="Domain">The suite's trust domain (<see cref="SuiteTrustDomain"/>).</param>
/// <param name="Kind">One of <see cref="SuiteKinds.All"/>.</param>
/// <param name="Group">The peer's group; null for a kind that has none.</param>
/// <param name="Instance">The instance id the console knows the peer by (a host's id for a host).</param>
public sealed partial record SuiteName(string Domain, string Kind, string? Group, string Instance)
{
    /// <summary>The URI scheme of a suite name: SPIFFE's.</summary>
    public const string Scheme = "spiffe";

    /// <summary>The scheme of the names of an earlier release (<c>dbdatakit:runner:eu:runner-1</c>), which a peer refuses, naming it.</summary>
    public const string OldScheme = "dbdatakit";

    /// <summary>A name from its parts; throws <see cref="ArgumentException"/> naming the part that is not one.</summary>
    public static SuiteName Of(string domain, string kind, string? group, string instance)
    {
        if (SuiteTrustDomain.Problem(domain) is { } badDomain) throw new ArgumentException(Capital(badDomain) + ".", nameof(domain));
        if (!SuiteKinds.All.Contains(kind)) throw new ArgumentException($"'{kind}' is not a kind of the suite's peers: {string.Join(", ", SuiteKinds.All)}.", nameof(kind));
        if (SuiteKinds.Grouped(kind))
        {
            if (string.IsNullOrEmpty(group)) throw new ArgumentException($"A {kind} is always in a group, and its name names none.", nameof(group));
            if (!IsGroup(group)) throw new ArgumentException($"The group '{group}' is not letters, digits and . _ -, up to 64, and not . or .. alone.", nameof(group));
        }
        else if (!string.IsNullOrEmpty(group)) throw new ArgumentException($"A {kind} is in no group, and its name names the group '{group}'.", nameof(group));
        if (!IsInstance(instance))
            throw new ArgumentException($"The instance '{instance}' is not letters, digits and . _ -, up to {DnsName.MaxLength}, and not . or .. alone.", nameof(instance));
        return new SuiteName(domain, kind, SuiteKinds.Grouped(kind) ? group : null, instance);
    }

    /// <summary>Whether <paramref name="group"/> is a group name: letters, digits and <c>. _ -</c>, up to 64, and not <c>.</c> or <c>..</c> alone.</summary>
    public static bool IsGroup(string? group) => group is { Length: > 0 } g && GroupPattern().IsMatch(g) && g is not ("." or "..");

    /// <summary>Whether <paramref name="instance"/> is an instance name: letters, digits and <c>. _ -</c>, as long as a DNS name, and not <c>.</c> or <c>..</c> alone.</summary>
    public static bool IsInstance(string? instance) =>
        instance is { Length: > 0 } i && i.Length <= DnsName.MaxLength && InstancePattern().IsMatch(i) && i is not ("." or "..");

    /// <summary>The name as the certificate carries it: its SPIFFE ID.</summary>
    public override string ToString() => Group is null ? $"{Scheme}://{Domain}/{Kind}/{Instance}" : $"{Scheme}://{Domain}/{Kind}/{Group}/{Instance}";

    /// <summary>The name in <paramref name="text"/>, or null when it is not one.</summary>
    public static SuiteName? Parse(string? text) => Read(text, out _);

    /// <summary>The name in <paramref name="text"/>, or null with why it is not one (a name of an earlier release is named as one).</summary>
    public static SuiteName? Read(string? text, out string? problem)
    {
        problem = null;
        if (text is null) { problem = "there is no name"; return null; }
        if (text.StartsWith(OldScheme + ":", StringComparison.Ordinal))
        {
            problem = $"'{text}' is a suite name of an earlier release; names are {Scheme}://<trust domain>/<kind>/... now, so set the install up again and join each server and machine again";
            return null;
        }
        var prefix = Scheme + "://";
        if (!text.StartsWith(prefix, StringComparison.Ordinal)) { problem = $"'{text}' is not a {Scheme}:// name"; return null; }
        var parts = text[prefix.Length..].Split('/');
        if (parts.Length < 3) { problem = $"'{text}' names no kind and instance"; return null; }
        var kind = parts[1];
        if (!SuiteKinds.All.Contains(kind)) { problem = $"'{text}' names '{kind}', which is not a kind of the suite's peers"; return null; }
        var expected = SuiteKinds.Grouped(kind) ? 4 : 3;
        if (parts.Length != expected)
        {
            problem = $"'{text}' has {parts.Length - 1} path segments, and a {kind}'s name has {expected - 1} ({(expected == 4 ? "kind, group and instance" : "kind and instance")})";
            return null;
        }
        try { return Of(parts[0], kind, expected == 4 ? parts[2] : null, parts[^1]); }
        catch (ArgumentException ex)
        {
            problem = $"'{text}' is not a suite name: {ex.Message.TrimEnd('.')}";
            return null;
        }
    }

    private static string Capital(string text) => char.ToUpperInvariant(text[0]) + text[1..];

    [GeneratedRegex("^[A-Za-z0-9._-]{1,64}$")]
    private static partial Regex GroupPattern();

    // as long as a DNS name: a vault node's instance is the name of its machine, such as a cloud machine's full name
    [GeneratedRegex("^[A-Za-z0-9._-]+$")]
    private static partial Regex InstancePattern();
}

/// <summary>
/// Where one group of trusted suite peers is reached, as a setting names it: <c>gateway/edge https://gw.example.com:7810</c>, the kind and group the
/// policy names peers by, then the https address. A call to the address takes only a certificate of that kind and group, so a setting can never point a
/// call at a server of another group.
/// Design: docs/suite-trust.md#every-call-between-trusted-suite-peers
/// </summary>
public sealed record SuiteAddress(string Kind, string Group, Uri Url)
{
    /// <summary>What a call to the address takes of the server's certificate.</summary>
    public SuiteExpectation Expect => SuiteExpectation.Exactly(Kind, Group);

    public override string ToString() => $"{Kind}/{Group} {Url.GetLeftPart(UriPartial.Authority)}";

    /// <summary>The address in <paramref name="text"/>, or why it is not one (in words that end in what to write).</summary>
    public static (SuiteAddress? Address, string? Problem) Parse(string? text, string kind)
    {
        var parts = (text ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var shape = $"write it as {kind}/<group> https://<host>:<port>";
        if (parts.Length != 2 || parts[0].Split('/') is not [var named, var group] || named != kind || group.Length == 0)
            return (null, $"'{text}' does not name the {kind}'s group and address: {shape}");
        if (!Uri.TryCreate(parts[1], UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttps || url.AbsolutePath != "/")
            return (null, $"'{parts[1]}' is not an https address: {shape}");
        if (!SuiteKinds.Grouped(kind) || !SuiteName.IsGroup(group))
            return (null, $"The group '{group}' is not letters, digits and . _ -, up to 64. In '{text}': {shape}");
        return (new SuiteAddress(kind, group, url), null);
    }
}
