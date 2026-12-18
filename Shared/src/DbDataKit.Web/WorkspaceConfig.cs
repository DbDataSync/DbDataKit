using DbDataKit.Config.Git;
using DbDataKit.Outbound;

namespace DbDataKit.Web.Trust;

/// <summary>
/// The Workspace server's part of the console's configuration: <c>workspace.yaml</c> (format <c>workspace/1</c>), the settings a person chooses for the
/// server, kept in a local copy in its volume. The console's repository keeps the file in <c>servers/&lt;instance id&gt;/workspace.yaml</c> and sends it to
/// the server, which reads it from its copy, so it applies the settings while the console is down. Today the file holds the server's outbound list,
/// which the console also gives the host's egress sidecar.
/// <code>
/// schema: workspace/1
/// outbound:
///   - https://api.nuget.org
///   - https://git.example.com
/// </code>
/// Design: DbDataWorkspace/README.md#the-servers-settings
/// </summary>
public static class WorkspaceConfig
{
    /// <summary>The file's path in the copy.</summary>
    public const string FileName = "workspace.yaml";

    /// <summary>The format the file names (<c>schema: workspace/1</c>).</summary>
    public const string Format = "workspace/1";

    /// <summary>The paths of the server's volume the copy owns.</summary>
    public static readonly IReadOnlyList<string> Roots = [FileName];

    /// <summary>Every setting of the file.</summary>
    public static IReadOnlyDictionary<string, GroupConfigKind> Keys { get; } = new Dictionary<string, GroupConfigKind>(StringComparer.Ordinal)
    {
        [OutboundSettings.Key] = GroupConfigKind.List,
    };

    /// <summary>The server's copy in its volume <paramref name="volume"/>.</summary>
    public static LocalConfigCopy Copy(string volume) => new(volume, Roots);

    /// <summary>The file in the copy <paramref name="copy"/>.</summary>
    public static GroupConfigFile Open(LocalConfigCopy copy) => new(copy, FileName, Format, Keys);

    /// <summary>Why <paramref name="text"/> is not a <c>workspace.yaml</c> the server can run from, naming the file and the line; null when it is.</summary>
    public static string? Check(string text, string source)
    {
        var (values, problem) = GroupConfigFile.Parse(text, source, Format, Keys);
        if (problem is not null) return problem;
        if (values.GetValueOrDefault(OutboundSettings.Key) is IReadOnlyList<string> entries)
        {
            try { OutboundList.Parse(entries, source); }
            catch (OutboundSettingsException ex) { return ex.Message; }
        }
        return null;
    }

    /// <summary>Why the server cannot run from the files of a part the console sends, or null.</summary>
    public static string? CheckPart(IReadOnlyDictionary<string, string> files)
    {
        var problems = files.OrderBy(f => f.Key, StringComparer.Ordinal)
            .Select(f => f.Key == FileName ? Check(f.Value, f.Key) : $"{f.Key}: the Workspace server's part holds {FileName} alone.")
            .OfType<string>().ToList();
        return problems.Count == 0 ? null : "The Workspace server cannot run from these files: " + string.Join("; ", problems);
    }

    /// <summary>
    /// Takes the outbound list an earlier release kept in the server's state out of it, and says its value and that it is set in <c>workspace.yaml</c> now:
    /// the value is not carried over, so a person sets it again where it is kept. Returns the line said, or null when the state held none.
    /// </summary>
    public static string? DropListInState(GroupSettings settings, Action<string> log)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (settings.Get(GroupOutboundList.Setting) is not { } value || !settings.Remove(GroupOutboundList.Setting)) return null;
        var line = $"The server's state held the outbound list ({value}), which this release no longer reads: the list is `outbound:` of {FileName} in the server's copy of the console's configuration. " +
            "It was removed from the state; set it again on the Workspace's page in the console, with `dbdatakit-workspace outbound set`, or in the console's configuration repository.";
        log(line);
        return line;
    }
}
