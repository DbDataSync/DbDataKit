using DbDataKit.Config.Git;
using DbDataKit.Outbound;

namespace DbDataKit.Web.Trust;

/// <summary>
/// The Workspace server's configuration folder in the console's configuration repository: <c>workspace.yaml</c> (format <c>workspace-settings/1</c>), the settings a person chooses for the
/// server, kept in a local copy in its volume. The console's repository keeps the file in <c>servers/&lt;instance id&gt;/workspace.yaml</c> and sends it to
/// the server, which reads it from its copy, so it applies the settings while the console is down. The file holds the server's outbound list,
/// which the console also gives the host's egress sidecar, and its <c>logs:</c> section (<see cref="LogsSection"/>), which the console's Logs page writes.
/// <code>
/// schema: workspace-settings/1
/// outbound:
///   - https://api.nuget.org
///   - https://git.example.com
/// logs:
///   level: warning
/// </code>
/// Design: DbDataWorkspace/README.md#the-servers-settings
/// </summary>
public static class WorkspaceConfig
{
    /// <summary>The file's path in the copy.</summary>
    public const string FileName = "workspace.yaml";

    /// <summary>Where the Workspace's <c>logs:</c> section is kept, as a refusal of a section left in its <c>server.yaml</c> names it (<see cref="DbDataKit.Logs.LogSettings.RefuseIn"/>).</summary>
    public const string LogsKept = "workspace.yaml of the Workspace's configuration folder in the console's configuration repository";

    /// <summary>The format the file names (<c>schema: workspace-settings/1</c>).</summary>
    public const string Format = "workspace-settings/1";

    /// <summary>The paths of the server's volume the copy owns.</summary>
    public static readonly IReadOnlyList<string> Roots = [FileName, DbDataKit.Hosting.Startup.BackupSetNames.FileName];

    /// <summary>Every setting of the file.</summary>
    public static IReadOnlyDictionary<string, GroupConfigKind> Keys { get; } = new Dictionary<string, GroupConfigKind>(StringComparer.Ordinal)
    {
        [OutboundSettings.Key] = GroupConfigKind.List,
        [LogsSection.Key] = GroupConfigKind.Mapping,
    };

    /// <summary>The server's copy in its volume <paramref name="volume"/>.</summary>
    public static LocalConfigCopy Copy(string volume) => new(volume, Roots);

    /// <summary>The file in the copy <paramref name="copy"/>.</summary>
    public static GroupConfigFile Open(LocalConfigCopy copy) => new(copy, FileName, Format, Keys, Check);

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
        return LogsSection.Check(values, source);
    }

    /// <summary>Why the server cannot run from the files of a configuration folder the console sends, or null.</summary>
    public static string? CheckPart(IReadOnlyDictionary<string, string> files)
    {
        var problems = files.OrderBy(f => f.Key, StringComparer.Ordinal)
            .Select(f => f.Key == FileName ? Check(f.Value, f.Key) : $"{f.Key}: the Workspace server's configuration folder holds {FileName} alone.")
            .OfType<string>().ToList();
        return problems.Count == 0 ? null : "The Workspace server cannot run from these files: " + string.Join("; ", problems);
    }
}
