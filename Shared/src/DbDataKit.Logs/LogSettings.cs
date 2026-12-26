using System.Globalization;
using DbDataKit.Config.Yaml;
using Microsoft.Extensions.Logging;

namespace DbDataKit.Logs;

/// <summary>A <c>logs:</c> section that cannot be read; the message names the file and the key.</summary>
public sealed class LogSettingsException(string message) : Exception(message);

/// <summary>
/// The <c>logs:</c> section of a service's configuration file in the console's configuration repository (<c>runner.yaml</c>, <c>workspace.yaml</c>, the Gateway's
/// <c>server.yaml</c>, <c>proxy.yaml</c>, and <c>logs.yml</c> for the console): how many days the service keeps its log (<c>keep_days</c>, 14 when left out)
/// and the lowest level of the entries it keeps (<c>level</c>, <c>information</c> when left out). A failure's detail is kept at every level. The service reads
/// the section from its copy of the file when it starts and again each time a new copy arrives (<see cref="LogSettingsSource"/>).
/// <code>
/// logs:
///   keep_days: 30
///   level: warning
/// </code>
/// Design: docs/error-handling.md#the-log-a-service-keeps
/// </summary>
public sealed record LogSettings(int KeepDays = LogSettings.DefaultKeepDays, LogLevel Level = LogLevel.Information)
{
    /// <summary>The section's name in a configuration file.</summary>
    public const string Section = "logs";

    /// <summary>How many days a service keeps its log when its settings do not say.</summary>
    public const int DefaultKeepDays = 14;

    /// <summary>The most days a service keeps its log: ten years.</summary>
    public const int MaxKeepDays = 3650;

    /// <summary>The keys of the section.</summary>
    public static IReadOnlyList<string> Keys { get; } = ["keep_days", "level"];

    private static IReadOnlyDictionary<string, LogLevel> LevelsByName { get; } = new Dictionary<string, LogLevel>(StringComparer.Ordinal)
    {
        ["trace"] = LogLevel.Trace,
        ["debug"] = LogLevel.Debug,
        ["information"] = LogLevel.Information,
        ["warning"] = LogLevel.Warning,
        ["error"] = LogLevel.Error,
        ["critical"] = LogLevel.Critical,
    };

    /// <summary>The levels the section names, lowest first, as a person writes them.</summary>
    public static IReadOnlyList<string> Levels { get; } = [.. LevelsByName.Keys];

    /// <summary>The settings a service runs with when its file has no <c>logs:</c> section, or before the first copy of its configuration folder arrived.</summary>
    public static LogSettings Default { get; } = new();

    /// <summary>How long an entry is kept.</summary>
    public TimeSpan Keep => TimeSpan.FromDays(KeepDays);

    /// <summary>The level's name as the section and the operation write it (<c>information</c>).</summary>
    public static string NameOf(LogLevel level) => LevelsByName.FirstOrDefault(l => l.Value == level).Key ?? level.ToString().ToLowerInvariant();

    /// <summary>The level a name stands for (<c>warning</c>), or null when it names none.</summary>
    public static LogLevel? LevelOf(string? name) => name is not null && LevelsByName.TryGetValue(name.Trim().ToLowerInvariant(), out var level) ? level : null;

    /// <summary>The settings of a section read as the leaves of a mapping (<c>level</c>, <c>keep_days</c>); no section gives <see cref="Default"/>.</summary>
    /// <exception cref="LogSettingsException">A key the section does not have, or a value it does not take; the message names <paramref name="source"/>.</exception>
    public static LogSettings FromSection(IReadOnlyDictionary<string, string>? leaves, string source) => leaves is null ? Default : Read(leaves, source);

    /// <summary>
    /// Fails when the settings file at <paramref name="path"/> on the service's machine still has a <c>logs:</c> section: the service reads the section from
    /// <paramref name="movedTo"/>, a file of its configuration folder in the console's configuration repository, and a section left in the settings file would
    /// look like its level. A file that is absent or not YAML passes; another check reads it.
    /// </summary>
    /// <param name="path">The settings file (<c>server.yaml</c>, the console's <c>settings.yaml</c>).</param>
    /// <param name="movedTo">Where the section is now, in words that name the file (<c>runner.yaml of the Runner group's configuration folder</c>).</param>
    public static void RefuseIn(string path, string movedTo)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        if (!File.Exists(path)) return;
        if (StrictYamlReader.Read(File.ReadAllText(path), path, []) is YamlMapping root && root.Entries.FirstOrDefault(e => e.Key.Value == Section) is { } entry)
            throw new LogSettingsException($"{Path.GetFileName(path)}: the `{Section}:` section (line {entry.Key.Line}) is not read from this file. The log's level and the days it keeps " +
                $"are set in {movedTo}, on the console's Logs page under Keep. Remove the section from {Path.GetFileName(path)}, then set the level again on the Logs page.");
    }

    /// <summary>Reads the section's values; <paramref name="source"/> names where they came from in every refusal.</summary>
    public static LogSettings Read(IReadOnlyDictionary<string, string> values, string source)
    {
        ArgumentNullException.ThrowIfNull(values);
        foreach (var key in values.Keys)
            if (!Keys.Contains(key)) throw new LogSettingsException($"{source}: {Section} has no key `{key}`. Keys: {string.Join(", ", Keys)}.");
        var keep = DefaultKeepDays;
        if (values.TryGetValue("keep_days", out var days))
        {
            if (!int.TryParse(days, NumberStyles.None, CultureInfo.InvariantCulture, out keep) || keep < 1 || keep > MaxKeepDays)
                throw new LogSettingsException($"{source}: {Section}.keep_days is a whole number of days from 1 to {MaxKeepDays}, and it is '{days}'.");
        }
        var level = LogLevel.Information;
        if (values.TryGetValue("level", out var name))
            level = LevelOf(name) ?? throw new LogSettingsException($"{source}: {Section}.level is one of {string.Join(", ", Levels)}, and it is '{name}'.");
        return new LogSettings(keep, level);
    }
}
