using System.Text;
using DbDataKit.Catalog;
using DbDataKit.Config.Yaml;
using DbDataKit.SampleData;

namespace DbDataKit.Authoring.Server;

/// <summary>A source table of a replication that sample data is made for: the mapping that reads it, its connection and its shape (<c>schema.table</c>).</summary>
public sealed record SyncSampleSource(string Mapping, string Connection, TableShape Shape);

/// <summary>The source tables of a replication filled with sample data, in a DuckDB file, or the problem that stopped it (naming its file).</summary>
public sealed record SyncSampleSourceResult(bool Ok, string? Error, IReadOnlyList<SyncSampleSource> Sources, IReadOnlyList<LoadedTable> Loaded);

/// <summary>
/// Sample data of a sync project: each source table a replication's mappings read is a table <c>&lt;schema&gt;.&lt;table&gt;</c>, typed by the columns the
/// draft's <c>catalog-cache.yaml</c> holds for it (each native type read as the connection's engine reads it, then held in DuckDB's type for it). The
/// project's <c>samples/&lt;schema&gt;/&lt;table&gt;.sql</c> or <c>.yaml</c> fills a table; a table with neither is filled by the generator. The rows go into a
/// DuckDB file, the source a replication then runs on in place of the live system. Nothing here opens a connection: the cache is a picture taken
/// by a read on a Runner.
/// Design: Shared/src/DbDataKit.SampleData/README.md#sample-queries
/// </summary>
public static class SyncSamples
{
    private static readonly UTF8Encoding Utf8 = new(false, true);

    /// <summary>
    /// The source tables of the replication <c>config/replications/&lt;replication&gt;/</c>: one per mapping of one source table (a mapping that reads a
    /// query, or several sources, has no table to sample). A table the cache does not hold, or a type the engine's reader does not know, is a problem.
    /// </summary>
    public static (IReadOnlyList<SyncSampleSource> Sources, IReadOnlyList<string> Problems) Sources(string root, string replication)
    {
        var folder = Path.Combine(root, "config", "replications", replication);
        var problems = new List<string>();
        var sources = new List<SyncSampleSource>();
        if (!Directory.Exists(Path.Combine(folder, "table-mappings"))) return (sources, [$"config/replications/{replication}/ has no table mappings."]);
        var cachePath = Path.Combine(root, CatalogCache.FileName);
        if (!File.Exists(cachePath)) return (sources, [$"The draft has no {CatalogCache.FileName}: sample source tables are typed by it. Refresh the catalog of the replication's source connection."]);
        var load = CatalogCache.Load(File.ReadAllText(cachePath, Utf8), CatalogCache.FileName);
        if (!load.Ok || load.Cache is not { } cache) return (sources, [$"{CatalogCache.FileName} has errors; its check reports them."]);

        var task = Read(Path.Combine(folder, "task.yaml"));
        var inherited = (task?.Get("endpoints") as YamlMapping)?.Get("source") as YamlMapping;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in Directory.EnumerateFiles(Path.Combine(folder, "table-mappings"), "*.yaml").Order(StringComparer.Ordinal))
        {
            var file = $"config/replications/{replication}/table-mappings/{Path.GetFileName(path)}";
            if (Read(path) is not { } mapping || mapping.Get("sources") is not YamlSequence { Items: [YamlMapping spec] }) continue;
            if (Text(spec, "query") is not null && Text(spec, "table") is null) continue;
            var connection = Text(spec, "connectionName") ?? Text(inherited, "connectionName");
            var schema = Text(spec, "schema") ?? "dbo";
            var table = Text(spec, "table");
            if (connection is null || table is null) continue;
            if (!cache.Connections.TryGetValue(connection, out var cached)) { problems.Add($"{file}: the connection '{connection}' has no entry in {CatalogCache.FileName}."); continue; }
            var found = cached.Tables.FirstOrDefault(t => string.Equals(t.Schema, schema, StringComparison.OrdinalIgnoreCase) && string.Equals(t.Name, table, StringComparison.OrdinalIgnoreCase));
            if (found is null) { problems.Add($"{file}: the source table {schema}.{table} is not in {CatalogCache.FileName}."); continue; }
            var name = found.Schema + "." + found.Name;
            if (!seen.Add(name)) continue;   // two mappings that read one table share its sample
            var (_, readType, unknown) = SyncOfflineCheck.TypesOf(root, connection);
            var columns = new List<ColumnShape>();
            foreach (var column in found.Columns)
            {
                var canonical = readType?.Invoke(column.Type);
                if (canonical is null || !canonical.IsMapped) { problems.Add($"{file}: the type {column.Type} of {name}.{column.Name} is not known offline ({unknown ?? canonical?.Note ?? "unmappable"})."); continue; }
                columns.Add(new ColumnShape(column.Name, StoreSamples.DuckDbType(canonical.Result!), column.Nullable && !column.Key));
            }
            sources.Add(new SyncSampleSource(Path.GetFileNameWithoutExtension(path), connection, new TableShape(name, columns, [.. found.Columns.Where(c => c.Key).Select(c => c.Name)])));
        }
        return (sources, problems);
    }

    /// <summary>Writes the replication's sample source tables into the DuckDB file <paramref name="duckDbPath"/>: queries and table files of <c>samples/</c> first, the generator for the rest.</summary>
    public static SyncSampleSourceResult WriteSource(string root, string replication, string duckDbPath, int seed, int scale)
    {
        var (sources, problems) = Sources(root, replication);
        if (problems.Count > 0) return new(false, string.Join(" ", problems), sources, []);
        var shapes = sources.Select(s => s.Shape).ToList();
        var set = Directory.Exists(Path.Combine(root, TableQueryLoader.SamplesFolder)) ? TableQueryLoader.Load(root) : TableQuerySet.Empty(TableQueryLoader.SamplesFolder);
        try
        {
            var loaded = TableQueryRunner.WriteFile(duckDbPath, shapes, set, seed, scale).ToList();
            var filled = loaded.Select(l => l.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            using var db = new DuckDB.NET.Data.DuckDBConnection($"DataSource={duckDbPath}");
            db.Open();
            foreach (var shape in shapes.Where(s => !filled.Contains(s.Name)))
            {
                TableQueryRunner.Create(db, shape);
                var dot = shape.Name.IndexOf('.', StringComparison.Ordinal);
                var target = $"\"{shape.Name[..dot].Replace("\"", "\"\"", StringComparison.Ordinal)}\".\"{shape.Name[(dot + 1)..].Replace("\"", "\"\"", StringComparison.Ordinal)}\"";
                var rows = SampleGenerator.Rows(shape, scale, seed);
                foreach (var row in rows)
                {
                    using var cmd = db.CreateCommand();
                    cmd.CommandText = $"INSERT INTO {target} VALUES ({string.Join(", ", row)})";
                    cmd.ExecuteNonQuery();
                }
                loaded.Add(new LoadedTable(shape.Name, "", rows.Count));
            }
            return new(true, null, sources, loaded);
        }
        catch (UnsupportedSampleTypeException ex)
        {
            return new(false, $"Sample values cannot be generated for `{ex.Column}` ({ex.Type}) of `{ex.Table}`: write its rows in samples/{ex.Table.Replace('.', '/')}.yaml or a query in samples/{ex.Table.Replace('.', '/')}.sql.", sources, []);
        }
        catch (SampleDataException ex) { return new(false, ex.Message, sources, []); }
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
