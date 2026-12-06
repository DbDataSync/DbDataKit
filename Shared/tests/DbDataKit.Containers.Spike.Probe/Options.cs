using System.Text.Json;
using System.Text.Json.Nodes;

// The probe runs only inside Linux containers.
[assembly: System.Runtime.Versioning.SupportedOSPlatform("linux")]

namespace DbDataKit.Containers.Spike.Probe;

/// <summary>A command's options: <c>--name value</c> pairs (a name may repeat), <c>--flag</c> alone, and the words that are neither.</summary>
internal sealed class Options
{
    private readonly Dictionary<string, List<string>> values = new(StringComparer.Ordinal);
    private readonly HashSet<string> flags = new(StringComparer.Ordinal);

    public List<string> Words { get; } = [];

    /// <summary>Reads <paramref name="args"/> from <paramref name="start"/>; an option followed by another option, or by nothing, is a flag.</summary>
    public static Options Parse(string[] args, int start)
    {
        var options = new Options();
        for (var i = start; i < args.Length; i++)
        {
            var arg = args[i];
            if (!arg.StartsWith("--", StringComparison.Ordinal))
            {
                options.Words.Add(arg);
                continue;
            }
            var name = arg[2..];
            if (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
            {
                if (!options.values.TryGetValue(name, out var list)) options.values[name] = list = [];
                list.Add(args[++i]);
            }
            else
            {
                options.flags.Add(name);
            }
        }
        return options;
    }

    public string? Get(string name) => values.TryGetValue(name, out var list) ? list[^1] : null;

    public string Require(string name) => Get(name) ?? throw new ArgumentException($"--{name} is required.");

    public IReadOnlyList<string> All(string name) => values.TryGetValue(name, out var list) ? list : [];

    public int Int(string name, int fallback) => Get(name) is { } text ? int.Parse(text, System.Globalization.CultureInfo.InvariantCulture) : fallback;

    public bool Flag(string name) => flags.Contains(name) || Get(name) is "true" or "yes" or "1";
}

/// <summary>How the probe prints what it saw: one JSON document on standard output.</summary>
internal static class Output
{
    // the records are read by people: no escaping of characters such as + and '
    public static readonly JsonSerializerOptions Indented = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static readonly JsonSerializerOptions Compact = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static void Write(JsonNode node)
    {
        Console.Out.Write(node.ToJsonString(Indented));
        Console.Out.WriteLine();
        Console.Out.Flush();
    }

    /// <summary>The text of an exception for a record, with its type and inner exceptions, so nothing of why a step failed is lost.</summary>
    public static string Error(Exception e) => e.ToString().ReplaceLineEndings(" | ");
}
