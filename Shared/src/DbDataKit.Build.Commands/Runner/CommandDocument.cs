using System.Text.Json;

namespace DbDataKit.Build.Commands.Runner;

/// <summary>Reading a command's JSON document: its lines of text and its diagnostics in a sentence.</summary>
public static class CommandDocument
{
    /// <summary>The strings of the array <paramref name="name"/> (<c>messages</c>, <c>errors</c>), none when there is no such array.</summary>
    public static IEnumerable<string> Lines(JsonDocument document, string name) =>
        document.RootElement.TryGetProperty(name, out var lines) && lines.ValueKind == JsonValueKind.Array ? lines.EnumerateArray().Select(l => l.GetString() ?? "").ToList() : [];

    /// <summary>The diagnostics of the document as `code: title (what was found)`, which is what names a refused plan (DDB-450 for a plan that does not exist, DDB-447 for a structure the project does not expect).</summary>
    public static string Describe(JsonDocument document) =>
        document.RootElement.TryGetProperty("diagnostics", out var list) && list.ValueKind == JsonValueKind.Array
            ? string.Join("; ", list.EnumerateArray().Select(x => $"{x.GetProperty("code").GetString()}: {x.GetProperty("title").GetString()}{(x.TryGetProperty("found", out var found) && found.ValueKind == JsonValueKind.String ? " (" + found.GetString() + ")" : "")}"))
            : "";
}
