using System.Globalization;
using System.Text;
using DbDataKit.DataModel;
using DbDataKit.Dialect;
using DuckDB.NET.Data;

namespace DbDataKit.SampleData;

/// <summary>The sample rows of one entity: its table (<c>model.entity</c>), the file that made them (a query, a table file, or none when the generator did), the columns (with the DuckDB type each was sampled in) and the first rows.</summary>
public sealed record EntitySample(string Table, string? File, IReadOnlyList<ColumnShape> Columns, long Rows, IReadOnlyList<object?[]> FirstRows);

/// <summary>What a sample run of a folder of Store models gave: the entities' rows, or the problem that stopped it (naming its file).</summary>
public sealed record ModelSampleResult(bool Ok, string? Error, IReadOnlyList<EntitySample> Entities);

/// <summary>
/// Sample data of a folder of Store models (a store project): each entity of each model in <c>models/</c> is a table <c>&lt;model&gt;.&lt;entity&gt;</c> (the model's schema and
/// the entity's table), typed by its attributes. The project's <c>samples/&lt;model&gt;/&lt;entity&gt;.sql</c> or <c>.yaml</c> fills a table as it fills a
/// build project's source; an entity with neither is filled by the generator from its attributes, <c>scale</c> rows. Everything runs in an in-memory
/// DuckDB under the shared settings (no extension, no file outside <c>samples/</c>), so the same seed gives the same rows on every run.
/// Design: Shared/src/DbDataKit.SampleData/README.md#sample-queries
/// </summary>
public static class ModelSamples
{
    /// <summary>The folder of a store project that holds its models.</summary>
    public const string ModelsFolder = "models";

    /// <summary>The table shapes of the models of a store project's <c>models/</c> folder; a file that does not load is left out (the project's check reports it).</summary>
    public static IReadOnlyList<TableShape> Shapes(string root)
    {
        var folder = Path.Combine(root, ModelsFolder);
        if (!Directory.Exists(folder)) return [];
        var shapes = new List<TableShape>();
        foreach (var file in Directory.EnumerateFiles(folder, "*.*", SearchOption.TopDirectoryOnly).Where(f => f.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".yml", StringComparison.OrdinalIgnoreCase)).Order(StringComparer.Ordinal))
        {
            var relative = ModelsFolder + "/" + Path.GetFileName(file);
            if (DataModelLoader.Load(File.ReadAllText(file, Encoding.UTF8), relative).Model is { } model) shapes.AddRange(Shapes(model));
        }
        return shapes;
    }

    /// <summary>A model's entities as table shapes: <c>model.entity</c>, each attribute in DuckDB's type, NOT NULL for a required or key attribute.</summary>
    public static IReadOnlyList<TableShape> Shapes(DataModel.DataModel model) =>
        model.Entities.Select(e => new TableShape(model.Name + "." + e.Name,
            e.Attributes.Select(a => new ColumnShape(a.Name, DuckDbType(a.Canonical), !(a.Required || e.Key.Contains(a.Name)))).ToList(), e.Key)).ToList();

    /// <summary>The DuckDB type that holds an attribute's values in a sample run.</summary>
    public static string DuckDbType(CanonicalType type) => type.Kind switch
    {
        CanonicalKind.Boolean => "BOOLEAN",
        CanonicalKind.Int8 => "TINYINT",
        CanonicalKind.Int16 => "SMALLINT",
        CanonicalKind.Int32 => "INTEGER",
        CanonicalKind.Int64 => "BIGINT",
        CanonicalKind.Decimal => $"DECIMAL({type.Precision ?? 18},{type.Scale ?? 0})",
        CanonicalKind.Float => "FLOAT",
        CanonicalKind.Double => "DOUBLE",
        CanonicalKind.Binary => "BLOB",
        CanonicalKind.Date => "DATE",
        CanonicalKind.Time => "TIME",
        CanonicalKind.Timestamp => type.TimeZone == true ? "TIMESTAMPTZ" : "TIMESTAMP",
        CanonicalKind.Guid => "UUID",
        CanonicalKind.Interval => "INTERVAL",
        _ => "VARCHAR",
    };

    /// <summary>Runs a store project's samples: every entity, the first <paramref name="limit"/> rows of each in a fixed order.</summary>
    public static ModelSampleResult Run(string root, int seed, int scale, int limit) => Run(root, Shapes(root), seed, scale, limit);

    /// <summary>
    /// Runs the samples of the project at <paramref name="root"/> for the tables <paramref name="shapes"/> name (any project's tables: a store model's entities, a
    /// replication's source tables): <c>samples/&lt;schema&gt;/&lt;table&gt;.sql</c> or <c>.yaml</c> where there is one, the generator for the rest, and the first
    /// <paramref name="limit"/> rows of each in a fixed order. With <paramref name="only"/>, only the files of those tables (and of the tables they read) run, so
    /// <c>samples/</c> may hold files for other tables. With <paramref name="file"/>, the tables are written into that new DuckDB file instead of memory, for a caller
    /// that reads all of their rows; the run leaves it closed.
    /// </summary>
    public static ModelSampleResult Run(string root, IReadOnlyList<TableShape> shapes, int seed, int scale, int limit, IReadOnlyCollection<string>? only = null, string? file = null)
    {
        var set = Directory.Exists(Path.Combine(root, TableQueryLoader.SamplesFolder)) ? TableQueryLoader.Load(root) : TableQuerySet.Empty(TableQueryLoader.SamplesFolder);
        using var db = new DuckDBConnection("DataSource=" + (file ?? ":memory:"));
        db.Open();
        try
        {
            foreach (var setting in TableQueryRunner.SettingsFor(set)) Exec(db, setting);
            var loaded = TableQueryRunner.Load(db, shapes, set, only, seed, scale).ToDictionary(t => t.Name, StringComparer.OrdinalIgnoreCase);
            var entities = new List<EntitySample>();
            // with only, a table outside it is declared (its file is not refused) but neither generated nor shown unless a file of the run read it
            foreach (var shape in shapes.Where(s => only == null || only.Contains(s.Name, StringComparer.OrdinalIgnoreCase) || loaded.ContainsKey(s.Name)))
            {
                string? source = null;
                if (loaded.TryGetValue(shape.Name, out var table)) source = table.File;
                else
                {
                    TableQueryRunner.Create(db, shape);
                    var (schema, name) = Split(shape.Name);
                    foreach (var row in SampleGenerator.Rows(shape, scale, seed))
                        Exec(db, $"INSERT INTO {Q(schema)}.{Q(name)} VALUES ({string.Join(", ", row)})");
                }
                entities.Add(Read(db, shape, source, limit));
            }
            return new ModelSampleResult(true, null, entities);
        }
        catch (UnsupportedSampleTypeException ex)
        {
            return new ModelSampleResult(false, $"Sample values cannot be generated for `{ex.Column}` ({ex.Type}) of `{ex.Table}`: write its rows in samples/{ex.Table.Replace('.', '/')}.yaml or a query in samples/{ex.Table.Replace('.', '/')}.sql.", []);
        }
        catch (SampleDataException ex) { return new ModelSampleResult(false, ex.Message, []); }
    }

    private static EntitySample Read(DuckDBConnection db, TableShape shape, string? file, int limit)
    {
        var (schema, name) = Split(shape.Name);
        var columns = shape.Columns.Select(c => c.Name).ToList();
        var list = string.Join(", ", columns.Select(Q));
        long count;
        using (var c = db.CreateCommand())
        {
            c.CommandText = $"SELECT count(*) FROM {Q(schema)}.{Q(name)}";
            count = Convert.ToInt64(c.ExecuteScalar(), CultureInfo.InvariantCulture);
        }
        var rows = new List<object?[]>();
        using var cmd = db.CreateCommand();
        // ordered by the key, then every column, so two runs with one seed show the same first rows
        var order = string.Join(", ", shape.Key.Concat(columns.Where(c => !shape.Key.Contains(c))).Select(Q));
        cmd.CommandText = $"SELECT {list} FROM {Q(schema)}.{Q(name)} ORDER BY {order} LIMIT {limit.ToString(CultureInfo.InvariantCulture)}";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var row = new object?[columns.Count];
            for (var i = 0; i < row.Length; i++) row[i] = reader.IsDBNull(i) ? null : reader.GetValue(i);
            rows.Add(row);
        }
        return new EntitySample(shape.Name, file, shape.Columns, count, rows);
    }

    /// <summary>A sample value as the text a grid reads: invariant numbers, ISO dates and times, <c>true</c>/<c>false</c>, hex for bytes.</summary>
    public static string Text(object value) => value switch
    {
        bool b => b ? "true" : "false",
        DateTime d => d.ToString(d.TimeOfDay == TimeSpan.Zero ? "yyyy-MM-dd" : "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture),
        DateTimeOffset o => o.ToString("O", CultureInfo.InvariantCulture),
        DateOnly d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        byte[] bytes => Convert.ToHexString(bytes),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? "",
    };

    private static (string, string) Split(string table)
    {
        var dot = table.IndexOf('.', StringComparison.Ordinal);
        return (table[..dot], table[(dot + 1)..]);
    }

    private static string Q(string identifier) => "\"" + identifier.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";

    private static void Exec(DuckDBConnection db, string sql)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }
}
