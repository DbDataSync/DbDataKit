using System.Globalization;
using DbDataKit.Config.Yaml;
using DbDataKit.Runner.Protocol.Server;

namespace DbDataKit.Runner.Connectors;

/// <summary>A <c>connections:</c> section the service does not take: the message names the file, the key and the line.</summary>
public sealed class HostedConnectionSettingsException(string message) : InvalidOperationException(message);

/// <summary>
/// The <c>connections:</c> section of the Runner's <c>server.yaml</c>: how much of the hosted calls the audit keeps, and how many handles one run may hold open at once.
/// <code>
/// connections:
///   audit: all                # or refusals: the opening of each connection, every refusal and every failure; the calls that succeed are traced and logged only
///   max_connections: 16       # connection handles one run may hold open at once
///   max_data_handles: 64      # files and query results one run may hold open at once
/// </code>
/// A file without the section, or a key left out, takes the defaults above. A value the section does not take stops the start, naming the file and the line.
/// Design: docs/integrations.md#hosted-connections
/// </summary>
/// <param name="Audit">Which hosted calls the audit keeps.</param>
/// <param name="Limits">The handles one run may hold open at once.</param>
public sealed record HostedConnectionSettings(HostedAuditLevel Audit, HostedHandleLimits Limits)
{
    /// <summary>The section's name in <c>server.yaml</c>.</summary>
    public const string Section = "connections";

    /// <summary>The largest number either limit takes.</summary>
    public const int MaxLimit = 4096;

    /// <summary>The settings of a file with no section: every call audited, 16 connections and 64 files or results.</summary>
    public static HostedConnectionSettings Default { get; } = new(HostedAuditLevel.All, new HostedHandleLimits());

    /// <summary>The section of <paramref name="serverYaml"/>; <see cref="Default"/> when the file or the section is absent.</summary>
    public static HostedConnectionSettings Load(string serverYaml)
    {
        if (!File.Exists(serverYaml)) return Default;
        var diagnostics = new List<ConfigDiagnostic>();
        var root = StrictYamlReader.Read(File.ReadAllText(serverYaml), serverYaml, diagnostics) as YamlMapping;
        if (diagnostics.FirstOrDefault(d => d.Severity == ConfigSeverity.Error) is { } error)
            throw new HostedConnectionSettingsException($"{serverYaml}: the file is not valid YAML ({error.Message}, line {error.Line}).");
        return Read(root?.Get(Section), serverYaml);
    }

    /// <summary>Reads the section's value; <paramref name="source"/> names the file in every refusal.</summary>
    public static HostedConnectionSettings Read(YamlNode? node, string source)
    {
        if (node is null) return Default;
        if (node is not YamlMapping section)
            throw new HostedConnectionSettingsException($"{source}: `{Section}` (line {node.Line}) must be a mapping, like `{Section}: {{ audit: all }}`.");
        foreach (var entry in section.Entries)
            if (entry.Key.Value is not ("audit" or "max_connections" or "max_data_handles"))
                throw new HostedConnectionSettingsException($"{source}: `{Section}.{entry.Key.Value}` (line {entry.Key.Line}) is not a setting; the section takes audit, max_connections and max_data_handles.");

        var audit = section.Get("audit") switch
        {
            null => Default.Audit,
            YamlScalar { Quoted: false, Value: "all" } => HostedAuditLevel.All,
            YamlScalar { Quoted: false, Value: "refusals" } => HostedAuditLevel.OpensAndRefusals,
            var other => throw new HostedConnectionSettingsException($"{source}: `{Section}.audit` (line {other.Line}) is `all` (every call) or `refusals` (the opening of each connection, every refusal and every failure)."),
        };

        int Limit(string key, int fallback)
        {
            var value = section.Get(key);
            if (value is null) return fallback;
            if (value is YamlScalar { Quoted: false } scalar && int.TryParse(scalar.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number is >= 1 and <= MaxLimit)
                return number;
            throw new HostedConnectionSettingsException($"{source}: `{Section}.{key}` (line {value.Line}) is a whole number from 1 to {MaxLimit}, like `{key}: {fallback}`.");
        }

        var defaults = Default.Limits;
        return new HostedConnectionSettings(audit, new HostedHandleLimits
        {
            Connections = Limit("max_connections", defaults.Connections),
            Data = Limit("max_data_handles", defaults.Data),
        });
    }
}
