using System.Collections;
using System.Reflection;
using DbDataKit.Config.Yaml;
using YamlDotNet.Serialization.NamingConventions;

namespace DbDataKit.Sync.Core.Config;

/// <summary>A configuration file that cannot be read as written: a syntax error, a repeated key, or a key the file kind does not have. The message names the file, the position and the key's path.</summary>
public sealed class ConfigFileException(string file, IReadOnlyList<ConfigDiagnostic> diagnostics, Exception? inner = null)
    : InvalidOperationException($"{Path.GetFileName(file)} cannot be read:{Environment.NewLine}{string.Join(Environment.NewLine, diagnostics.Select(d => "  " + d))}", inner)
{
    public string File { get; } = file;
    public IReadOnlyList<ConfigDiagnostic> Diagnostics { get; } = diagnostics;
}

/// <summary>Marks the property that holds a file's <c>checks:</c> section (plan 23a FQ04): not bound by the YAML serializer, read by <c>DbDataKit.Quality.CheckSection</c> in the strict check, so a bad check is reported with file and line like any other fault.</summary>
[AttributeUsage(AttributeTargets.Property)]
internal sealed class ChecksSectionAttribute : Attribute;

/// <summary>A key a file kind had before: a file that still has it is refused with <paramref name="advice"/> in place of the unknown-key message.</summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = true)]
internal sealed class RemovedKeyAttribute(string key, string advice) : Attribute
{
    public string Key { get; } = key;
    public string Advice { get; } = advice;
}

/// <summary>
/// The check a configuration file passes before it is bound to its type: read with the shared strict reader (syntax, repeated keys, no anchors or tags), then every mapping compared with the
/// properties of the type it will bind to, so an unknown key is an error with its path instead of being dropped. Plan 13, A01.
/// </summary>
internal static class StrictConfigFile
{
    private static readonly YamlDotNet.Serialization.INamingConvention Naming = CamelCaseNamingConvention.Instance;

    public static void Check<T>(string text, string file)
    {
        var diagnostics = new List<ConfigDiagnostic>();
        var root = StrictYamlReader.Read(text, file, diagnostics);
        if (root is not null && diagnostics.Count == 0)
        {
            CheckSchemaVersion(root, typeof(T), file, diagnostics);
            Walk(root, typeof(T), "", file, diagnostics);
        }
        if (diagnostics.Count > 0) throw new ConfigFileException(file, diagnostics);
    }

    /// <summary>Refuses a text that has a key <typeparamref name="T"/>'s file kind had before, for a reader that ignores what it does not know (a restore from history).</summary>
    public static void RefuseRemovedKeys<T>(string text, string file)
    {
        var diagnostics = new List<ConfigDiagnostic>();
        var root = StrictYamlReader.Read(text, file, diagnostics);
        var removed = new List<ConfigDiagnostic>();
        if (root is not null) Walk(root, typeof(T), "", file, diagnostics, removed);
        if (removed.Count > 0) throw new ConfigFileException(file, removed);
    }

    private static void CheckSchemaVersion(YamlNode root, Type type, string file, List<ConfigDiagnostic> diagnostics)
    {
        var reads = ConfigSchema.ReadsOf(type);
        var current = reads.Current;
        var catalog = DefaultDiagnosticCatalog.Instance;
        if (root is not YamlMapping map) return;
        if (map.GetEntry("schemaVersion") is not { } entry)
        {
            diagnostics.Add(catalog.Create(SharedCodes.SchemaVersionInvalid, file, 1, 1,
                $"The file has no `schemaVersion`. Files written before format versions existed are not read; add `schemaVersion: {current}` once the file matches the current format.", keyPath: "schemaVersion"));
            return;
        }
        var text = (entry.Value as YamlScalar)?.Value;
        if (!int.TryParse(text, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var version) || version < 1)
            diagnostics.Add(catalog.Create(SharedCodes.SchemaVersionInvalid, file, entry.Key.Line, entry.Key.Column, "`schemaVersion` must be a positive whole number.", keyPath: "schemaVersion"));
        else if (version > current)
            diagnostics.Add(catalog.Create(SharedCodes.SchemaVersionNewer, file, entry.Key.Line, entry.Key.Column, $"The file is format {version}, which is newer than this version of Sync reads (format {current}). Update Sync; it does not read part of a newer file.", keyPath: "schemaVersion"));
        else if (!reads.Reads(version))
            diagnostics.Add(catalog.Create(SharedCodes.SchemaVersionInvalid, file, entry.Key.Line, entry.Key.Column, $"The file is format {version}, which this version of Sync no longer reads (current: {current}). {ConfigSchema.HowToMove(type, version, current)}", keyPath: "schemaVersion"));
    }

    /// <summary>Checks the file, then binds it; a value of the wrong shape (a word where a number goes) is reported the same way, with its position.</summary>
    public static T Load<T>(string text, string file, Func<string, T> bind)
    {
        Check<T>(text, file);
        return Bind(text, file, bind);
    }

    /// <summary>Binds without the key check (the caller made it); a value of the wrong shape is reported with its position.</summary>
    public static T Bind<T>(string text, string file, Func<string, T> bind)
    {
        try { return bind(text); }
        catch (YamlDotNet.Core.YamlException ex)
        {
            throw new ConfigFileException(file, [DefaultDiagnosticCatalog.Instance.Create(SharedCodes.InvalidValue, file, (int)ex.Start.Line, (int)ex.Start.Column, ex.InnerException?.Message ?? ex.Message)], ex);
        }
    }

    /// <summary>The key check on one part of a file: <paramref name="node"/> against the properties of <typeparamref name="T"/>, reported under <paramref name="path"/>.</summary>
    public static void CheckNode<T>(YamlNode node, string path, string file, List<ConfigDiagnostic> diagnostics) =>
        Walk(node, typeof(T), path, file, diagnostics);

    private static void Walk(YamlNode node, Type type, string path, string file, List<ConfigDiagnostic> diagnostics, List<ConfigDiagnostic>? removedKeys = null)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (type == typeof(string) || type.IsPrimitive || type.IsEnum || type.IsAbstract || type.IsInterface || type == typeof(object)) return;

        if (TryDictionaryValue(type, out var valueType))
        {
            if (node is YamlMapping dict)
                foreach (var e in dict.Entries) Walk(e.Value, valueType, Join(path, e.Key.Value), file, diagnostics, removedKeys);
            return;
        }
        if (type != typeof(string) && typeof(IEnumerable).IsAssignableFrom(type))
        {
            var itemType = type.IsArray ? type.GetElementType()! : type.IsGenericType ? type.GetGenericArguments()[0] : typeof(object);
            if (node is YamlSequence seq)
                for (var i = 0; i < seq.Items.Count; i++) Walk(seq.Items[i], itemType, $"{path}[{i}]", file, diagnostics, removedKeys);
            return;
        }
        if (node is not YamlMapping map || !type.IsClass) return;

        var properties = type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.GetIndexParameters().Length == 0
                && (p.GetCustomAttribute<ChecksSectionAttribute>() is not null || p.CanWrite && p.GetCustomAttribute<YamlDotNet.Serialization.YamlIgnoreAttribute>() is null))
            .ToDictionary(p => p.GetCustomAttribute<YamlDotNet.Serialization.YamlMemberAttribute>()?.Alias ?? Naming.Apply(p.Name), p => p, StringComparer.Ordinal);
        foreach (var entry in map.Entries)
        {
            var keyPath = Join(path, entry.Key.Value);
            if (!properties.TryGetValue(entry.Key.Value, out var property))
            {
                if (type.GetCustomAttributes<RemovedKeyAttribute>(inherit: false).FirstOrDefault(r => r.Key == entry.Key.Value) is { } removed)
                {
                    var refusal = DefaultDiagnosticCatalog.Instance.Create(SharedCodes.UnknownKey, file, entry.Key.Line, entry.Key.Column,
                        $"{FileSubject(type, file)}: `{keyPath}` is no longer a setting. {removed.Advice}", keyPath: keyPath);
                    diagnostics.Add(refusal);
                    removedKeys?.Add(refusal);
                    continue;
                }
                var near = DidYouMean.Closest(entry.Key.Value, properties.Keys);
                diagnostics.Add(DefaultDiagnosticCatalog.Instance.Create(SharedCodes.UnknownKey, file, entry.Key.Line, entry.Key.Column,
                    $"`{keyPath}` is not a setting here.{(near is null ? "" : $" Did you mean `{Join(path, near)}`?")}", keyPath: keyPath));
                continue;
            }
            if (property.GetCustomAttribute<ChecksSectionAttribute>() is not null)
                DbDataKit.Quality.CheckSection.Read(entry.Value, file, diagnostics);
            else
                Walk(entry.Value, property.PropertyType, keyPath, file, diagnostics, removedKeys);
        }
    }

    // what the file is about, for a message: the mapping the file is, or the replication its task.yaml belongs to
    private static string FileSubject(Type type, string file) =>
        type == typeof(EndpointRef) ? $"Replication '{Path.GetFileName(Path.GetDirectoryName(file))}'" : $"Table mapping '{Path.GetFileNameWithoutExtension(file)}'";

    private static string Join(string path, string key) => path.Length == 0 ? key : $"{path}.{key}";

    private static bool TryDictionaryValue(Type type, out Type valueType)
    {
        foreach (var t in type.GetInterfaces().Append(type))
            if (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(IDictionary<,>)) { valueType = t.GetGenericArguments()[1]; return true; }
        valueType = typeof(object);
        return false;
    }
}
