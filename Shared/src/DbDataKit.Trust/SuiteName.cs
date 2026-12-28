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

    /// <summary>The group a peer of <paramref name="kind"/> is in when neither it nor its join token names one: <see cref="ProxyDefaultGroup"/> for a proxy, none for the others.</summary>
    public static string? DefaultGroup(string? kind) => kind == Proxy ? ProxyDefaultGroup : null;

    /// <summary>Every kind, in the order the docs list them.</summary>
    public static IReadOnlyList<string> All { get; } = [Console, Gateway, Runner, Workspace, Proxy, Host, Vault, Reconciler];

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
/// Who a suite certificate is: the URI name <c>dbdatakit:&lt;kind&gt;:&lt;group&gt;:&lt;instance&gt;</c> it carries, such as
/// <c>dbdatakit:runner:eu:runner-4f2a</c>. A peer with no group has an empty group (<c>dbdatakit:workspace::workspace-91c0</c>). A group or an instance
/// has no <c>:</c> and no glob character (<c>* ? [ ]</c>), so a name reads back one way only and a rule that matches names by pattern cannot be widened by one.
/// Design: docs/suite-trust.md#a-trusted-suite-peers-certificate
/// </summary>
/// <param name="Kind">One of <see cref="SuiteKinds.All"/>.</param>
/// <param name="Group">The peer's group; null when it has none.</param>
/// <param name="Instance">The instance id the console knows the peer by (a host's id for a host).</param>
public sealed partial record SuiteName(string Kind, string? Group, string Instance)
{
    public const string Scheme = "dbdatakit";

    /// <summary>A name from its peers; throws <see cref="ArgumentException"/> naming the peer that is not one.</summary>
    public static SuiteName Of(string kind, string? group, string instance)
    {
        if (!SuiteKinds.All.Contains(kind)) throw new ArgumentException($"'{kind}' is not a kind of the suite's peers: {string.Join(", ", SuiteKinds.All)}.", nameof(kind));
        if (group is { Length: > 0 } g && !GroupPattern().IsMatch(g)) throw new ArgumentException($"The group '{g}' is not letters, digits and . _ -, up to 64.", nameof(group));
        if (instance.Length > DnsName.MaxLength || !InstancePattern().IsMatch(instance)) throw new ArgumentException($"The instance '{instance}' is not letters, digits and . _ -, up to {DnsName.MaxLength}.", nameof(instance));
        return new SuiteName(kind, string.IsNullOrEmpty(group) ? null : group, instance);
    }

    /// <summary>The name as the certificate carries it.</summary>
    public override string ToString() => $"{Scheme}:{Kind}:{Group}:{Instance}";

    /// <summary>The name in <paramref name="text"/>, or null when it is not one.</summary>
    public static SuiteName? Parse(string? text)
    {
        if (text is null || !text.StartsWith(Scheme + ":", StringComparison.Ordinal)) return null;
        var peers = text[(Scheme.Length + 1)..].Split(':');
        if (peers.Length != 3) return null;
        try { return Of(peers[0], peers[1], peers[2]); }
        catch (ArgumentException) { return null; }
    }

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
        try { SuiteName.Of(kind, group, "x"); }
        catch (ArgumentException ex) { return (null, $"{ex.Message} In '{text}': {shape}"); }
        return (new SuiteAddress(kind, group, url), null);
    }
}
