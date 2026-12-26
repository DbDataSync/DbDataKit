using DbDataKit.Config.Git;
using DbDataKit.Logs;

namespace DbDataKit.Web.Trust;

/// <summary>
/// The <c>logs:</c> section (<see cref="LogSettings"/>) in a settings file of a server's configuration folder (<see cref="GroupConfigFile"/>): the Runner group's
/// <c>runner.yaml</c>, the Workspace's <c>workspace.yaml</c>, the ODBC proxy's <c>proxy.yaml</c> and the console's <c>logs.yml</c>. The file's format lists
/// <see cref="Key"/> as a mapping, its check refuses a section that does not read (<see cref="Check"/>), the server reads it from its copy
/// (<see cref="Source"/>) when it starts and each time a new copy arrives, and the console writes it from the Logs page (<see cref="Set"/>).
/// <code>
/// logs:
///   level: warning
///   keep_days: 30
/// </code>
/// Design: docs/error-handling.md#the-log-a-service-keeps
/// </summary>
public static class LogsSection
{
    /// <summary>The section's key in the file.</summary>
    public const string Key = LogSettings.Section;

    /// <summary>Why the section of a parsed file (<see cref="GroupConfigFile.Parse"/>) does not read, naming <paramref name="source"/> and the key; null when it reads or is absent.</summary>
    public static string? Check(IReadOnlyDictionary<string, object?> values, string source)
    {
        ArgumentNullException.ThrowIfNull(values);
        try
        {
            _ = LogSettings.FromSection(values.GetValueOrDefault(Key) as IReadOnlyDictionary<string, string>, source);
            return null;
        }
        // recovery: a check answers why the file does not read, in words; the file's reader throws the same message when it reads it
        catch (LogSettingsException ex) { return ex.Message; }
    }

    /// <summary>The section the file holds now; <see cref="LogSettings.Default"/> when the file or the section is absent.</summary>
    /// <exception cref="GroupConfigException">The file does not read.</exception>
    /// <exception cref="LogSettingsException">The section does not read.</exception>
    public static LogSettings Read(GroupConfigFile file)
    {
        ArgumentNullException.ThrowIfNull(file);
        return LogSettings.FromSection(file.Mapping(Key), file.FileName);
    }

    /// <summary>The section of <paramref name="file"/>, read again each time the log asks (<see cref="LogSettingsSource.Reload"/>).</summary>
    public static LogSettingsSource Source(GroupConfigFile file)
    {
        ArgumentNullException.ThrowIfNull(file);
        return new LogSettingsSource(() => Read(file));
    }

    /// <summary>
    /// Writes <paramref name="settings"/> as the file's section and records the change in <paramref name="author"/>'s name. A value that is the default is left
    /// out of the file, so a section of defaults is no section.
    /// </summary>
    public static void Set(GroupConfigFile file, LogSettings settings, string message, GitAuthor author)
    {
        ArgumentNullException.ThrowIfNull(file);
        file.SetMapping(Key, Leaves(settings), message, author);
    }

    /// <summary>The leaves the file holds for <paramref name="settings"/>: a value that is the default is left out.</summary>
    public static IReadOnlyDictionary<string, string> Leaves(LogSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var leaves = new Dictionary<string, string>(StringComparer.Ordinal);
        if (settings.Level != LogSettings.Default.Level) leaves["level"] = LogSettings.NameOf(settings.Level);
        if (settings.KeepDays != LogSettings.Default.KeepDays) leaves["keep_days"] = settings.KeepDays.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return leaves;
    }
}
