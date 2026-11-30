using System.Globalization;
using DbDataKit.Config.Yaml;

namespace DbDataKit.SampleData;

/// <summary>A column of a table file: its name and, for a table with no model, its type, whether it takes NULL and whether it is part of the key.</summary>
/// <param name="Type">The type as written (<c>string</c>, <c>DECIMAL(10,2)</c>); null when the file names the column only.</param>
public sealed record TableFileColumn(string Name, string? Type, bool Nullable, bool Key, int Line)
{
    /// <summary>The DuckDB type of <see cref="Type"/>: the descriptor names (<c>string</c>, <c>integer</c>, <c>number</c>, <c>boolean</c>, <c>date</c>, <c>datetime</c>) mapped, any other text as written.</summary>
    public string? DuckDbType => Type == null ? null : TableFile.DuckDbTypeOf(Type);
}

/// <summary>A row of a table file: one value per column, in the order of <c>columns</c>, null for NULL; the line it starts on.</summary>
public sealed record TableFileRow(IReadOnlyList<string?> Values, int Line);

/// <summary>
/// How the generator fills one column of a table's generated rows. <see cref="Values"/> (with <see cref="Weights"/>) picks from a list;
/// <see cref="References"/> picks a key of another table, <see cref="PerParent"/> times for each of its rows when given.
/// </summary>
public sealed record ColumnHint(string Column, IReadOnlyList<string?>? Values, IReadOnlyList<double>? Weights, string? References, (int Min, int Max)? PerParent, int Line);

/// <summary>
/// The table file: one table's rows as YAML (or JSON, which the same reader takes). <c>columns</c> names the columns once, <c>rows</c> holds each
/// row as a list in that order, and <c>hints</c> tells the generator how to make more rows. Every value is read as text and cast later to the
/// column's type; a plain <c>null</c>, <c>~</c> or empty value is NULL and the quoted text <c>"null"</c> is the string.
/// </summary>
/// <example>
/// <code>
/// columns: [order_id, customer_id, status]
/// rows:
///   - [1, 10, shipped]
///   - [2, 10, ~]
/// hints:
///   customer_id: {references: sales.customers, per_parent: [1, 20]}
///   status: {values: [shipped, open, cancelled], weights: [80, 15, 5]}
/// </code>
/// </example>
/// <param name="File">The file the table was read from, relative to the project root; messages name it.</param>
/// <param name="Rows">The fixed rows; null when the file has no <c>rows:</c>.</param>
/// <param name="Hints">The generator's hints; null when the file has no <c>hints:</c> (an empty <c>hints: {}</c> is an empty list).</param>
public sealed record TableFile(string File, IReadOnlyList<TableFileColumn> Columns, IReadOnlyList<TableFileRow>? Rows, IReadOnlyList<ColumnHint>? Hints)
{
    /// <summary>The version of the table file format.</summary>
    public const int Version = 1;

    /// <summary>The keys a table file may have.</summary>
    public static IReadOnlyList<string> Keys { get; } = ["columns", "rows", "hints"];

    private static readonly Dictionary<string, string> DescriptorTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["string"] = "VARCHAR", ["integer"] = "BIGINT", ["number"] = "DOUBLE", ["boolean"] = "BOOLEAN", ["date"] = "DATE", ["datetime"] = "TIMESTAMP",
    };

    /// <summary>A column type as DuckDB names it: a descriptor name mapped (<c>string</c> is <c>VARCHAR</c>), any other text as written.</summary>
    public static string DuckDbTypeOf(string type) => DescriptorTypes.TryGetValue(type.Trim(), out var t) ? t : type.Trim();

    /// <summary>Reads a table file; every problem is a diagnostic at its line. Null when the file has errors.</summary>
    public static TableFile? Read(string text, string file, List<ConfigDiagnostic> diagnostics) => new Reader(file, diagnostics).Read(text);

    /// <summary>Reads a table file, or throws a <see cref="SampleDataException"/> that lists every problem with its file and line.</summary>
    public static TableFile Parse(string text, string file)
    {
        var diags = new List<ConfigDiagnostic>();
        var table = Read(text, file, diags);
        if (table != null && !diags.HasErrors()) return table;
        throw new SampleDataException(string.Join(Environment.NewLine, diags.Where(d => d.Severity == ConfigSeverity.Error).Select(Describe)));
    }

    /// <summary>A problem as <c>file, line n: message</c>.</summary>
    internal static string Describe(ConfigDiagnostic d) => d.Line > 0 ? $"{d.Path}, line {d.Line}: {d.Message}" : $"{d.Path}: {d.Message}";

    /// <summary>
    /// The shape of the table <paramref name="name"/> this file fills. With a <paramref name="model"/>, the model's columns, types and key, and every
    /// column the file names must be one of them (a type the file gives must be the model's). With none, the file's typed columns, each with a type.
    /// </summary>
    public TableShape Shape(string name, TableShape? model)
    {
        if (model == null)
        {
            var untyped = Columns.FirstOrDefault(c => c.Type == null);
            if (untyped != null)
                throw new SampleDataException($"{File}, line {untyped.Line}: `{untyped.Name}` has no type, and no model declares `{name}`; write the column as {{name: {untyped.Name}, type: string}}.");
            return new TableShape(name, Columns.Select(c => new ColumnShape(c.Name, c.DuckDbType!, c.Nullable)).ToList(), Columns.Where(c => c.Key).Select(c => c.Name).ToList());
        }
        foreach (var c in Columns)
        {
            var declared = model.Columns.FirstOrDefault(m => string.Equals(m.Name, c.Name, StringComparison.OrdinalIgnoreCase))
                ?? throw new SampleDataException($"{File}, line {c.Line}: `{c.Name}` is not a column of `{model.Name}` (its columns: {string.Join(", ", model.Columns.Select(m => m.Name))}).");
            if (c.Type != null && !SameType(c.DuckDbType!, declared.Type))
                throw new SampleDataException($"{File}, line {c.Line}: `{c.Name}` is {c.Type} here and {declared.Type} in the model of `{model.Name}`; leave the type out or write the model's.");
        }
        if (Rows is { Count: > 0 })
        {
            var left = model.Columns.FirstOrDefault(m => !m.Nullable && !Columns.Any(c => string.Equals(c.Name, m.Name, StringComparison.OrdinalIgnoreCase)));
            if (left != null)
                throw new SampleDataException($"{File}: `columns` leaves out `{left.Name}`, which is NOT NULL in `{model.Name}`; add it to `columns` and give it a value in every row.");
        }
        return model;
    }

    private static bool SameType(string a, string b) =>
        string.Equals(string.Concat(a.Where(ch => !char.IsWhiteSpace(ch))), string.Concat(b.Where(ch => !char.IsWhiteSpace(ch))), StringComparison.OrdinalIgnoreCase);

    /// <summary>Build's rule for a value read as text: an unquoted empty value, <c>~</c> or <c>null</c> (any case of it) is NULL; anything else, quoted or not, is the text.</summary>
    internal static string? Value(YamlScalar s) => !s.Quoted && s.Value is "" or "~" or "null" or "Null" or "NULL" ? null : s.Value;

    private sealed class Reader(string file, List<ConfigDiagnostic> diags) : YamlFieldReader(file, diags)
    {
        private static readonly string[] ColumnKeys = ["name", "type", "nullable", "key"];
        private static readonly string[] HintKeys = ["values", "weights", "references", "per_parent"];

        public TableFile? Read(string text)
        {
            var before = Diagnostics.Count(d => d.Severity == ConfigSeverity.Error);
            var root = StrictYamlReader.Read(text, File, Diagnostics);
            if (root == null)
            {
                if (Diagnostics.Count(d => d.Severity == ConfigSeverity.Error) == before)
                    Diagnostics.Add(DefaultDiagnosticCatalog.Instance.Create(SharedCodes.MissingKey, File, 0, 0, "The file is empty; a table file has `columns` and `rows` or `hints`."));
                return null;
            }
            if (root is not YamlMapping map) { Add(SharedCodes.InvalidValue, root, "A table file is a mapping with `columns` and `rows` or `hints`."); return null; }
            CheckKeys(map, Keys, "a table file");

            var columns = ReadColumns(map);
            var rows = map.Get("rows") is { } rowsNode ? ReadRows(rowsNode, columns) : null;
            var hints = map.Get("hints") is { } hintsNode ? ReadHints(hintsNode, columns) : null;
            if (rows == null && hints == null && map.Get("rows") == null && map.Get("hints") == null)
                Add(SharedCodes.MissingKey, map, "A table file has `rows`, `hints` or both.", "Add `rows:` with the table's rows, or `hints:` for generated ones.");
            return Diagnostics.Count(d => d.Severity == ConfigSeverity.Error) > before || columns == null ? null : new TableFile(File, columns, rows, hints);
        }

        private List<TableFileColumn>? ReadColumns(YamlMapping map)
        {
            var node = map.Get("columns");
            if (node == null) { Add(SharedCodes.MissingKey, map, "Required key `columns` is missing.", "Add `columns: [a, b]` with the table's column names."); return null; }
            if (node is not YamlSequence seq || seq.Items.Count == 0) { Add(SharedCodes.InvalidValue, node, "`columns` is a list of column names, or of `{name, type}` for a table with no model."); return null; }
            var columns = new List<TableFileColumn>();
            foreach (var item in seq.Items)
            {
                TableFileColumn? column = null;
                if (item is YamlScalar s && s.Value.Length > 0) column = new TableFileColumn(s.Value, null, true, false, s.Line);
                else if (item is YamlMapping m)
                {
                    CheckKeys(m, ColumnKeys, "a column");
                    var name = Scalar(m, "name", required: true, m);
                    var type = Scalar(m, "type", required: false, m);
                    var nullable = Flag(m, "nullable", true);
                    var key = Flag(m, "key", false);
                    if (name != null) column = new TableFileColumn(name.Value, type?.Value, nullable, key, m.Line);
                }
                else Add(SharedCodes.InvalidValue, item, "A column is a name, or a mapping with `name` and `type`.");
                if (column == null) continue;
                if (columns.Any(c => string.Equals(c.Name, column.Name, StringComparison.OrdinalIgnoreCase)))
                    Add(SharedCodes.InvalidValue, item, $"`{column.Name}` is named twice in `columns`.");
                else columns.Add(column);
            }
            return columns;
        }

        private bool Flag(YamlMapping m, string key, bool fallback)
        {
            var node = m.Get(key);
            if (node == null) return fallback;
            if (node is YamlScalar { Quoted: false } s && (s.Value is "true" or "false")) return s.Value == "true";
            Add(SharedCodes.InvalidValue, node, $"`{key}` is true or false.");
            return fallback;
        }

        private List<TableFileRow>? ReadRows(YamlNode node, List<TableFileColumn>? columns)
        {
            if (node is not YamlSequence seq) { Add(SharedCodes.InvalidValue, node, "`rows` is a list of rows, each a list of values in the order of `columns`."); return null; }
            var rows = new List<TableFileRow>();
            foreach (var item in seq.Items)
            {
                if (item is not YamlSequence row) { Add(SharedCodes.InvalidValue, item, "A row is a list of values in the order of `columns`, such as `- [1, Canada]`."); continue; }
                if (columns != null && row.Items.Count != columns.Count)
                {
                    Add(SharedCodes.InvalidValue, row, $"The row has {row.Items.Count} value(s) and `columns` names {columns.Count}; a row gives every column, `null` where it has no value.");
                    continue;
                }
                var values = new List<string?>();
                foreach (var cell in row.Items)
                {
                    if (cell is YamlScalar s) values.Add(Value(s));
                    else Add(SharedCodes.InvalidValue, cell, "A value is a single value; quote text that holds a list or a mapping.");
                }
                rows.Add(new TableFileRow(values, row.Line));
            }
            return rows;
        }

        private List<ColumnHint>? ReadHints(YamlNode node, List<TableFileColumn>? columns)
        {
            if (node is not YamlMapping map) { Add(SharedCodes.InvalidValue, node, "`hints` is a mapping of column name to its hints, such as `status: {values: [open, shipped]}`."); return null; }
            var hints = new List<ColumnHint>();
            foreach (var entry in map.Entries)
            {
                if (entry.Value is not YamlMapping h) { Add(SharedCodes.InvalidValue, entry.Value, $"The hints of `{entry.Key.Value}` are a mapping, such as {{values: [a, b]}}."); continue; }
                CheckKeys(h, HintKeys, $"the hints of `{entry.Key.Value}`");
                if (columns != null && !columns.Any(c => string.Equals(c.Name, entry.Key.Value, StringComparison.OrdinalIgnoreCase)))
                    Add(SharedCodes.InvalidValue, entry.Key, $"`{entry.Key.Value}` has hints but is not in `columns`.");

                List<string?>? values = null;
                if (h.Get("values") is { } v)
                {
                    if (v is YamlSequence vs && vs.Items.Count > 0 && vs.Items.All(i => i is YamlScalar)) values = vs.Items.Cast<YamlScalar>().Select(Value).ToList();
                    else Add(SharedCodes.InvalidValue, v, "`values` is a list of one or more values.");
                }
                List<double>? weights = null;
                if (h.Get("weights") is { } w)
                {
                    weights = Numbers(w, "weights");
                    if (weights != null && values == null) { Add(SharedCodes.InvalidValue, w, "`weights` goes with `values`, one weight per value."); weights = null; }
                    else if (weights != null && values != null && weights.Count != values.Count) { Add(SharedCodes.InvalidValue, w, $"`weights` has {weights.Count} number(s) and `values` has {values.Count}; give one weight per value."); weights = null; }
                    else if (weights != null && (weights.Any(x => x < 0) || weights.Sum() <= 0)) { Add(SharedCodes.InvalidValue, w, "`weights` are zero or more, and at least one is more than zero."); weights = null; }
                }
                string? references = null;
                if (h.Get("references") is { } r)
                {
                    if (r is YamlScalar rs && rs.Value.Length > 0) references = rs.Value;
                    else Add(SharedCodes.InvalidValue, r, "`references` names a table, such as `sales.customers`.");
                    if (values != null) Add(SharedCodes.InvalidValue, r, "A column takes its values from `values` or from `references`, not both.");
                }
                (int, int)? perParent = null;
                if (h.Get("per_parent") is { } p)
                {
                    var range = Numbers(p, "per_parent");
                    if (range is not { Count: 2 } || range.Any(x => x != Math.Floor(x)) || range[0] < 0 || range[0] > range[1])
                        Add(SharedCodes.InvalidValue, p, "`per_parent` is [least, most], two whole numbers with least <= most, such as [1, 20].");
                    else if (references == null) Add(SharedCodes.InvalidValue, p, "`per_parent` goes with `references`: how many rows each row of the referenced table gets.");
                    else perParent = ((int)range[0], (int)range[1]);
                }
                hints.Add(new ColumnHint(entry.Key.Value, values, weights, references, perParent, entry.Key.Line));
            }
            if (hints.Count(x => x.PerParent != null) > 1)
                Add(SharedCodes.InvalidValue, map, "Only one column may have `per_parent`: it sets how many rows the table gets.");
            return hints;
        }

        private List<double>? Numbers(YamlNode node, string key)
        {
            if (node is YamlSequence seq && seq.Items.Count > 0)
            {
                var list = new List<double>();
                foreach (var item in seq.Items)
                    if (item is YamlScalar { Quoted: false } s && double.TryParse(s.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && double.IsFinite(d)) list.Add(d);
                    else { Add(SharedCodes.InvalidValue, item, $"`{key}` holds numbers."); return null; }
                return list;
            }
            Add(SharedCodes.InvalidValue, node, $"`{key}` is a list of numbers.");
            return null;
        }
    }
}
