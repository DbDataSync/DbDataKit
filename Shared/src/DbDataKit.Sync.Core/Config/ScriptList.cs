namespace DbDataKit.Sync.Core.Config;

/// <summary>One script of <c>config/scripts/</c>: its name, the slot it fills (or the reason its manifest cannot be read, in which case the kind is empty) and its language.</summary>
public sealed record ScriptEntry(string Name, string Kind, string Language, string? Error);

/// <summary>The scripts of a configuration repository, read without compiling or running any.</summary>
public static class ScriptList
{
    /// <summary>The scripts and the slot each fills; a manifest the strict reader refuses is listed with its reason, not left out.</summary>
    public static IReadOnlyList<ScriptEntry> Of(ConfigRepository repository)
    {
        var entries = new List<ScriptEntry>();
        foreach (var name in repository.ListScripts())
        {
            try
            {
                var manifest = repository.LoadScriptManifest(name);
                entries.Add(new(name, manifest.Kind, manifest.Language.ToString(), null));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                entries.Add(new(name, "", "", ex.Message));
            }
        }
        return entries;
    }
}
