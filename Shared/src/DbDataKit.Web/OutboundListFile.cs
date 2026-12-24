using DbDataKit.Outbound;

namespace DbDataKit.Web.Trust;

/// <summary>
/// A settings file that holds a service's outbound list and nothing else: the Gateway's <c>gateway/outbound.yaml</c> in its configuration folder in the console's configuration repository, the console's
/// <c>outbound.yml</c> in its configuration repository. The service reads it, the console gives it to the host's egress sidecar, and both check it the same way.
/// <code>
/// schema: gateway-outbound/1
/// outbound:
///   - https://login.example.com
/// </code>
/// </summary>
/// <param name="FileName">The file's path in the folder it is kept in.</param>
/// <param name="Format">The format the file names on its <c>schema:</c> line.</param>
public sealed record OutboundListFile(string FileName, string Format)
{
    /// <summary>The Gateway's list, in its configuration folder.</summary>
    public static readonly OutboundListFile Gateway = new("gateway/outbound.yaml", "gateway-outbound/1");

    /// <summary>The console's list, at the root of its configuration repository.</summary>
    public static readonly OutboundListFile Console = new("outbound.yml", "console-outbound/1");

    /// <summary>Every setting of such a file: the list alone.</summary>
    public static IReadOnlyDictionary<string, GroupConfigKind> Keys { get; } = new Dictionary<string, GroupConfigKind>(StringComparer.Ordinal)
    {
        [OutboundSettings.Key] = GroupConfigKind.List,
    };

    /// <summary>Why <paramref name="text"/> is not a file of this kind a service can run from, naming <paramref name="source"/>, the line and the entry; null when it is.</summary>
    public string? Check(string text, string source)
    {
        var (values, problem) = GroupConfigFile.Parse(text, source, Format, Keys);
        if (problem is not null) return problem;
        if (values.GetValueOrDefault(OutboundSettings.Key) is IReadOnlyList<string> entries)
        {
            try { OutboundList.Parse(entries, source); }
            // recovery: the entry that is not valid is the answer, naming the file and the entry
            catch (OutboundSettingsException ex) { return ex.Message; }
        }
        return null;
    }

    /// <summary>The entries <paramref name="text"/> holds (null: no list, every destination), or why it does not read.</summary>
    public (IReadOnlyList<string>? Entries, string? Problem) Read(string text, string source) =>
        Check(text, source) is { } problem ? (null, problem) : (GroupConfigFile.Parse(text, source, Format, Keys).Values.GetValueOrDefault(OutboundSettings.Key) as IReadOnlyList<string>, null);
}
