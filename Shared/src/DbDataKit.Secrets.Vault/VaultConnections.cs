using DbDataKit.Connections;

namespace DbDataKit.Secrets.Vault;

/// <summary>The text of a vault connection (a <c>connection/2</c> file of a vault kind: references, never a value) and where it was read from, for the messages that name it.</summary>
public sealed record VaultConnectionText(string Yaml, string Origin);

/// <summary>Where a service finds its vault connections by name. A name it does not have is null.</summary>
public interface IVaultConnections
{
    VaultConnectionText? Find(string name);
}

/// <summary>
/// A folder of vault connection files, <c>&lt;name&gt;.yaml</c> (or <c>.yml</c>), read at each lookup, so a changed file is used by the next read. The name is a plain file name:
/// one with a path separator or a dot-dot finds nothing.
/// </summary>
public sealed class VaultConnectionFolder(string folder) : IVaultConnections
{
    public string Folder { get; } = folder;

    public VaultConnectionText? Find(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.IndexOfAny(['/', '\\']) >= 0 || name.Contains("..", StringComparison.Ordinal)) return null;
        foreach (var extension in new[] { ".yaml", ".yml" })
        {
            var path = Path.Combine(Folder, name + extension);
            if (File.Exists(path)) return new VaultConnectionText(File.ReadAllText(path), path);
        }
        return null;
    }
}

/// <summary>Vault connections from a lookup by name (a catalog that keeps texts, such as the copies the console hands a Runner).</summary>
public sealed class VaultConnectionLookup(Func<string, VaultConnectionText?> find) : IVaultConnections
{
    public VaultConnectionText? Find(string name) => find(name);
}

/// <summary>The first source that has the name: a file on this machine wins over a copy that was handed over.</summary>
public sealed class LayeredVaultConnections(params IVaultConnections[] layers) : IVaultConnections
{
    public VaultConnectionText? Find(string name)
    {
        foreach (var layer in layers)
            if (layer.Find(name) is { } found) return found;
        return null;
    }
}

/// <summary>Vault connections in memory (definitions built in code, tests).</summary>
public sealed class InMemoryVaultConnections(IReadOnlyDictionary<string, string> yamlByName) : IVaultConnections
{
    public VaultConnectionText? Find(string name) => yamlByName.TryGetValue(name, out var yaml) ? new VaultConnectionText(yaml, $"the vault connection '{name}'") : null;
}

/// <summary>Reads a vault connection's text with the shared strict loader; a file that does not load, or names another connection, is refused naming it.</summary>
public static class VaultConnectionReader
{
    public static ConnectionDefinition Read(string name, VaultConnectionText text)
    {
        var load = ConnectionDefinitionLoader.LoadVaultConnection(text.Yaml, text.Origin);
        if (!load.Ok)
            throw new InvalidDataException($"The vault connection '{name}' ({text.Origin}) does not load: {string.Join(" ", load.Diagnostics.Where(d => d.Severity == DbDataKit.Config.Yaml.ConfigSeverity.Error).Select(d => d.ToString()))}");
        if (!string.Equals(load.Definition!.Name, name, StringComparison.Ordinal))
            throw new InvalidDataException($"The vault connection '{name}' ({text.Origin}) names the connection '{load.Definition.Name}'; the file's name and the connection's name have to be the same.");
        return load.Definition;
    }
}
