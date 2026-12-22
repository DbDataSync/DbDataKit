using System.Text.RegularExpressions;
using DbDataKit.Hosting.Startup;

namespace DbDataKit.Trust;

/// <summary>
/// The kinds of the suite's members, as a suite certificate names them. A join names its product (<c>runner</c>, <c>proxy-x64</c>); <see cref="ForProduct"/>
/// turns it into the kind its certificate carries, so the ODBC proxy's two programs are both <see cref="Proxy"/>.
/// Design: docs/suite-trust.md#a-members-certificate
/// </summary>
public static class SuiteKinds
{
    public const string Console = "console";
    public const string Gateway = "gateway";
    public const string Runner = "runner";
    public const string Workspace = "workspace";
    public const string Proxy = "proxy";
    public const string Host = "host";

    /// <summary>An OpenBao node; its group is its zone.</summary>
    public const string Vault = "vault";

    /// <summary>The task that copies secrets between zones.</summary>
    public const string Sync = "sync";

    /// <summary>Every kind, in the order the docs list them.</summary>
    public static IReadOnlyList<string> All { get; } = [Console, Gateway, Runner, Workspace, Proxy, Host, Vault, Sync];

    /// <summary>The kind of a member that joins as <paramref name="product"/> (a service's data folder: <c>gateway</c>, <c>proxy-x32</c>); null for a product that is no member.</summary>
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
/// <c>dbdatakit:runner:eu:runner-4f2a</c>. A member with no group has an empty group (<c>dbdatakit:workspace::workspace-91c0</c>). A group or an instance
/// has no <c>:</c> and no glob character (<c>* ? [ ]</c>), so a name reads back one way only and a rule that matches names by pattern cannot be widened by one.
/// Design: docs/suite-trust.md#a-members-certificate
/// </summary>
/// <param name="Kind">One of <see cref="SuiteKinds.All"/>.</param>
/// <param name="Group">The member's group; null when it has none.</param>
/// <param name="Instance">The instance id the console knows the member by (a host's id for a host).</param>
public sealed partial record SuiteName(string Kind, string? Group, string Instance)
{
    public const string Scheme = "dbdatakit";

    /// <summary>A name from its members; throws <see cref="ArgumentException"/> naming the member that is not one.</summary>
    public static SuiteName Of(string kind, string? group, string instance)
    {
        if (!SuiteKinds.All.Contains(kind)) throw new ArgumentException($"'{kind}' is not a kind of the suite's members: {string.Join(", ", SuiteKinds.All)}.", nameof(kind));
        if (group is { Length: > 0 } g && !GroupPattern().IsMatch(g)) throw new ArgumentException($"The group '{g}' is not letters, digits and . _ -, up to 64.", nameof(group));
        if (!InstancePattern().IsMatch(instance)) throw new ArgumentException($"The instance '{instance}' is not letters, digits and . _ -, up to 64.", nameof(instance));
        return new SuiteName(kind, string.IsNullOrEmpty(group) ? null : group, instance);
    }

    /// <summary>The name as the certificate carries it.</summary>
    public override string ToString() => $"{Scheme}:{Kind}:{Group}:{Instance}";

    /// <summary>The name in <paramref name="text"/>, or null when it is not one.</summary>
    public static SuiteName? Parse(string? text)
    {
        if (text is null || !text.StartsWith(Scheme + ":", StringComparison.Ordinal)) return null;
        var members = text[(Scheme.Length + 1)..].Split(':');
        if (members.Length != 3) return null;
        try { return Of(members[0], members[1], members[2]); }
        catch (ArgumentException) { return null; }
    }

    [GeneratedRegex("^[A-Za-z0-9._-]{1,64}$")]
    private static partial Regex GroupPattern();

    [GeneratedRegex("^[A-Za-z0-9._-]{1,64}$")]
    private static partial Regex InstancePattern();
}
