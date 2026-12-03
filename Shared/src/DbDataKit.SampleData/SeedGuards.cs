using System.Globalization;
using DbDataKit.Config.Yaml;
using DbDataKit.Transfer;

namespace DbDataKit.SampleData;

/// <summary>
/// The delete guards of a project's seeds, <c>seeds/delete-guards.yaml</c>: one entry per seed's table, in the YAML shape of Sync's reconcile guard
/// (<c>mode: none</c>, or <c>mode: ratio</c> with <c>maxRatio</c>, 0.5 when left out). A seed not listed has the default guard, at most half of its
/// table's rows deleted by one load.
/// </summary>
/// <example>
/// <code>
/// ref.country: {mode: ratio, maxRatio: 0.2}
/// ref.status: {mode: none}
/// </code>
/// </example>
public static class SeedGuards
{
    public const string File = "seeds/delete-guards.yaml";

    /// <summary>The version of the file's shape (the file carries none).</summary>
    public const int Version = 1;

    /// <summary>Reads the project's guards; none when the file is not there. A problem names the file and its line.</summary>
    public static IReadOnlyDictionary<string, DeleteGuard> Load(string projectRoot)
    {
        var path = Path.Combine(projectRoot, "seeds", "delete-guards.yaml");
        return System.IO.File.Exists(path) ? Parse(System.IO.File.ReadAllText(path)) : new Dictionary<string, DeleteGuard>(StringComparer.OrdinalIgnoreCase);
    }

    public static IReadOnlyDictionary<string, DeleteGuard> Parse(string text)
    {
        var diagnostics = new List<ConfigDiagnostic>();
        var root = StrictYamlReader.Read(text, File, diagnostics);
        if (diagnostics.FirstOrDefault(d => d.Severity == ConfigSeverity.Error) is { } error)
            throw new SampleDataException($"{File}, line {error.Line.ToString(CultureInfo.InvariantCulture)}: {error.Message}");
        var guards = new Dictionary<string, DeleteGuard>(StringComparer.OrdinalIgnoreCase);
        if (root is null || root is YamlScalar { Value: "" or "~" or "null" }) return guards;
        if (root is not YamlMapping map) throw new SampleDataException($"{File}: the file is a mapping of a seed's table (schema.table) to its guard, such as `ref.country: {{mode: ratio, maxRatio: 0.2}}`.");
        foreach (var entry in map.Entries)
        {
            var table = entry.Key.Value;
            var line = entry.Value.Line.ToString(CultureInfo.InvariantCulture);
            if (entry.Value is not YamlMapping guard) throw new SampleDataException($"{File}, line {line}: the guard of `{table}` is a mapping with `mode` (none or ratio) and, for ratio, `maxRatio`.");
            var mode = (guard.Get("mode") as YamlScalar)?.Value;
            guards[table] = mode switch
            {
                "none" => DeleteGuard.None,
                "ratio" => new DeleteGuard(Ratio(guard, table, line)),
                _ => throw new SampleDataException($"{File}, line {line}: the guard of `{table}` has mode `{mode}`; a guard's mode is none or ratio."),
            };
        }
        return guards;
    }

    private static double Ratio(YamlMapping guard, string table, string line)
    {
        if (guard.Get("maxRatio") is not YamlScalar value) return 0.5;
        if (double.TryParse(value.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var ratio) && ratio is >= 0 and <= 1) return ratio;
        throw new SampleDataException($"{File}, line {line}: `maxRatio` of `{table}` is `{value.Value}`; it is a number from 0 to 1, the share of the table's rows one load may delete.");
    }
}
