using System.Text;
using System.Text.Json.Nodes;
using DbDataKit.Catalog;
using DbDataKit.Config.Yaml;
using DbDataKit.Dialect;

namespace DbDataKit.Authoring.Server;

/// <summary>A column of a replication's source table as the catalog cache holds it: the native type, how the source engine's reader reads it, whether it takes null and whether it is in the key.</summary>
public sealed record SyncSampleColumn(string Name, string NativeType, CanonicalType Canonical, bool Nullable, bool Key);

/// <summary>A source table of a replication that sample data is made for: the mappings that read it, its connection, and its schema, name and columns as the cache spells them.</summary>
public sealed record SyncSampleSource(IReadOnlyList<string> Mappings, string Connection, string Schema, string Table, IReadOnlyList<SyncSampleColumn> Columns)
{
    /// <summary>The table's name in the sample data, and the path of its sample file under <c>samples/</c>: <c>schema.table</c>.</summary>
    public string Name => Schema + "." + Table;
}

/// <summary>
/// Makes the sample rows of a replication's source tables in the host's process and runs the replication on them:
/// <c>{ok, error, seed, scale, replication, tables, skipped, targets}</c>, each source table with its name, the file that made its rows (null: the generator),
/// its columns, its row count and its first rows as text, and each target table with its rows after the run, what of the mappings was left out and why a pass failed. The host gives it to
/// <see cref="WorkspaceManagement.Map"/>; this library does not run DuckDB, because serving modules reference it.
/// Design: Shared/src/DbDataKit.SampleData/README.md#sync-projects
/// </summary>
public delegate Task<JsonObject> SyncSampleRunner(string root, string replication, int seed, int scale, int limit, CancellationToken cancellationToken);

/// <summary>
/// The source tables of a replication in a sync draft, as sample data fills them: each table one of its mappings reads, typed by the draft's
/// <c>catalog-cache.yaml</c> (each native type read by the source engine's reader, as the offline check reads it, and the cache's key columns as the key).
/// Two mappings that read one table share it. A mapping that reads a query, or more than one source, has no table to fill and is listed as skipped.
/// Nothing here opens a connection or runs DuckDB: the host fills the tables.
/// Design: Shared/src/DbDataKit.SampleData/README.md#sync-projects
/// </summary>
public static class SyncSampleSources
{
    private static readonly UTF8Encoding Utf8 = new(false, true);

    /// <summary>What reading a replication gave: its source tables, the mappings skipped (with why), and the problems that stop a sample (each naming its file).</summary>
    public sealed record Result(IReadOnlyList<SyncSampleSource> Sources, IReadOnlyList<string> Skipped, IReadOnlyList<string> Problems);

    /// <summary>Whether <paramref name="name"/> is a replication's folder name a request may give: letters, digits, <c>-</c>, <c>_</c> and <c>.</c>, not starting with a dot.</summary>
    public static bool IsReplicationName(string? name) =>
        name is { Length: > 0 and <= 128 } && name[0] != '.' && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.');

    /// <summary>The source tables of <c>config/replications/&lt;replication&gt;/</c> in the draft at <paramref name="root"/>. Never throws for a damaged or missing file.</summary>
    public static Result Of(string root, string replication)
    {
        var folder = Path.Combine(root, "config", "replications", replication);
        var mappingsFolder = Path.Combine(folder, "table-mappings");
        if (!Directory.Exists(folder)) return new([], [], [$"The draft has no replication '{replication}' (config/replications/{replication}/)."]);
        if (!Directory.Exists(mappingsFolder)) return new([], [], [$"config/replications/{replication}/ has no table mappings."]);
        var cachePath = Path.Combine(root, CatalogCache.FileName);
        if (!File.Exists(cachePath))
            return new([], [], [$"The draft has no {CatalogCache.FileName}, and sample source tables are typed by it. Refresh the catalog of the replication's source connection, then sample again."]);
        CatalogCacheLoad load;
        try { load = CatalogCache.Load(File.ReadAllText(cachePath, Utf8), CatalogCache.FileName); }
        catch (Exception ex) when (ex is IOException or DecoderFallbackException or UnauthorizedAccessException)
        {
            return new([], [], [$"{CatalogCache.FileName} cannot be read: {ex.Message}"]);
        }
        if (!load.Ok || load.Cache is not { } cache) return new([], [], [$"{CatalogCache.FileName} has errors, reported by the draft's check."]);

        var endpoints = Read(Path.Combine(folder, "task.yaml"))?.Get("endpoints") as YamlMapping;
        var inherited = endpoints?.Get("source") as YamlMapping;
        var problems = new List<string>();
        var skipped = new List<string>();
        var sources = new List<(List<string> Mappings, SyncSampleSource Source)>();
        foreach (var path in Directory.EnumerateFiles(mappingsFolder, "*.yaml").Order(StringComparer.Ordinal))
        {
            var mappingName = Path.GetFileNameWithoutExtension(path);
            var file = $"config/replications/{replication}/table-mappings/{Path.GetFileName(path)}";
            if (Read(path) is not { } mapping) { problems.Add($"{file} cannot be read; the draft's check names the problem."); continue; }
            if (mapping.Get("sources") is not YamlSequence { Items: [YamlMapping spec] }) { skipped.Add($"{mappingName}: it reads more than one source, or none."); continue; }
            var table = Text(spec, "table");
            if (table is null) { skipped.Add($"{mappingName}: it reads a query, not a table."); continue; }
            var connection = Text(spec, "connectionName") ?? Text(inherited, "connectionName");
            if (connection is null) { problems.Add($"{file}: the source names no connection, and the replication's task.yaml gives none."); continue; }
            var database = spec.Get("database") is YamlScalar d && (d.Value.Length > 0 || d.Quoted) ? d.Value : Text(inherited, "database") ?? "";
            var schema = Text(spec, "schema") ?? "dbo";
            if (!cache.Connections.TryGetValue(connection, out var cached)) { problems.Add($"{file}: the connection '{connection}' has no entry in {CatalogCache.FileName}. Refresh its catalog."); continue; }
            var found = cached.Tables.FirstOrDefault(t =>
                string.Equals(t.Schema, schema, StringComparison.OrdinalIgnoreCase) && string.Equals(t.Name, table, StringComparison.OrdinalIgnoreCase)
                && (database.Length == 0 || t.Database.Length == 0 || string.Equals(t.Database, database, StringComparison.OrdinalIgnoreCase)));
            if (found is null) { problems.Add($"{file}: the source table {schema}.{table} is not in {CatalogCache.FileName}. Refresh the catalog, or correct the name."); continue; }
            if (sources.FirstOrDefault(s => s.Source.Connection == connection && string.Equals(s.Source.Name, found.Schema + "." + found.Name, StringComparison.OrdinalIgnoreCase)) is { Mappings: { } shared })
            {
                shared.Add(mappingName);   // two mappings that read one table share its sample
                continue;
            }
            var (_, readType, unknown) = SyncOfflineCheck.TypesOf(root, connection);
            var columns = new List<SyncSampleColumn>();
            var typed = true;
            foreach (var column in found.Columns)
            {
                var canonical = readType?.Invoke(column.Type);
                if (canonical is not { IsMapped: true, Result: { } type })
                {
                    problems.Add($"{file}: the type {column.Type} of {found.Schema}.{found.Name}.{column.Name} is not known offline ({unknown ?? canonical?.Note ?? "the reader has no type for it"}).");
                    typed = false;
                    continue;
                }
                columns.Add(new SyncSampleColumn(column.Name, column.Type, type, column.Nullable && !column.Key, column.Key));
            }
            if (!typed) continue;
            var names = new List<string> { mappingName };
            sources.Add((names, new SyncSampleSource(names, connection, found.Schema, found.Name, columns)));
        }
        return new(sources.Select(s => s.Source).ToList(), skipped, problems);
    }

    private static YamlMapping? Read(string path)
    {
        if (!File.Exists(path)) return null;
        string text;
        try { text = File.ReadAllText(path, Utf8); }
        catch (Exception ex) when (ex is IOException or DecoderFallbackException or UnauthorizedAccessException) { return null; }   // the draft's check reports a file it cannot read
        return StrictYamlReader.Read(text, Path.GetFileName(path), new List<ConfigDiagnostic>()) as YamlMapping;
    }

    private static string? Text(YamlMapping? map, string key) => map?.Get(key) is YamlScalar s && !(s.Value is "null" or "~" && !s.Quoted) && s.Value.Length > 0 ? s.Value : null;
}
