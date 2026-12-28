using DbDataKit.Config.Git;
using DbDataKit.Trust;

namespace DbDataKit.Web.Trust;

/// <summary>
/// The Runner group a Gateway group is linked with: <c>gateway/link.yaml</c> (format <c>gateway-link/1</c>) of the Gateway's folder of the console's
/// configuration, which the console writes when it links the two groups and every instance of the Gateway group reads from its local copy.
/// <c>runners</c> gives the Runner group and the management address of each of its instances the console knows; every entry names the same group,
/// since a Gateway group is linked with one Runner group.
/// <code>
/// schema: gateway-link/1
/// runners:
///   - runner/eu https://runner.example.com:7840
/// </code>
/// Design: docs/suite-trust.md#a-runner-group-and-a-gateway-group
/// </summary>
public static class GatewayLinkConfig
{
    /// <summary>The file's path in the Gateway's configuration folder.</summary>
    public const string FileName = "gateway/link.yaml";

    /// <summary>The format the file names.</summary>
    public const string Format = "gateway-link/1";

    /// <summary>The Runner group's addresses (<see cref="SuiteAddress"/> of kind runner).</summary>
    public const string RunnersKey = "runners";

    /// <summary>Every setting of the file.</summary>
    public static IReadOnlyDictionary<string, GroupConfigKind> Keys { get; } = new Dictionary<string, GroupConfigKind>(StringComparer.Ordinal)
    {
        [RunnersKey] = GroupConfigKind.List,
    };

    /// <summary>The file in the copy <paramref name="copy"/>.</summary>
    public static GroupConfigFile Open(LocalConfigCopy copy) => new(copy, FileName, Format, Keys, Check);

    /// <summary>The addresses of the linked Runner group the file names; none when the group is not linked.</summary>
    public static IReadOnlyList<SuiteAddress> Runners(GroupConfigFile file) => Addresses(file.List(RunnersKey));

    /// <summary>The addresses of the entries <paramref name="entries"/>; an entry that is not one is left out (the file's check names it).</summary>
    public static IReadOnlyList<SuiteAddress> Addresses(IReadOnlyList<string>? entries) =>
        [.. (entries ?? []).Select(e => SuiteAddress.Parse(e, SuiteKinds.Runner).Address).OfType<SuiteAddress>()];

    /// <summary>Why <paramref name="text"/> is not a <c>gateway/link.yaml</c> a Gateway can run from, naming the file; null when it is.</summary>
    public static string? Check(string text, string source)
    {
        var (values, problem) = GroupConfigFile.Parse(text, source, Format, Keys);
        if (problem is not null) return problem;
        var entries = values.GetValueOrDefault(RunnersKey) as IReadOnlyList<string> ?? [];
        if (entries.Select(e => SuiteAddress.Parse(e, SuiteKinds.Runner).Problem).FirstOrDefault(p => p is not null) is { } notRunner)
            return $"{source}: an entry in `{RunnersKey}` is not a Runner group's address: {notRunner}.";
        var groups = Addresses(entries).Select(a => a.Group).Distinct(StringComparer.Ordinal).ToList();
        return groups.Count > 1
            ? $"{source}: `{RunnersKey}` names the Runner groups {string.Join(" and ", groups)}; a Gateway group is linked with one Runner group, so keep the entries of one."
            : null;
    }
}
