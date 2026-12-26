namespace DbDataKit.Web.Trust;

/// <summary>
/// The ODBC proxy's settings that a person chooses, in <c>proxy.yaml</c> (format <c>proxy/1</c>) at the root of the proxy's configuration folder in the console's
/// configuration repository, beside its <c>sources/</c>. The console's repository keeps the file in <c>servers/&lt;instance id&gt;/proxy.yaml</c> and sends it with
/// the sources; the proxy keeps a local copy in its data folder and reads it from there, so it applies the settings while the console is down. The file holds
/// the proxy's <c>logs:</c> section (<see cref="LogsSection"/>), which the console's Logs page writes.
/// <code>
/// schema: proxy/1
/// logs:
///   level: warning
///   keep_days: 30
/// </code>
/// Design: docs/odbc-proxy.md#its-sources-in-the-consoles-configuration
/// </summary>
public static class ProxyConfig
{
    /// <summary>The file's path in the copy.</summary>
    public const string FileName = "proxy.yaml";

    /// <summary>The format the file names (<c>schema: proxy/1</c>).</summary>
    public const string Format = "proxy/1";

    /// <summary>Every setting of the file.</summary>
    public static IReadOnlyDictionary<string, GroupConfigKind> Keys { get; } = new Dictionary<string, GroupConfigKind>(StringComparer.Ordinal)
    {
        [LogsSection.Key] = GroupConfigKind.Mapping,
    };

    /// <summary>Why <paramref name="text"/> is not a <c>proxy.yaml</c> the proxy can run from, naming the file and the line or the key; null when it is.</summary>
    public static string? Check(string text, string source)
    {
        var (values, problem) = GroupConfigFile.Parse(text, source, Format, Keys);
        return problem ?? LogsSection.Check(values, source);
    }

    /// <summary>The file in the proxy's copy, which keeps its data folder.</summary>
    public static GroupConfigFile Open(DbDataKit.Config.Git.LocalConfigCopy copy) => new(copy, FileName, Format, Keys, Check);
}
