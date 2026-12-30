namespace DbDataKit.Connections;

/// <summary>What checking a connection definition sent to a server gave: the definition, or the HTTP status that refuses it, the words and, for a definition that does not load, the loader's lines (never the value that was in the text).</summary>
public sealed record ConnectionCopyCheck(ConnectionDefinition? Definition, int Status, string? Error, IReadOnlyList<string> Diagnostics)
{
    public bool Ok => Definition is not null;
}

/// <summary>What a server accepts as a copy of a console connection (<c>PUT /api/v1/connection-copies/&lt;name&gt;</c>): the same checks on a Runner and a Gateway.</summary>
public static class ConnectionCopyRules
{
    public const int MaxDefinitionChars = 64 * 1024;

    public static bool NameOk(string name) => name.Length is > 0 and <= 64 && char.IsAsciiLetter(name[0]) && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '.' or '-');

    /// <summary>Whether the text of <paramref name="name"/> can be kept by <paramref name="server"/> (<c>this runner</c>): it names that connection and loads with the strict loader, which refuses a secret written as itself.</summary>
    public static ConnectionCopyCheck Check(string name, string? definition, string server)
    {
        static ConnectionCopyCheck Refused(int status, string error, IReadOnlyList<string>? diagnostics = null) => new(null, status, error, diagnostics ?? []);

        if (string.IsNullOrWhiteSpace(definition)) return Refused(400, "The body is {\"definition\": \"<the connection's yaml, with secret references>\"}.");
        if (definition.Length > MaxDefinitionChars) return Refused(413, $"A connection definition is at most {MaxDefinitionChars} characters.");
        if (!NameOk(name)) return Refused(400, $"'{name}' is not a connection name.");

        var load = ConnectionDefinitionLoader.LoadConnectionOfAnyKind(definition, $"the connection '{name}' sent to {server}");
        if (!load.Ok)
            return Refused(422, $"The connection '{name}' does not load.", [.. load.Diagnostics.Where(d => d.Severity == DbDataKit.Config.Yaml.ConfigSeverity.Error).Select(d => d.ToString())]);
        return string.Equals(load.Definition!.Name, name, StringComparison.Ordinal)
            ? new ConnectionCopyCheck(load.Definition, 200, null, [])
            : Refused(422, $"The definition names the connection '{load.Definition.Name}', not '{name}'.");
    }
}
