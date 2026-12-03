using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using DbDataKit.Config.Yaml;
using DbDataKit.SampleData;
using DbDataKit.Semantic.Abstractions;

namespace DbDataKit.Semantic;

// Design: docs/semantic/combine.md#registering-ad-hoc-tables
/// <summary>
/// The table document of an ad hoc table: <c>columns</c> with their types and <c>rows</c> as lists in that order, the block of the table file
/// (<c>DbDataKit.SampleData</c>, "Table files"). The block is read by <see cref="TableFile"/>, so a NULL, a quoted <c>"null"</c> and a row's
/// length follow the rules of a project's sample and seed rows, and each value is checked against its column's descriptor type here.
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
    // problem the reader finds at a line is the row at that line.
    private const int FirstRowLine = 3;

    private static readonly JsonSerializerOptions Compact = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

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
    /// and the descriptor a registration answers with. A row with too few or too many values, a value that is not one of its column's type, a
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

        var columns = file.Columns;
        var key = columns.Where(c => c.Key).ToList();
        var firstWithKey = new Dictionary<string, int>(StringComparer.Ordinal);
        var fileRows = file.Rows ?? [];
        for (var r = 0; r < fileRows.Count; r++)
        {
            var row = new Dictionary<string, object?>();
            for (var i = 0; i < columns.Count; i++)
            {
                var column = columns[i];
                var value = fileRows[r].Values[i];
                if (value is null)
                {
                    if (!column.Nullable) return [RowError(r, $"`{column.Name}` has `nullable: false` and the row gives it no value.")];
                    row[column.Name] = null;
                }
                else if (TryRead(value, column.Type!, out var typed)) row[column.Name] = typed;
                else return [RowError(r, $"`{value}` is not a value of `{column.Name}` ({column.Type}).")];
            }
            if (key.Count > 0)
            {
                var keyText = string.Join("\u001f", key.Select(c => row[c.Name] is { } v ? Json(v).ToJsonString() : "null"));
                if (firstWithKey.TryGetValue(keyText, out var first))
                    return [new QisError(Spec, "table_rows_invalid", $"$.rows[{r}]",
                        $"Rows {first} and {r}: the two rows have the same key ({string.Join(", ", key.Select(c => c.Name))}).")];
                firstWithKey[keyText] = r;
            }
            rows.Add(row);
        }
        descriptor = Describe(doc, file, rows);
        return [];
    }

    private static string PathOf(int line) => line >= FirstRowLine ? $"$.rows[{line - FirstRowLine}]" : "$.columns";

    private static QisError RowError(int row, string message) => new(Spec, "table_rows_invalid", $"$.rows[{row}]", $"Row {row}: {message}");

    private static readonly string[] DateTimeFormats =
    [
        "yyyy-MM-dd", "yyyy-MM-dd HH:mm", "yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd HH:mm:ss.FFFFFFF",
        "yyyy-MM-dd'T'HH:mm", "yyyy-MM-dd'T'HH:mm:ss", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF",
    ];

    /// <summary>
    /// A value of the table block, read as text, as a value of a descriptor type: <c>integer</c> a whole number (<see cref="long"/>), <c>number</c>
    /// a decimal (so <c>0.1</c> stays <c>0.1</c>), <c>boolean</c> <c>true</c> or <c>false</c>, <c>date</c> <c>yyyy-MM-dd</c> and <c>datetime</c>
    /// a date with an optional time (a space or <c>T</c> between them), both handed on as ISO text, and <c>string</c> the text as written.
    /// The checks run in this code, so registering a table does not open a database.
    /// </summary>
    private static bool TryRead(string text, string type, out object value)
    {
        var trimmed = text.Trim();
        var c = CultureInfo.InvariantCulture;
        switch (type)
        {
            case "string":
                value = text;
                return true;
            case "integer" when long.TryParse(trimmed, NumberStyles.AllowLeadingSign, c, out var whole):
                value = whole;
                return true;
            case "number" when decimal.TryParse(trimmed, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent, c, out var number):
                value = number;
                return true;
            case "boolean" when bool.TryParse(trimmed, out var flag):
                value = flag;
                return true;
            case "date" when DateOnly.TryParseExact(trimmed, "yyyy-MM-dd", c, DateTimeStyles.None, out var date):
                value = date.ToString("yyyy-MM-dd", c);
                return true;
            case "datetime" when DateTime.TryParseExact(trimmed, DateTimeFormats, c, DateTimeStyles.None, out var stamp):
                value = stamp.ToString("yyyy-MM-dd HH:mm:ss.FFFFFFF", c);
                return true;
            default:
                value = text;
                return false;
        }
    }

    private static JsonObject Describe(JsonObject doc, TableFile file, List<Dictionary<string, object?>> rows)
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
        var key = file.Columns.Where(c => c.Key).Select(c => (JsonNode)c.Name).ToArray();
        if (key.Length > 0) schema["primaryKey"] = new JsonArray(key);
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
}
