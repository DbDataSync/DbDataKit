using DbDataKit.Build.Core;
using DbDataKit.Build.Models.Yaml;

namespace DbDataKit.Build.Models;

/// <summary>A cell of a test row. <c>Text</c> is the value as written (always a string, cast by DuckDB to the column's declared type); null is SQL NULL.</summary>
public sealed record TestValue(string? Text, int Line);

/// <summary>A column a table block names.</summary>
public sealed record TestColumn(string Name, int Line);

/// <summary>One row of a table block: one value per column, in the order of <c>columns</c>.</summary>
public sealed record TestRow(IReadOnlyList<TestValue> Values, int Line);

/// <summary>
/// A table block: <c>columns</c> named once and each row a list of values in that order, the block of the table file
/// (Design: Shared/src/DbDataKit.SampleData/README.md#table-files). A column the block leaves out is NULL in every row.
/// </summary>
public sealed record TestTable(IReadOnlyList<TestColumn> Columns, IReadOnlyList<TestRow> Rows, int Line);

/// <summary>The rows to put in one table the model's query reads.</summary>
public sealed record GivenTable(string Table, TestTable Rows, int Line);

/// <param name="Expect">The rows the query must return (null: not checked).</param>
/// <param name="Ordered">The rows must come back in this order.</param>
/// <param name="Assert">A DuckDB SELECT over a table named `result` that returns violations (null: none).</param>
public sealed record ModelTestCase(string Name, int Line, IReadOnlyList<GivenTable> Given, TestTable? Expect, bool Ordered, string? Assert);

/// <summary>A model test file (`tests/models/&lt;name&gt;.yml`, DESIGN.md 9.8): cases of given rows and what the model's query must return for them.</summary>
public sealed record ModelTestFile(string Name, string File, string Model, string? Description, string Severity, IReadOnlyList<string> Tags, IReadOnlyList<ModelTestCase> Cases);

public static class ModelTestLoader
{
    public const string Directory = "tests/models";

    /// <summary>
    /// The format of a model test file: 2 writes each `given` table and `expect` as a table block (`columns` once, each row a list). The file has no
    /// version key; a file of format 1 (each row a mapping of column to value) is refused naming the file. Registered in docs/formats.json.
    /// </summary>
    public const int Version = 2;

    public static IReadOnlyList<string> Discover(string projectRoot)
    {
        var dir = Path.Combine(projectRoot, Directory);
        if (!System.IO.Directory.Exists(dir)) return [];
        return System.IO.Directory.EnumerateFiles(dir, "*.yml", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(projectRoot, f).Replace('\\', '/')).OrderBy(f => f, StringComparer.Ordinal).ToList();
    }

    /// <summary>`tests/models/marts/fct_orders.yml` is the test `marts.fct_orders`, which is also the model it tests unless `model:` says otherwise.</summary>
    public static string NameOf(string file) => file[(Directory.Length + 1)..^".yml".Length].Replace('/', '.');

    public static ModelTestFile? Load(string text, string file, List<Diagnostic> diags)
    {
        var before = diags.Count;
        var (description, severity, tags) = TestHeader.Parse(text.Replace("\r\n", "\n").Split('\n'), "#", file, "a model test", diags);
        var root = StrictYamlReader.Read(text, file, diags);
        if (root == null)
        {
            if (diags.Count == before) diags.Add(new Diagnostic(DiagnosticCatalog.MissingKey, new(file, 1, 1), "The file is empty. Required key: cases."));
            return null;
        }
        var name = NameOf(file);
        var result = new Reader(file, diags).Read(root, name);
        return diags.Count > before || result == null ? null : new ModelTestFile(name, file, result.Value.Model, description, severity ?? "error", tags ?? [], result.Value.Cases);
    }

    private sealed class Reader(string file, List<Diagnostic> diags) : YamlFieldReader(file, diags)
    {
        public (string Model, List<ModelTestCase> Cases)? Read(YamlNode root, string defaultModel)
        {
            if (root is not YamlMapping top) { Add(DiagnosticCatalog.InvalidValue, root, "A model test must be a mapping with `cases`."); return null; }
            CheckKeys(top, ["model", "cases"], "a model test");
            var model = Scalar(top, "model", required: false, at: top)?.Value ?? defaultModel;
            var cases = new List<ModelTestCase>();
            if (top.Get("cases") is not { } casesNode) { Add(DiagnosticCatalog.MissingKey, top, "Required key `cases` is missing.", fix: "Add `cases:` with at least one case."); return (model, cases); }
            if (casesNode is not YamlSequence seq || seq.Items.Count == 0) { Add(DiagnosticCatalog.InvalidValue, casesNode, "`cases` must be a non-empty list."); return (model, cases); }
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in seq.Items)
                if (ReadCase(item) is { } c)
                {
                    if (!names.Add(c.Name)) Add(DiagnosticCatalog.DuplicateKey, item, $"The case `{c.Name}` is defined more than once.");
                    cases.Add(c);
                }
            return (model, cases);
        }

        private ModelTestCase? ReadCase(YamlNode node)
        {
            if (node is not YamlMapping map) { Add(DiagnosticCatalog.InvalidValue, node, "Each case must be a mapping with `name` and `expect` or `assert`."); return null; }
            CheckKeys(map, ["name", "given", "expect", "assert"], "a case");
            var name = Scalar(map, "name", required: true, at: map);
            var given = new List<GivenTable>();
            if (map.Get("given") is { } g)
            {
                if (g is not YamlMapping gm) Add(DiagnosticCatalog.InvalidValue, g, "`given` must map each table name to its rows: `columns` and `rows`.");
                else
                    foreach (var e in gm.Entries)
                    {
                        if (given.Any(x => x.Table == e.Key.Value)) { Add(DiagnosticCatalog.DuplicateKey, e.Key, $"The table `{e.Key.Value}` is given twice."); continue; }
                        if (ReadBlock(e.Value, $"given.{e.Key.Value}", ["columns", "rows"]) is { } block) given.Add(new GivenTable(e.Key.Value, block.Table, e.Key.Line));
                    }
            }

            TestTable? expect = null;
            var ordered = false;
            if (map.Get("expect") is { } x && ReadBlock(x, "expect", ["columns", "rows", "ordered"]) is { } expected)
            {
                expect = expected.Table;
                if (Scalar(expected.Map, "ordered", required: false, at: expected.Map) is { } o)
                {
                    if (o.Value is "true" or "false") ordered = o.Value == "true";
                    else Add(DiagnosticCatalog.InvalidValue, o, $"ordered is `{o.Value}`.", "true or false (lowercase).");
                }
            }
            string? assertSql = null;
            if (map.Get("assert") is { } a)
            {
                if (a is YamlScalar s && s.Value.Trim().Length > 0) assertSql = s.Value;
                else Add(DiagnosticCatalog.InvalidValue, a, "`assert` must be a SELECT over the table `result` that returns the violating rows.");
            }
            if (map.Get("expect") == null && map.Get("assert") == null)
                Add(DiagnosticCatalog.MissingKey, map, "A case needs `expect` (rows) or `assert` (a query), or both.", fix: "Add `expect:` or `assert:`.");
            return name == null ? null : new ModelTestCase(name.Value, name.Line, given, expect, ordered, assertSql);
        }

        private bool formatOneReported;

        /// <summary>
        /// A table block: `columns`, a list of column names, and `rows`, each a list of values in that order. A value is read as text: a plain `null`,
        /// `~` or empty value is NULL and the quoted text "null" is the string. Rows written as mappings are the first format of the file, refused once per file.
        /// </summary>
        private (TestTable Table, YamlMapping Map)? ReadBlock(YamlNode node, string where, string[] keys)
        {
            if (IsFormatOne(node)) { FormatOne(node); return null; }
            if (node is not YamlMapping map) { Add(DiagnosticCatalog.InvalidValue, node, $"`{where}` must be a table block: `columns` (the column names) and `rows` (each a list of values in that order)."); return null; }
            CheckKeys(map, keys, $"`{where}`");
            var before = Diagnostics.Count;

            var columns = new List<TestColumn>();
            if (map.Get("columns") is not { } columnsNode)
                Add(DiagnosticCatalog.MissingKey, map, $"Required key `columns` is missing in `{where}`.", fix: "Add `columns: [a, b]` with the names of the columns the rows give.");
            else if (columnsNode is not YamlSequence names || names.Items.Count == 0)
                Add(DiagnosticCatalog.InvalidValue, columnsNode, $"`{where}.columns` must be a non-empty list of column names, such as `[order_id, amount]`.");
            else
                foreach (var item in names.Items)
                {
                    if (item is not YamlScalar { Value.Length: > 0 } s) { Add(DiagnosticCatalog.InvalidValue, item, $"Entries of `{where}.columns` must be column names."); continue; }
                    if (columns.Any(c => string.Equals(c.Name, s.Value, StringComparison.OrdinalIgnoreCase))) { Add(DiagnosticCatalog.DuplicateKey, s, $"Column `{s.Value}` is named twice in `{where}.columns`."); continue; }
                    columns.Add(new TestColumn(s.Value, s.Line));
                }

            var rows = new List<TestRow>();
            if (map.Get("rows") is not { } rowsNode)
                Add(DiagnosticCatalog.MissingKey, map, $"Required key `rows` is missing in `{where}`.", fix: "Add `rows:` (a list of rows, each a list of values; `[]` for no rows).");
            else if (rowsNode is not YamlSequence seq)
                Add(DiagnosticCatalog.InvalidValue, rowsNode, $"`{where}.rows` must be a list of rows, each a list of values in the order of `columns`.");
            else
                foreach (var item in seq.Items)
                {
                    if (item is not YamlSequence row) { Add(DiagnosticCatalog.InvalidValue, item, $"Each row of `{where}` must be a list of values in the order of `columns`, such as `- [1, 10.00]`."); continue; }
                    if (columns.Count > 0 && row.Items.Count != columns.Count)
                    {
                        Add(DiagnosticCatalog.InvalidValue, row, $"The row has {row.Items.Count} value(s) and `{where}.columns` names {columns.Count}; a row gives every column, `null` where it has no value.");
                        continue;
                    }
                    var values = new List<TestValue>();
                    foreach (var cell in row.Items)
                    {
                        if (cell is not YamlScalar v) { Add(DiagnosticCatalog.InvalidValue, cell, "A value must be a scalar; quote text that holds a list or a mapping."); continue; }
                        // all scalars are strings: a plain null, ~ or empty value is NULL; the text "null" is written in quotes
                        values.Add(new TestValue(!v.Quoted && v.Value is "" or "null" or "~" or "Null" or "NULL" ? null : v.Value, v.Line));
                    }
                    rows.Add(new TestRow(values, row.Line));
                }
            return Diagnostics.Count > before ? null : (new TestTable(columns, rows, map.Line), map);
        }

        /// <summary>The first format wrote a block's rows as mappings of column to value: a list of them, or `rows:` of them under `expect`.</summary>
        private static bool IsFormatOne(YamlNode node) =>
            node is YamlSequence { Items.Count: > 0 } s && s.Items[0] is YamlMapping
            || node is YamlSequence { Items.Count: 0 }
            || node is YamlMapping m && m.Get("columns") == null && m.Get("rows") is YamlSequence { Items.Count: > 0 } r && r.Items[0] is YamlMapping;

        private void FormatOne(YamlNode node)
        {
            if (formatOneReported) return;
            formatOneReported = true;
            Add(DiagnosticCatalog.InvalidValue, node,
                $"`{File}` is a model test of format 1 (each row a mapping of column to value), which this version no longer reads; format {Version} writes each `given` table and `expect` as a table block.",
                "A table block: `columns: [order_id, amount]` once, then `rows:` with each row a list in that order, such as `- [1, 10.00]`; `ordered: true` stays in `expect`.",
                "Rewrite each `given` table and `expect` as `columns` and `rows`: `{order_id: 1, amount: 10.00}` becomes the row `[1, 10.00]` under `columns: [order_id, amount]`.");
        }
    }
}
