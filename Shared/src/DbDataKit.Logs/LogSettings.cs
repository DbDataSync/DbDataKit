using System.Globalization;
using DbDataKit.Config.Yaml;
using Microsoft.Extensions.Logging;

namespace DbDataKit.Logs;

/// <summary>A <c>logs:</c> section that cannot be read; the message names the file and the key.</summary>
public sealed class LogSettingsException(string message) : Exception(message);

/// <summary>
/// The <c>logs:</c> section of a service's settings file: how many days the service keeps its log (<c>keep_days</c>, 14 when left out) and the lowest
/// level of the entries it keeps (<c>level</c>, <c>information</c> when left out). A failure's detail is kept at every level.
/// <code>
/// logs:
///   keep_days: 30
///   level: warning
/// </code>
/// Design: docs/error-handling.md#the-log-a-service-keeps
/// </summary>
public sealed record LogSettings(int KeepDays = LogSettings.DefaultKeepDays, LogLevel Level = LogLevel.Information)
{
    /// <summary>The section's name in a settings file.</summary>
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

    /// <summary>The settings a service runs with when its file has no <c>logs:</c> section.</summary>
    public static LogSettings Default { get; } = new();

    /// <summary>How long an entry is kept.</summary>
    public TimeSpan Keep => TimeSpan.FromDays(KeepDays);

    /// <summary>The level's name as the section and the operation write it (<c>information</c>).</summary>
    public static string NameOf(LogLevel level) => LevelsByName.FirstOrDefault(l => l.Value == level).Key ?? level.ToString().ToLowerInvariant();

    /// <summary>The level a name stands for (<c>warning</c>), or null when it names none.</summary>
    public static LogLevel? LevelOf(string? name) => name is not null && LevelsByName.TryGetValue(name.Trim().ToLowerInvariant(), out var level) ? level : null;

    /// <summary>Reads the <c>logs:</c> section of the settings file at <paramref name="path"/>; a file that is not there, or has no such section, gives <see cref="Default"/>.</summary>
    public static LogSettings Load(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        if (!File.Exists(path)) return Default;
        var diagnostics = new List<ConfigDiagnostic>();
        var root = StrictYamlReader.Read(File.ReadAllText(path), path, diagnostics) as YamlMapping;
        if (diagnostics.FirstOrDefault(d => d.Severity == ConfigSeverity.Error) is { } error)
            throw new LogSettingsException($"{Path.GetFileName(path)}: the file is not valid YAML ({error.Message}, line {error.Line}).");
        if (root?.Get(Section) is not { } node || node is YamlScalar { Value.Length: 0, Quoted: false }) return Default;
        if (node is not YamlMapping map) throw new LogSettingsException($"{Path.GetFileName(path)}: `{Section}` must be a set of keys ({string.Join(", ", Keys)}).");
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var entry in map.Entries)
        {
            if (entry.Value is not YamlScalar scalar) throw new LogSettingsException($"{Path.GetFileName(path)}: {Section}.{entry.Key.Value} must be a single value.");
            values[entry.Key.Value] = scalar.Value;
        }
        return Read(values, Path.GetFileName(path));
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
