using System.Text.Json;
using System.Text.Json.Nodes;

namespace DbDataKit.Web.Trust;

/// <summary>
/// The settings of a server that keeps no state database (the ODBC proxy): the same names and values as a group's <c>setting</c> table
/// (<see cref="GroupSettings"/>), kept in one JSON file in the server's data folder, <c>server-settings.json</c>. The file is an object of names to
/// text values with its <c>schema</c> (<see cref="Schema"/>), written whole under a lock other processes honour, so a <c>pair</c> command and the running
/// server never lose each other's writes. A file that is not such an object, or names another schema, is refused with a message that names it; it is never replaced.
/// Example: after a join the file holds <c>{"schema": "server-settings/1", "joined-console:console-3f0c...": "{\"url\":\"https://console.example.com:7800\",...}"}</c>.
/// </summary>
public sealed class FileServerSettings(string path) : IGroupSettings
{
    /// <summary>The file's name in the server's data folder.</summary>
    public const string FileName = "server-settings.json";

    /// <summary>The file's format and its version, the value of its <c>schema</c> key.</summary>
    public const string Schema = "server-settings/1";

    private const string SchemaKey = "schema";

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    public string Path { get; } = path;

    public string? Get(string name)
    {
        using var gate = FileLock.Take(Path + ".lock");
        return name != SchemaKey && Read().TryGetPropertyValue(name, out var value) ? value?.GetValue<string>() : null;
    }

    public string Put(string name, string value, string? expected = null)
    {
        if (name == SchemaKey) throw new ArgumentException($"'{SchemaKey}' is the file's own key, not a setting.", nameof(name));
        using var gate = FileLock.Take(Path + ".lock");
        var all = Read();
        all[SchemaKey] = Schema;
        var current = all.TryGetPropertyValue(name, out var found) ? found?.GetValue<string>() : null;
        if (current is not null && current != expected) return current;
        all[name] = value;
        var temp = Path + ".tmp";
        File.WriteAllText(temp, all.ToJsonString(Indented) + "\n");
        File.Move(temp, Path, overwrite: true);
        return value;
    }

    private JsonObject Read()
    {
        if (!File.Exists(Path)) return [];
        JsonNode? node;
        try { node = JsonNode.Parse(File.ReadAllText(Path)); }
        catch (JsonException ex) { throw new InvalidDataException($"{Path} is not a JSON object of names and text values: {ex.Message}", ex); }
        if (node is not JsonObject all || all.Any(p => p.Value is not JsonValue v || v.GetValueKind() != JsonValueKind.String))
            throw new InvalidDataException($"{Path} is not a JSON object of names and text values; fix or remove it.");
        if (all.TryGetPropertyValue(SchemaKey, out var schema) && schema!.GetValue<string>() != Schema)
            throw new InvalidDataException($"{Path} is '{schema.GetValue<string>()}', and this program reads {Schema}.");
        return all;
    }
}
