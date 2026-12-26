using DbDataKit.Config.Yaml;
using DbDataKit.Logs;
using DbDataKit.Operations;
using DbDataKit.Runner.Api;
using DbDataKit.Trust;
using DbDataKit.Web.Trust;

namespace DbDataKit.Server;

/// <summary>
/// The console's own <c>logs:</c> section: <c>logs.yml</c> (format <c>logs/1</c>) at the root of its configuration repository. The console reads it when it starts
/// and again after each commit of the repository, so a level set on the Logs page, an undo on History and a change committed by hand take effect without a restart.
/// <code>
/// schema: logs/1
/// logs:
///   level: warning
///   keep_days: 30
/// </code>
/// Design: docs/error-handling.md#the-log-a-service-keeps
/// </summary>
public static class ConsoleLogsFile
{
    /// <summary>The file's path in the repository.</summary>
    public const string FileName = DbDataKit.Recovery.RecoveryFiles.ConsoleLogsFile;

    /// <summary>The format the file names (<c>schema: logs/1</c>).</summary>
    public const string Format = "logs/1";

    /// <summary>Where the console's <c>logs:</c> section is kept, as a refusal of a section left in its <c>settings.yaml</c> names it.</summary>
    public const string LogsKept = "logs.yml of the console's configuration repository";

    /// <summary>Every setting of the file.</summary>
    public static IReadOnlyDictionary<string, GroupConfigKind> Keys { get; } = new Dictionary<string, GroupConfigKind>(StringComparer.Ordinal)
    {
        [LogsSection.Key] = GroupConfigKind.Mapping,
    };

    /// <summary>Why <paramref name="text"/> is not a <c>logs.yml</c> the console can run from, naming the file and the line or the key; null when it is.</summary>
    public static string? Check(string text, string source)
    {
        var (values, problem) = GroupConfigFile.Parse(text, source, Format, Keys);
        return problem ?? LogsSection.Check(values, source);
    }

    /// <summary>The file in the repository at <paramref name="directory"/>; a change is handed to <paramref name="record"/> (the file's full path, the message, the author), which commits it.</summary>
    public static GroupConfigFile Open(string directory, Action<string, string, Config.Git.GitAuthor> record) => new(directory, FileName, Format, Keys, record, Check);
}

/// <summary>The lasting <c>logs:</c> section of a service as the console's repository holds it, and the file that holds it.</summary>
/// <param name="Service"><c>console</c>, or the server's id.</param>
/// <param name="File">The file's path in the console's configuration repository (<c>servers/&lt;instance id&gt;/runner.yaml</c>, <c>logs.yml</c>).</param>
/// <param name="Level">The level, as the section names it (<c>information</c>).</param>
/// <param name="KeepDays">How many days the log keeps.</param>
public sealed record LastingLogSettings(string Service, string File, string Level, int KeepDays);

/// <summary>
/// The lasting level and days of each service's log, kept in the console's configuration repository: the <c>logs:</c> section of the file each kind of service
/// reads it from (<c>runner.yaml</c> of a Runner group's folder, <c>workspace.yaml</c>, a Gateway's <c>server.yaml</c>, an ODBC proxy's <c>proxy.yaml</c>, and the
/// console's own <c>logs.yml</c>). The Logs page reads and sets it. A change is committed in the person's name; the commit makes the console send the server's folder
/// on its next pass, and each instance takes the section when its copy arrives, without a restart. The console takes its own after the commit.
/// Design: docs/error-handling.md#the-logs-screen
/// </summary>
public sealed class ConsoleLogs(ConsoleConfigRepository config, ConsoleInstances instances)
{
    /// <summary>The section the repository holds for <paramref name="service"/>: <c>console</c>, or a server's id.</summary>
    /// <exception cref="OperationFailedException">No server of that id is registered, or the file does not read.</exception>
    public LastingLogSettings Read(string service)
    {
        var (file, read, _) = FileOf(service);
        var settings = Guarded(read, file);
        return new LastingLogSettings(service, file, LogSettings.NameOf(settings.Level), settings.KeepDays);
    }

    /// <summary>
    /// Writes <paramref name="level"/> and <paramref name="keepDays"/> as the lasting section of <paramref name="service"/> and commits the file in
    /// <paramref name="actor"/>'s name. A value left out keeps what the file holds.
    /// </summary>
    /// <exception cref="OperationFailedException">No server of that id is registered, a value is not one the section takes, or the file does not read.</exception>
    public LastingLogSettings Set(string service, string? level, int? keepDays, ConfigActor actor)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var (file, read, write) = FileOf(service);
        var held = Guarded(read, file);
        var values = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["level"] = level ?? LogSettings.NameOf(held.Level),
            ["keep_days"] = (keepDays ?? held.KeepDays).ToString(System.Globalization.CultureInfo.InvariantCulture),
        };
        var wanted = Guarded(() => LogSettings.Read(values, file), file);
        Guarded(() =>
        {
            write(wanted, $"Keep {(service == LogsController.Console ? "the console's" : NameOf(service) + "'s")} log at {LogSettings.NameOf(wanted.Level)} for {wanted.KeepDays} days", actor);
            return wanted;
        }, file);
        return new LastingLogSettings(service, file, LogSettings.NameOf(wanted.Level), wanted.KeepDays);
    }

    private string NameOf(string service) => instances.Registry.Find(service)?.Name ?? service;

    private static LogSettings Guarded(Func<LogSettings> act, string file)
    {
        try { return act(); }
        catch (Exception ex) when (ex is LogSettingsException or GroupConfigException or IOException)
        {
            throw new OperationFailedException($"{file} could not be read or written: {ex.Message}", ex);
        }
    }

    // the file of a service's section in the repository, how to read its section, and how to write and commit it
    private (string File, Func<LogSettings> Read, Action<LogSettings, string, ConfigActor> Write) FileOf(string service)
    {
        void Record(string path, string message, Config.Git.GitAuthor author) => config.CommitAs([path], message, author);
        if (service == LogsController.Console)
        {
            var own = ConsoleLogsFile.Open(config.Directory, Record);
            return (ConsoleLogsFile.FileName, () => LogsSection.Read(own), (s, m, a) => LogsSection.Set(own, s, m, a.Author));
        }
        if (instances.Registry.Find(service) is not { } instance) throw new OperationFailedException($"No server '{service}' is registered.");
        var folder = ConsoleConfigDistribution.FolderOf(instance.InstanceId);
        var directory = Path.Combine(config.Directory, folder);
        GroupConfigFile Group(string fileName, string format, IReadOnlyDictionary<string, GroupConfigKind> keys, Func<string, string, string?> check) =>
            new(directory, fileName, format, keys, Record, check);
        var file = instance.Kind switch
        {
            SuiteKinds.Runner => Group(RunnerGroupConfig.FileName, RunnerGroupConfig.Format, RunnerGroupConfig.Keys, RunnerGroupConfig.Check),
            SuiteKinds.Workspace => Group(WorkspaceConfig.FileName, WorkspaceConfig.Format, WorkspaceConfig.Keys, WorkspaceConfig.Check),
            SuiteKinds.Proxy => Group(ProxyConfig.FileName, ProxyConfig.Format, ProxyConfig.Keys, ProxyConfig.Check),
            SuiteKinds.Gateway => null,
            _ => throw new OperationFailedException($"{instance.Name} is a {instance.Kind}, which keeps no log the console sets."),
        };
        if (file is not null) return (folder + file.FileName, () => LogsSection.Read(file), (s, m, a) => LogsSection.Set(file, s, m, a.Author));
        var path = Path.Combine(directory, GatewayServerFile);
        return (folder + GatewayServerFile, () => GatewaySection(path), (s, m, a) => SetGatewaySection(path, s, m, a, Record));
    }

    /// <summary>The Gateway's settings file in its configuration folder, which holds its <c>logs:</c> section among its other settings.</summary>
    public const string GatewayServerFile = "server.yaml";

    // a Gateway's server.yaml is not a file of one format with a schema line: its logs: section is read and written key by key
    private static LogSettings GatewaySection(string path)
    {
        if (!File.Exists(path)) return LogSettings.Default;
        var root = StrictYamlReader.Read(File.ReadAllText(path), path, []) as YamlMapping;
        if (root?.Get(LogSettings.Section) is not YamlMapping section) return LogSettings.Default;
        var values = section.Entries.ToDictionary(e => e.Key.Value, e => e.Value is YamlScalar scalar ? scalar.Value : "", StringComparer.Ordinal);
        return LogSettings.Read(values, GatewayServerFile);
    }

    private static void SetGatewaySection(string path, LogSettings settings, string message, ConfigActor actor, Action<string, string, Config.Git.GitAuthor> record)
    {
        var text = File.Exists(path) ? File.ReadAllText(path) : "";
        foreach (var (leaf, value) in new[] { ("level", LogSettings.NameOf(settings.Level)), ("keep_days", settings.KeepDays.ToString(System.Globalization.CultureInfo.InvariantCulture)) })
        {
            var edit = YamlEditor.Set(text, LogSettings.Section + "." + leaf, YamlValue.Raw(value), GatewayServerFile);
            text = edit.Text ?? throw new GroupConfigException($"{GatewayServerFile}: '{LogSettings.Section}.{leaf}' could not be written ({edit.Problem?.Message ?? "no reason given"}).");
        }
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + ".tmp-" + Guid.NewGuid().ToString("N")[..8];
        File.WriteAllText(temporary, text);
        File.Move(temporary, path, overwrite: true);
        record(path, message, actor.Author);
    }
}
