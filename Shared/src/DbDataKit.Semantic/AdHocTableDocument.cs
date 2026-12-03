using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using DbDataKit.Config.Yaml;
using DbDataKit.SampleData;
using DbDataKit.Semantic.Abstractions;
using DuckDB.NET.Data;

namespace DbDataKit.Semantic;

// Design: docs/semantic/combine.md#registering-ad-hoc-tables
/// <summary>
/// The table document of an ad hoc table: <c>columns</c> with their types and <c>rows</c> as lists in that order, the block of the table file
/// (<c>DbDataKit.SampleData</c>, "Table files"). The block is read by <see cref="TableFile"/> and its values are cast to the column types by
/// <see cref="TableRows.InsertFixed"/> in an in-memory DuckDB, so a value, a NULL and a key follow the same rules as a project's sample and seed rows.
/// </summary>
/// <example>
/// <code>
/// {"spec_version": "0.3", "kind": "table", "name": "adhoc.user_territories",
///  "columns": [{"name": "territory", "type": "string", "key": true}, {"name": "region_label", "type": "string"}],
///  "rows": [["Pacific", "WST-01"], ["Atlantic", "EST-01"]]}
/// </code>
/// </example>
public static class AdHocTableDocument
{
    private const string Spec = "mapping";

    // The block is written as JSON text for the table file reader: `columns` on the first line, then each row on a line of its own, so a
    // problem the reader or the loader finds at a line is the row at that line.
    private const int FirstRowLine = 3;

    private static readonly JsonSerializerOptions Compact = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static readonly Regex AtLine = new(@"^[^,]*, line (\d+): (.*)$", RegexOptions.Singleline);
    private static readonly Regex AtLines = new(@"^[^,]*, lines (\d+) and (\d+): (.*)$", RegexOptions.Singleline);

    /// <summary>
    /// The errors of a document in the shape the table document had before the table block: a <c>descriptor</c> with <c>schema.fields</c>, or rows
    /// written as objects of column to value. Empty for any other document, which the schema then checks.
    /// </summary>
    public static List<QisError> OldShape(JsonObject doc)
    {
        var oldRows = doc["rows"] is JsonArray rows && rows.Any(r => r is JsonObject);
        if (doc["descriptor"] is null && !oldRows) return [];
        var name = doc["name"] is JsonValue v && v.TryGetValue<string>(out var n) ? $"`{n}`" : "with no name";
        return
        [
            new QisError(Spec, "table_old_shape", doc["descriptor"] is not null ? "$.descriptor" : "$.rows",
                $"The table document {name} is in the old shape: a `descriptor` with `schema.fields` and each row an object of column to value. " +
                "Write the columns with their types under `columns` and each row as a list in that order, such as " +
                "\"columns\": [{\"name\": \"territory\", \"type\": \"string\"}], \"rows\": [[\"Pacific\"]]."),
        ];
    }

    /// <summary>
    /// Reads the block of a table document that passed the schema: its typed rows, one dictionary of column to value per row in the order given,
    /// and the descriptor a registration answers with. A row with too few or too many values, a value that does not cast to its column's type, a
    /// NULL in a column with <c>nullable: false</c> and two rows with the same key are errors at <c>$.rows[i]</c>.
    /// </summary>
    public static List<QisError> Read(JsonObject doc, out JsonObject? descriptor, out List<Dictionary<string, object?>> rows)
    {
        descriptor = null;
        rows = [];
        var name = doc["name"]!.GetValue<string>();
        var rowNodes = doc["rows"]!.AsArray();

        var text = new StringBuilder();
        text.Append("{\"columns\": ").Append(doc["columns"]!.ToJsonString(Compact)).Append(",\n\"rows\": [\n");
        for (var i = 0; i < rowNodes.Count; i++)
            text.Append(rowNodes[i]!.ToJsonString(Compact)).Append(i < rowNodes.Count - 1 ? ",\n" : "\n");
        text.Append("]}\n");

        var diagnostics = new List<ConfigDiagnostic>();
        var file = TableFile.Read(text.ToString(), name, diagnostics);
        var errors = diagnostics.Where(d => d.Severity == ConfigSeverity.Error)
            .Select(d => new QisError(Spec, "table_rows_invalid", PathOf(d.Line), d.Message)).ToList();
        if (errors.Count > 0 || file is null)
            return errors.Count > 0 ? errors : [new QisError(Spec, "table_rows_invalid", "$", $"The table document `{name}` has no columns and rows to read.")];

        var shape = file.Shape(name, null);
        try
        {
            rows = Load(shape, file);
        }
        catch (SampleDataException ex)
        {
            // expected: the caller's rows do not fit their columns; the message says which row and why, and is the answer
            return [Located(ex.Message)];
        }
        descriptor = Describe(doc, shape, file, rows);
        return [];
    }

    private static string PathOf(int line) => line >= FirstRowLine ? $"$.rows[{line - FirstRowLine}]" : "$.columns";

    private static QisError Located(string message)
    {
        if (AtLines.Match(message) is { Success: true } two)
        {
            var (a, b) = (int.Parse(two.Groups[1].Value, CultureInfo.InvariantCulture) - FirstRowLine, int.Parse(two.Groups[2].Value, CultureInfo.InvariantCulture) - FirstRowLine);
            return new QisError(Spec, "table_rows_invalid", $"$.rows[{b}]", $"Rows {a} and {b}: {two.Groups[3].Value}");
        }
        if (AtLine.Match(message) is { Success: true } one)
        {
            var row = int.Parse(one.Groups[1].Value, CultureInfo.InvariantCulture) - FirstRowLine;
            return new QisError(Spec, "table_rows_invalid", $"$.rows[{row}]", $"Row {row}: {one.Groups[2].Value}");
        }
        return new QisError(Spec, "table_rows_invalid", "$.rows", message);
    }

    /// <summary>The rows cast to the column types in an in-memory DuckDB that reads no file and loads no extension, read back in their order.</summary>
    private static List<Dictionary<string, object?>> Load(TableShape shape, TableFile file)
    {
        using var db = new DuckDBConnection("DataSource=:memory:");
        db.Open();
        foreach (var setting in TableQueryRunner.LockedSettings) Exec(db, setting);
        TableQueryRunner.Create(db, shape);
        TableRows.InsertFixed(db, shape, file);

        var dot = shape.Name.IndexOf('.');
        var table = $"{Quote(shape.Name[..dot])}.{Quote(shape.Name[(dot + 1)..])}";
        // dates and times come back as their ISO text, as a value from the sources is compared and shown
        var select = string.Join(", ", shape.Columns.Select(c => c.Type is "DATE" or "TIMESTAMP" ? $"CAST({Quote(c.Name)} AS VARCHAR)" : Quote(c.Name)));
        using var cmd = db.CreateCommand();
        cmd.CommandText = $"SELECT {select} FROM {table} ORDER BY rowid";
        using var reader = cmd.ExecuteReader();
        var rows = new List<Dictionary<string, object?>>();
        while (reader.Read())
        {
            var row = new Dictionary<string, object?>();
            for (var i = 0; i < shape.Columns.Count; i++)
                row[shape.Columns[i].Name] = reader.IsDBNull(i) ? null : Plain(reader.GetValue(i));
            rows.Add(row);
        }
        return rows;
    }

    // numbers are decimals, as a number in a JSON request is, so a weight of 0.1 is 0.1
    private static object Plain(object value) => value switch
    {
        double d when double.IsFinite(d) => (decimal)d,
        float f when float.IsFinite(f) => (decimal)f,
        int i => (long)i,
        _ => value,
    };

    private static JsonObject Describe(JsonObject doc, TableShape shape, TableFile file, List<Dictionary<string, object?>> rows)
    {
        var fields = new JsonArray();
        foreach (var column in file.Columns)
        {
            var values = rows.Select(r => r[column.Name]).ToList();
            var present = values.Where(v => v is not null).Select(v => Json(v!).ToJsonString()).ToList();
            fields.Add(new JsonObject
            {
                ["name"] = column.Name, ["type"] = column.Type, ["x_kind"] = "column",
                ["x_profile"] = new JsonObject
                {
                    ["nulls"] = values.Count - present.Count,
                    ["distinct"] = present.Distinct().Count(),
                    ["samples"] = new JsonArray(present.Distinct().Take(5).Select(v => JsonNode.Parse(v)).ToArray()),
                },
            });
        }
        var schema = new JsonObject { ["fields"] = fields };
        if (shape.Key.Count > 0) schema["primaryKey"] = new JsonArray(shape.Key.Select(k => (JsonNode)k).ToArray());
        var name = doc["name"]!.GetValue<string>();
        var descriptor = new JsonObject
        {
            ["descriptor_version"] = "1.0", ["name"] = name[(name.IndexOf('.') + 1)..], ["schema"] = schema, ["x_row_count"] = rows.Count,
        };
        if (doc["provenance"] is JsonObject provenance) descriptor["x_provenance"] = provenance.DeepClone();
        return descriptor;
    }

    private static JsonNode Json(object value) => value switch
    {
        long l => JsonValue.Create(l),
        decimal m => JsonValue.Create(m),
        bool b => JsonValue.Create(b),
        _ => JsonValue.Create(Convert.ToString(value, CultureInfo.InvariantCulture) ?? ""),
    };

    private static string Quote(string identifier) => "\"" + identifier.Replace("\"", "\"\"") + "\"";

    private static void Exec(DuckDBConnection db, string sql)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }
}
