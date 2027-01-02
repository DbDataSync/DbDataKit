using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DbDataKit.Build.Models;

/// <summary>
/// The replication mapping a model refers to (<c>replication: &lt;sync project&gt;/&lt;replication&gt;/&lt;mapping&gt;</c>), as the Sync project describes the table it writes: the table's schema and name, its columns
/// in logical types, its key, and the slot of each target connection in the Sync project's package. The model reads that table and does not build it, like a mapped model, and its columns are written once, in the mapping.
/// Design: DbDataBuild/docs/models.md#reading-the-table-a-replication-mapping-writes
/// </summary>
/// <param name="Reference">The reference as the model writes it.</param>
/// <param name="Project">The Sync project of the workspace.</param>
/// <param name="Package">The package the Sync project is published as on a Runner, whose target slots <paramref name="TargetSlots"/> name.</param>
/// <param name="TargetSlots">The slot of each target connection of the mapping (one, or one per target of a mapping that writes several).</param>
/// <param name="Continuous">True when the replication runs continuously (its own run keeps the table current, and a refresh runs no pass of it); false for a scheduled replication, whose mapping a refresh runs before the
/// models that read its table.</param>
public sealed record ReplicationMapping(string Reference, string Project, string Package, string Replication, string Mapping, IReadOnlyList<string> TargetSlots, string Schema, string Table,
    IReadOnlyList<ColumnDefinition> Columns, IReadOnlyList<string> Key, bool Continuous = false)
{
    /// <summary>The table the mapping writes, as a model names it: <c>schema.table</c>.</summary>
    public string TableName => $"{Schema}.{Table}";
}

/// <summary>What looking a reference up came to: the mapping, or the sentence that says why there is none.</summary>
public sealed record ReplicationLookup(ReplicationMapping? Mapping, string? Problem)
{
    public static ReplicationLookup Found(ReplicationMapping mapping) => new(mapping, null);
    public static ReplicationLookup Missing(string problem) => new(null, problem);
}

/// <summary>Where a project's loader finds the replication mappings its models refer to.</summary>
public interface IReplicationMappings
{
    ReplicationLookup Find(string project, string replication, string mapping);
}

/// <summary>
/// The references a model makes to a replication mapping, and where they are resolved. A host that has the workspace (the Workspace server) resolves them from the Sync project in the same draft and gives that resolver to
/// the commands it runs with <see cref="Use"/>; without one, the loader reads what a published package recorded (<see cref="RecordedReplications"/>), so the Runner loads the same models the Workspace checked.
/// </summary>
public static class ReplicationReferences
{
    /// <summary>The key of a model file that refers to a mapping.</summary>
    public const string Key = "replication";

    private static readonly AsyncLocal<IReplicationMappings?> Current = new();

    /// <summary>The three parts of <c>&lt;sync project&gt;/&lt;replication&gt;/&lt;mapping&gt;</c>, or null for text of another form. A mapping's name may hold dots (<c>dbo.orders</c>), never a <c>/</c>.</summary>
    public static (string Project, string Replication, string Mapping)? Parse(string text)
    {
        var parts = text.Split('/');
        return parts.Length == 3 && parts.All(p => p.Length > 0 && p.Trim() == p) ? (parts[0], parts[1], parts[2]) : null;
    }

    /// <summary>Resolves the references of the commands run until the result is disposed, on this call's flow only.</summary>
    public static IDisposable Use(IReplicationMappings mappings)
    {
        var before = Current.Value;
        Current.Value = mappings;
        return new Restore(before);
    }

    /// <summary>The resolver the loader of <paramref name="projectRoot"/> uses: the host's (<see cref="Use"/>), else the package's record, else null.</summary>
    public static IReplicationMappings? For(string projectRoot) => Current.Value ?? RecordedReplications.Read(projectRoot);

    private sealed class Restore(IReplicationMappings? before) : IDisposable
    {
        public void Dispose() => Current.Value = before;
    }
}

/// <summary>
/// The references of a published package (<c>rendered/replications.json</c>, format <c>build-replications/1</c>): each reference with the mapping it resolved to when the package was made, written by
/// <c>project publish</c> beside the project's files. A Runner loads the project's models from it, and Build's preflight reads the Sync package and its target slots from it. The Workspace never reads it: it resolves the
/// references from the draft.
/// <code>
/// {"schema": "build-replications/1", "references": [{"reference": "erp-sync/erp/orders", "project": "erp-sync", "package": "erp-sync", "replication": "erp", "mapping": "orders", "continuous": false,
///   "target_slots": ["warehouse"], "schema_name": "staging", "table": "orders", "columns": [{"name": "order_id", "type": "BIGINT", "nullable": false}], "key": ["order_id"]}]}
/// </code>
/// </summary>
public sealed class RecordedReplications(IReadOnlyList<ReplicationMapping> mappings, string? problem = null) : IReplicationMappings
{
    public const string Format = "build-replications/1";

    /// <summary>The file's path in the project, and in the package's files.</summary>
    public const string Path = "rendered/replications.json";

    public IReadOnlyList<ReplicationMapping> Mappings => mappings;

    /// <summary>Why the file could not be read, or null when it was.</summary>
    public string? Problem => problem;

    public ReplicationLookup Find(string project, string replication, string mapping)
    {
        if (problem is not null) return ReplicationLookup.Missing(problem);
        var reference = $"{project}/{replication}/{mapping}";
        return mappings.FirstOrDefault(m => m.Reference == reference) is { } found
            ? ReplicationLookup.Found(found)
            : ReplicationLookup.Missing($"{Path} records no mapping `{reference}`: the package was made before the model referred to it. Publish the project again from the Workspace.");
    }

    /// <summary>The record in <paramref name="projectRoot"/>, or null when there is none. A file that does not read answers every lookup with why.</summary>
    public static RecordedReplications? Read(string projectRoot)
    {
        var file = System.IO.Path.Combine(projectRoot, Path);
        if (!File.Exists(file)) return null;
        try { return Parse(File.ReadAllText(file)); }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or InvalidOperationException or FormatException or IOException)
        {
            // recovery: the record answers every lookup with the file's problem, so the model that refers to a mapping is the one reported
            return new RecordedReplications([], $"{Path} does not read ({ex.Message}); publish the project again from the Workspace.");
        }
    }

    /// <summary>Reads the file's text. Throws <see cref="InvalidDataException"/> naming the file for another format or a missing field.</summary>
    public static RecordedReplications Parse(string text)
    {
        var root = JsonNode.Parse(text) as JsonObject ?? throw new InvalidDataException($"{Path} is not a JSON object.");
        if ((string?)root["schema"] != Format) throw new InvalidDataException($"{Path} says `schema: {(string?)root["schema"]}`; this reader reads `{Format}`.");
        string Text(JsonNode? node, string key) => (string?)node?[key] ?? throw new InvalidDataException($"{Path}: a reference has no `{key}`.");
        IReadOnlyList<string> List(JsonNode? node, string key) => [.. (node?[key] as JsonArray ?? []).Select(v => (string?)v ?? throw new InvalidDataException($"{Path}: `{key}` holds a value that is not text."))];
        var mappings = new List<ReplicationMapping>();
        foreach (var item in root["references"] as JsonArray ?? [])
        {
            var columns = (item?["columns"] as JsonArray ?? []).Select(c => new ColumnDefinition(Text(c, "name"), Text(c, "type"), (bool?)c?["nullable"] ?? true)).ToList();
            // whether the replication is continuous decides whether a refresh runs the mapping: a record without it was made before the key existed, and is published again rather than guessed
            var continuous = item?["continuous"] is JsonValue flag && flag.TryGetValue<bool>(out var isContinuous) ? isContinuous
                : throw new InvalidDataException($"{Path}: the reference `{(string?)item?["reference"]}` does not say whether its replication is continuous (`continuous`); publish the project again from the Workspace.");
            mappings.Add(new ReplicationMapping(Text(item, "reference"), Text(item, "project"), Text(item, "package"), Text(item, "replication"), Text(item, "mapping"), List(item, "target_slots"),
                Text(item, "schema_name"), Text(item, "table"), columns, List(item, "key"), continuous));
        }
        return new RecordedReplications(mappings);
    }

    /// <summary>The file's text for <paramref name="mappings"/>, in the order of their references, so the same references make the same bytes.</summary>
    public static string Write(IEnumerable<ReplicationMapping> mappings)
    {
        var references = new JsonArray();
        foreach (var m in mappings.DistinctBy(m => m.Reference).OrderBy(m => m.Reference, StringComparer.Ordinal))
            references.Add(new JsonObject
            {
                ["reference"] = m.Reference, ["project"] = m.Project, ["package"] = m.Package, ["replication"] = m.Replication, ["mapping"] = m.Mapping, ["continuous"] = m.Continuous,
                ["target_slots"] = new JsonArray([.. m.TargetSlots.Select(s => (JsonNode?)s)]),
                ["schema_name"] = m.Schema, ["table"] = m.Table,
                ["columns"] = new JsonArray([.. m.Columns.Select(c => (JsonNode?)new JsonObject { ["name"] = c.Name, ["type"] = c.Type, ["nullable"] = c.Nullable })]),
                ["key"] = new JsonArray([.. m.Key.Select(k => (JsonNode?)k)]),
            });
        var text = new JsonObject { ["schema"] = Format, ["references"] = references }.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
        return text.Replace("\r\n", "\n", StringComparison.Ordinal) + "\n";
    }

    /// <summary>The file's bytes: UTF-8 without a byte order mark.</summary>
    public static byte[] Bytes(string text) => new UTF8Encoding(false).GetBytes(text);
}
