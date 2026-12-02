namespace DbDataKit.Apps.Bundling;

/// <summary>
/// The Bun release a build may run: the <c>VERSION</c> and, per platform, the SHA-256 of the program (<c>BIN_SHA256_&lt;rid&gt;</c>) that a
/// <c>bun.pin</c> records. <see cref="BuiltIn"/> is the repository's <c>bun.pin</c>, compiled into this library, so a server checks every Bun
/// against the pin it was built with and not against a file beside the program that anyone could change.
/// Design: docs/apps.md#where-the-bun-that-builds-an-app-comes-from
/// </summary>
public sealed class BunPin
{
    private readonly IReadOnlyDictionary<string, string> values;

    private BunPin(IReadOnlyDictionary<string, string> values, string source)
    {
        this.values = values;
        Source = source;
    }

    /// <summary>Where the pin was read from, for messages: a file's path, or <see cref="BuiltInSource"/>.</summary>
    public string Source { get; }

    /// <summary>The Bun release the pin names (<c>1.3.14</c>), or null when it names none.</summary>
    public string? Version => values.TryGetValue("VERSION", out var v) ? v : null;

    /// <summary>The SHA-256 of the pinned program for a platform (<c>linux-x64</c>, <c>win-x64</c>...), lower case, or null when the pin has none for it.</summary>
    public string? ProgramSha256(string rid) => values.TryGetValue("BIN_SHA256_" + rid.Replace('-', '_'), out var v) ? v.ToLowerInvariant() : null;

    /// <summary>Whether <paramref name="sha256"/> is the pinned program of any platform.</summary>
    public bool Records(string sha256) => values.Any(v => v.Key.StartsWith("BIN_SHA256_", StringComparison.Ordinal) && string.Equals(v.Value, sha256, StringComparison.OrdinalIgnoreCase));

    /// <summary>The pin in <paramref name="text"/>: <c>KEY=value</c> lines; comments and blank lines are skipped, and nothing is evaluated.</summary>
    public static BunPin Parse(string text, string source)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            var equals = line.IndexOf('=');
            if (equals <= 0) continue;
            values.TryAdd(line[..equals], line[(equals + 1)..]);
        }
        return new BunPin(values, source);
    }

    /// <summary>The pin in the file <paramref name="path"/>.</summary>
    public static BunPin Load(string path) => Parse(File.ReadAllText(path), path);

    /// <summary>The words a message uses for the pin compiled into this library.</summary>
    public const string BuiltInSource = "the built-in bun.pin";

    private static readonly Lazy<BunPin> builtIn = new(() =>
    {
        using var stream = typeof(BunPin).Assembly.GetManifestResourceStream("DbDataKit.Apps.Bundling.bun.pin")
            ?? throw new InvalidOperationException("This program was built without bun.pin, so it cannot tell the pinned Bun from another.");
        using var reader = new StreamReader(stream);
        return Parse(reader.ReadToEnd(), BuiltInSource);
    });

    /// <summary>The repository's <c>bun.pin</c>, compiled into this library.</summary>
    public static BunPin BuiltIn => builtIn.Value;
}
