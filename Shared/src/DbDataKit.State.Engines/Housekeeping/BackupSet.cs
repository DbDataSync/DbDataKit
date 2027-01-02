using System.Globalization;
using System.Text;
using DbDataKit.Config.Yaml;

namespace DbDataKit.State.Engines.Housekeeping;

/// <summary>
/// The suite's one backup set as the console sets it: the file <c>backup.yml</c> (<c>backup-set/1</c>) at the root of the console's configuration
/// repository, copied into each Gateway's, Runner's and Workspace's configuration folder. Each server writes its snapshots into its own subfolder of
/// <see cref="Directory"/>, named for the service (<see cref="SubfolderOf"/>); under the host service each machine keeps the set in its host folder
/// instead, which the host mounts in each container (<see cref="BackupPlan"/>).
/// <code>
/// schema: backup-set/1
/// directory: /srv/dbdatakit-backups   # servers run as programs write into &lt;directory&gt;/&lt;service&gt;/; none: only the servers under the host service write
/// every_hours: 24                     # how often each server writes a snapshot
/// keep: 7                             # how many snapshots each server keeps: the newest
/// </code>
/// Design: docs/backup-and-recovery.md#the-backup-set
/// </summary>
/// <param name="Directory">The set's folder for servers run as programs: an absolute path; null when the console names none.</param>
/// <param name="Every">How often each server writes a snapshot.</param>
/// <param name="Keep">How many snapshots each server keeps.</param>
public sealed record BackupSet(string? Directory, TimeSpan Every, int Keep)
{
    /// <summary>The file, in the console's configuration repository and in each server's copy of its configuration folder.</summary>
    public const string FileName = DbDataKit.Hosting.Startup.BackupSetNames.FileName;

    /// <summary>The format's name and version (<c>backup-set/1</c>).</summary>
    public const string Format = "backup-set";

    public const int Version = 1;

    public static string Schema => $"{Format}/{Version.ToString(CultureInfo.InvariantCulture)}";

    /// <summary>The set when the console names nothing: no folder of its own, a snapshot a day, the newest seven kept.</summary>
    public static BackupSet Defaults { get; } = new(null, StateHousekeepingSettings.Defaults.BackupEvery, StateHousekeepingSettings.Defaults.BackupKeep);

    private static readonly string[] Keys = ["schema", "directory", "every_hours", "keep"];

    /// <summary>The shortest interval the set takes: a snapshot each hour.</summary>
    public const double MinEveryHours = 1;

    /// <summary>The longest interval the set takes: a snapshot each 30 days.</summary>
    public const double MaxEveryHours = 30 * 24;

    /// <summary>The most snapshots the set keeps of each server.</summary>
    public const int MaxKeep = 100;

    /// <summary>A service's subfolder of the set: its short name, the same as its host folder (<c>console</c>, <c>gateway</c>, <c>runner</c>, <c>workspace</c>).</summary>
    public static string SubfolderOf(string service)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(service);
        return service.Trim().ToLowerInvariant();
    }

    /// <summary>The set in <paramref name="folder"/>'s <see cref="FileName"/>; null when the file is not there.</summary>
    /// <exception cref="BackupSetException">The file does not read; the message names it.</exception>
    public static BackupSet? ReadIn(string folder)
    {
        var path = Path.Combine(folder, FileName);
        return File.Exists(path) ? Parse(File.ReadAllText(path), path) : null;
    }

    /// <summary>Reads the text of a <see cref="FileName"/>; <paramref name="source"/> names it in a message.</summary>
    /// <exception cref="BackupSetException">The text does not read.</exception>
    public static BackupSet Parse(string text, string source)
    {
        var diagnostics = new List<ConfigDiagnostic>();
        var root = StrictYamlReader.Read(text, source, diagnostics);
        if (diagnostics.HasErrors()) throw new BackupSetException($"{source}: {diagnostics.First(d => d.Severity == ConfigSeverity.Error).Message}");
        if (root is null) return Defaults;
        if (root is not YamlMapping map) throw new BackupSetException($"{source}: the file is a mapping of {string.Join(", ", Keys)}.");
        foreach (var entry in map.Entries.Where(e => !Keys.Contains(e.Key.Value)))
            throw new BackupSetException($"{source}: `{entry.Key.Value}` (line {entry.Key.Line}) is not a key of the backup set; it takes {string.Join(", ", Keys)}.");
        if (Scalar(map, "schema", source) is { } schema && schema != Schema)
            throw new BackupSetException($"{source}: the file is `{schema}`, and this program reads `{Schema}`.");

        var set = Defaults;
        if (Scalar(map, "directory", source) is { Length: > 0 } directory)
        {
            if (!Path.IsPathFullyQualified(directory) && !directory.StartsWith('/'))
                throw new BackupSetException($"{source}: `directory` is '{directory}'; write an absolute folder, so every server finds the same one.");
            set = set with { Directory = directory };
        }
        if (Scalar(map, "every_hours", source) is { } hoursText)
        {
            if (!double.TryParse(hoursText, NumberStyles.Float, CultureInfo.InvariantCulture, out var hours) || !(hours >= MinEveryHours && hours <= MaxEveryHours))
                throw new BackupSetException($"{source}: `every_hours` is '{hoursText}'; write a number of hours from {MinEveryHours.ToString(CultureInfo.InvariantCulture)} to {MaxEveryHours.ToString(CultureInfo.InvariantCulture)}.");
            set = set with { Every = TimeSpan.FromHours(hours) };
        }
        if (Scalar(map, "keep", source) is { } keepText)
        {
            if (!int.TryParse(keepText, NumberStyles.None, CultureInfo.InvariantCulture, out var keep) || keep < 1 || keep > MaxKeep)
                throw new BackupSetException($"{source}: `keep` is '{keepText}'; write a whole number from 1 to {MaxKeep.ToString(CultureInfo.InvariantCulture)}.");
            set = set with { Keep = keep };
        }
        return set;
    }

    /// <summary>The file's text for this set, with the schema line; a value that is the default is left out.</summary>
    public string Write()
    {
        var text = new StringBuilder();
        text.Append("schema: ").Append(Schema).Append('\n');
        if (Directory is { Length: > 0 } directory) text.Append("directory: ").Append(directory).Append('\n');
        if (Every != Defaults.Every) text.Append("every_hours: ").Append(Every.TotalHours.ToString("0.######", CultureInfo.InvariantCulture)).Append('\n');
        if (Keep != Defaults.Keep) text.Append("keep: ").Append(Keep.ToString(CultureInfo.InvariantCulture)).Append('\n');
        return text.ToString();
    }

    private static string? Scalar(YamlMapping map, string key, string source) => map.Get(key) switch
    {
        null => null,
        YamlScalar scalar => scalar.Value.Length == 0 ? null : scalar.Value,
        var other => throw new BackupSetException($"{source}: `{key}` (line {other.Line}) is a list or a map; it is one value."),
    };
}

/// <summary>A <c>backup.yml</c> that does not read; the message names the file and what to write.</summary>
public sealed class BackupSetException(string message) : InvalidOperationException(message);

/// <summary>
/// Where a server writes its snapshots, how often and how many it keeps, worked out each time it is asked, so a new copy of the console's backup set
/// takes effect at the server's next look. The folder is, in this order:
/// <list type="bullet">
/// <item>the folder the host service mounts in the server's container (<see cref="FolderVariable"/>), its host folder <c>/etc/dbdatakit/backups/&lt;service&gt;</c>;</item>
/// <item>the service's subfolder of the console's set, <c>&lt;directory&gt;/&lt;service&gt;</c>, when the set names a directory;</item>
/// <item>the server's own <c>state.housekeeping.backup_directory</c>, for a server run with no console;</item>
/// <item>none: no snapshot is written.</item>
/// </list>
/// How often and how many come from the console's set when the server holds one, else from its own <c>state.housekeeping</c>.
/// A set's folder that lies inside the server's own volume is refused for that server: a snapshot there is lost with the volume it is meant to bring
/// back. The server then writes none, and its report says why (<see cref="Problem"/>).
/// Design: docs/backup-and-recovery.md#the-backup-set
/// </summary>
/// <param name="Folder">The full path of the folder snapshots go to; null when none is written.</param>
/// <param name="Every">How often a snapshot is written.</param>
/// <param name="Keep">How many snapshots stay.</param>
/// <param name="From">Where the folder came from, in words, for the server's report.</param>
/// <param name="Problem">Why no snapshot is written although the set names a folder, for the server's report; null when nothing is wrong.</param>
public sealed record BackupPlan(string? Folder, TimeSpan Every, int Keep, string From, string? Problem = null)
{
    /// <summary>The variable the host service sets in each service's container: the folder it mounts there, the service's part of the set.</summary>
    public const string FolderVariable = DbDataKit.Hosting.Startup.BackupSetNames.FolderVariable;

    /// <summary>Where the host service mounts the service's part of the set in its container.</summary>
    public const string ContainerFolder = DbDataKit.Hosting.Startup.BackupSetNames.ContainerFolder;

    public const string FromHost = "the host service's backup folder";
    public const string FromConsole = "the console's backup set";
    public const string FromSettings = "state.housekeeping.backup_directory";
    public const string FromNothing = "nothing names a backup folder";

    /// <summary>The plan of <paramref name="service"/> (its short name) from what it holds now.</summary>
    /// <param name="service">The service's short name, which names its subfolder of the set.</param>
    /// <param name="directory">The server's directory: a relative <c>backup_directory</c> of its own settings is read from it.</param>
    /// <param name="local">The server's own <c>state.housekeeping</c>.</param>
    /// <param name="set">The console's set as the server holds it; null when it holds none.</param>
    /// <param name="environment">Reads an environment variable; null reads the process's.</param>
    /// <param name="volume">The server's volume: a set's folder inside it is refused. Null: not checked.</param>
    public static BackupPlan For(string service, string directory, StateHousekeepingSettings? local, BackupSet? set, Func<string, string?>? environment = null, string? volume = null)
    {
        local ??= StateHousekeepingSettings.Defaults;
        environment ??= Environment.GetEnvironmentVariable;
        var every = set?.Every ?? local.BackupEvery;
        var keep = set?.Keep ?? local.BackupKeep;
        if (environment(FolderVariable) is { } mounted && !string.IsNullOrWhiteSpace(mounted)) return new(Path.GetFullPath(mounted), every, keep, FromHost);
        if (set?.Directory is { Length: > 0 } root)
        {
            var folder = Path.GetFullPath(Path.Combine(root, BackupSet.SubfolderOf(service)));
            if (volume is not null && Inside(folder, Path.GetFullPath(volume)))
                return new(null, every, keep, FromConsole,
                    $"The backup set's folder '{root}' puts this server's snapshots in its subfolder '{BackupSet.SubfolderOf(service)}', inside the server's own volume, where they would be lost with it; no snapshot is written. Set the set's folder on another disk.");
            return new(folder, every, keep, FromConsole);
        }
        if (local.BackupDirectoryIn(directory) is { } own) return new(own, every, keep, FromSettings);
        return new(null, every, keep, FromNothing);
    }

    // whether `folder` is `parent` or under it
    private static bool Inside(string folder, string parent)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var p = Path.TrimEndingDirectorySeparator(parent);
        var f = Path.TrimEndingDirectorySeparator(folder);
        return f.Equals(p, comparison) || f.StartsWith(p + Path.DirectorySeparatorChar, comparison);
    }
}
