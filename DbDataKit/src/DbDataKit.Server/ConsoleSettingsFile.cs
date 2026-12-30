using DbDataKit.Config.Yaml;
using DbDataKit.Hosting.Startup;
using DbDataKit.State;
using DbDataKit.Telemetry;
using DbDataKit.Upgrade;
using DbDataKit.Web.Auth;

namespace DbDataKit.Server;

/// <summary>
/// The sections of the console's <c>settings.yaml</c>. Each section has its own reader, which judges only its own keys; this list is what makes a
/// section none of them reads an error instead of a section the console ignores, so a misspelt <c>sesion:</c> stops the start rather than leaving the
/// default sign-in lifetime in force without a word.
/// Design: docs/configuration.md#the-consoles-settings-file
/// </summary>
public static class ConsoleSettingsFile
{
    /// <summary>The sections the console reads, each named by the constant of the reader that reads it.</summary>
    public static IReadOnlyList<string> Sections { get; } =
    [
        ListenPorts.SettingsKey, StateSettingsWriter.Section, SetupLinkSettingsFile.Section, SessionSettingsFile.Section, ConsoleDeliverySettings.Section,
        ConsoleQualitySettings.Section, UpgradeFeedSettings.Section, TelemetrySettings.Section, FolderPermissions.Section,
        ConsoleIdentitySettings.Section,
    ];

    /// <summary>
    /// Refuses a section of <paramref name="path"/> that is not one of <see cref="Sections"/>, naming the file, the line and the section, and the
    /// nearest section when one is close. A file that is not there, or that is not valid YAML, is left to the readers, which say so.
    /// </summary>
    /// <exception cref="InvalidOperationException">The file has a section the console does not read.</exception>
    public static void RefuseUnknownSections(string path)
    {
        if (!File.Exists(path)) return;
        var diagnostics = new List<ConfigDiagnostic>();
        var root = StrictYamlReader.Read(File.ReadAllText(path), path, diagnostics);
        if (diagnostics.Any(d => d.Severity == ConfigSeverity.Error) || root is not YamlMapping mapping) return;
        foreach (var entry in mapping.Entries)
        {
            var name = entry.Key.Value;
            if (Sections.Contains(name, StringComparer.Ordinal)) continue;
            var nearest = DidYouMean.Closest(name, Sections) is { } close ? $" Did you mean '{close}'?" : "";
            throw new InvalidOperationException(
                $"{path}, line {entry.Key.Line}: '{name}' is not a section of the console's settings.{nearest} The sections are {string.Join(", ", Sections)}.");
        }
    }
}
