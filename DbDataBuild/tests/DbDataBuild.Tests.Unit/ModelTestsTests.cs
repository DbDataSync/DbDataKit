using System.Text.Json.Nodes;
using DbDataBuild.Cli;
using DbDataKit.Build.Core;
using DbDataKit.Build.Models;
using static DbDataBuild.Tests.Unit.TestSupport;
using DbDataKit.Build.Commands;

namespace DbDataBuild.Tests.Unit;

/// <summary>`test` for models: `tests/models/*.yml`, given rows and what the query must return, each a table block (DESIGN.md 9.8).</summary>
public class ModelTestsTests
{
    private const string Orders = "name: staging.orders\nkind: mapped\ngrain: [order_id]\ncolumns:\n  - {name: order_id, type: BIGINT, nullable: false}\n  - {name: amount, type: \"DECIMAL(14, 2)\"}\n  - {name: note, type: VARCHAR}\n";
    private const string Fct = "name: marts.fct_orders\nkind: view\ncolumns:\n  - {name: order_id, type: BIGINT, nullable: false}\n  - {name: amount, type: \"DECIMAL(14, 2)\"}\n  - {name: note2, type: VARCHAR}\n";
    private const string FctSql = "SELECT o.order_id, o.amount, o.note || '!' AS note2 FROM staging.orders o WHERE o.order_id > 0\n";

    private static string Project(params (string Path, string Text)[] tests)
    {
        var dir = NewProjectDir();
        Directory.CreateDirectory(Path.Combine(dir, "models/staging"));
        TestFiles.WriteAllText(Path.Combine(dir, "dbdatabuild.yml"), "defaults: {connections: [sqlserver]}\nstring_semantics:\n  case: sensitive\n  trailing_space: ignored\n  collations:\n    default: { duckdb: NFC, sqlserver: Latin1_General_100_CS_AS }\n");
        TestFiles.WriteAllText(Path.Combine(dir, "models/staging/orders.yml"), Orders);
        TestFiles.WriteAllText(Path.Combine(dir, "models/marts/fct_orders.yml"), Fct);
        TestFiles.WriteAllText(Path.Combine(dir, "models/marts/fct_orders.sql"), FctSql);
        foreach (var (path, text) in tests)
        {
            var full = Path.Combine(dir, "tests/models", path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            TestFiles.WriteAllText(full, text);
        }
        return dir;
    }

    private static (int Exit, JsonNode Doc, string Err) Test(string dir, params string[] args)
    {
        var o = new StringWriter(); var e = new StringWriter();
        var exit = CliApp.Run(["project", "tests", "run", "--project", dir, .. args, "--format", "json"], o, e, environment: _ => null);
        var doc = JsonNode.Parse(o.ToString())!;
        var result = SchemaConformanceTests.LoadSchema("output").Evaluate(System.Text.Json.JsonSerializer.SerializeToNode(doc), new Json.Schema.EvaluationOptions { OutputFormat = Json.Schema.OutputFormat.List });
        Assert.True(result.IsValid, string.Join("\n", result.Details.Where(x => x.Errors != null).SelectMany(x => x.Errors!.Select(kv => $"{x.InstanceLocation}: {kv.Key} {kv.Value}"))) + "\n" + o);
        return (exit, doc, e.ToString());
    }

    private static JsonNode One(JsonNode doc, string name) => doc["data"]!["tests"]!.AsArray().Single(t => (string?)t!["name"] == name)!;
    private static string Status(JsonNode doc, string name) => (string)One(doc, name)["status"]!;

    // ---- the file format ----

    private static ModelTestFile? Load(string text, List<Diagnostic> diags) => ModelTestLoader.Load(text, "tests/models/marts/fct_orders.yml", diags);

    [Fact]
    public void A_test_file_reads_cases_given_blocks_expect_and_nulls()
    {
        var diags = new List<Diagnostic>();
        var t = Load("# Some prose about it.\n# description: Orders keep their amounts\n# severity: warning\n# tags: critical, orders\nmodel: marts.fct_orders\ncases:\n" +
                     "  - name: one\n    given:\n      staging.orders:\n        columns: [order_id, amount, note]\n        rows:\n          - [1, 10.00, \"null\"]\n          - [2, null, ~]\n          - - 3\n            - NULL\n            -\n" +
                     "    expect:\n      columns: [order_id]\n      ordered: true\n      rows:\n        - [1]\n" +
                     "  - name: two\n    expect: {columns: [order_id], rows: [[1]]}\n    assert: SELECT 1 WHERE false\n  - name: three\n    expect: {columns: [order_id], rows: []}\n", diags)!;
        Assert.Empty(diags);
        Assert.Equal(("marts.fct_orders", "marts.fct_orders", "warning", "Orders keep their amounts"), (t.Name, t.Model, t.Severity, t.Description));
        Assert.Equal(["critical", "orders"], t.Tags);
        Assert.Equal(["one", "two", "three"], t.Cases.Select(c => c.Name));
        var block = t.Cases[0].Given.Single().Rows;
        Assert.Equal(["order_id", "amount", "note"], block.Columns.Select(c => c.Name));
        var rows = block.Rows;
        Assert.Equal(new string?[] { "null", null, null }, new string?[] { rows[0].Values[2].Text, rows[1].Values[2].Text, rows[2].Values[2].Text });   // quoted "null" is text; plain null, ~ and nothing are NULL
        Assert.Equal("10.00", rows[0].Values[1].Text);
        Assert.Null(rows[1].Values[1].Text);
        Assert.Equal(13, rows[1].Line);
        Assert.True(t.Cases[0].Ordered);
        Assert.Single(t.Cases[1].Expect!.Rows);
        Assert.False(t.Cases[1].Ordered);
        Assert.Equal("SELECT 1 WHERE false", t.Cases[1].Assert);
        Assert.Empty(t.Cases[2].Expect!.Rows);
        Assert.Null(Load("cases:\n  - {name: a, assert: SELECT 1}\n", diags = [])!.Description);
    }

    [Theory]
    [InlineData("cases:\n  - {name: a, assert: SELECT 1}\nsurprise: 1\n", "DDB-104")]
    [InlineData("model: x\n", "DDB-105")]
    [InlineData("cases: []\n", "DDB-106")]
    [InlineData("cases:\n  - {assert: SELECT 1}\n", "DDB-105")]
    [InlineData("cases:\n  - {name: a}\n", "DDB-105")]
    [InlineData("cases:\n  - {name: a, assert: SELECT 1, extra: 1}\n", "DDB-104")]
    [InlineData("cases:\n  - {name: a, assert: SELECT 1}\n  - {name: a, assert: SELECT 1}\n", "DDB-102")]
    [InlineData("cases:\n  - name: a\n    expect: {columns: [a], rows: [], ordered: maybe}\n", "DDB-106")]
    [InlineData("cases:\n  - name: a\n    expect: {columns: [a], ordered: true}\n", "DDB-105")]
    [InlineData("cases:\n  - name: a\n    expect: {rows: [[1]]}\n", "DDB-105")]
    [InlineData("cases:\n  - name: a\n    expect: {columns: [], rows: []}\n", "DDB-106")]
    [InlineData("cases:\n  - name: a\n    expect: {columns: [a, A], rows: []}\n", "DDB-102")]
    [InlineData("cases:\n  - name: a\n    expect: {columns: [a, b], rows: [[1]]}\n", "DDB-106")]
    [InlineData("cases:\n  - name: a\n    expect: {columns: [a], rows: [[[1]]]}\n", "DDB-106")]
    [InlineData("cases:\n  - name: a\n    expect: {columns: [a], rows: [[1]], hints: {}}\n", "DDB-104")]
    [InlineData("cases:\n  - name: a\n    given: {staging.orders: {columns: [a], rows: [], ordered: true}}\n    assert: SELECT 1\n", "DDB-104")]
    [InlineData("cases:\n  - name: a\n    given: {staging.orders: nope}\n    assert: SELECT 1\n", "DDB-106")]
    [InlineData("# severity: loud\ncases:\n  - {name: a, assert: SELECT 1}\n", "DDB-106")]
    public void A_damaged_file_is_a_diagnostic_with_a_position(string text, string code)
    {
        var diags = new List<Diagnostic>();
        Assert.Null(Load(text, diags));
        Assert.Contains(code, diags.Select(d => d.Code));
        Assert.All(diags, d => Assert.True(d.Location.Line >= 1));
    }

    [Theory]
    [InlineData("cases:\n  - name: a\n    given:\n      staging.orders:\n        - {order_id: 1}\n    expect:\n      - {order_id: 1}\n", 5)]
    [InlineData("cases:\n  - name: a\n    expect:\n      ordered: true\n      rows:\n        - {order_id: 1}\n", 4)]
    [InlineData("cases:\n  - name: a\n    expect: []\n", 3)]
    public void A_file_of_the_first_format_fails_naming_the_file_once(string text, int line)
    {
        var diags = new List<Diagnostic>();
        Assert.Null(Load(text, diags));
        var d = Assert.Single(diags);
        Assert.Equal(("DDB-106", "tests/models/marts/fct_orders.yml", line), (d.Code, d.Location.File, d.Location.Line));
        Assert.Contains("`tests/models/marts/fct_orders.yml` is a model test of format 1", d.Found);
        Assert.Contains($"format {ModelTestLoader.Version}", d.Found);
    }

    [Fact]
    public void A_file_of_the_first_format_fails_the_run_naming_the_file()
    {
        var dir = Project(("marts/fct_orders.yml", "cases:\n  - name: old\n    given:\n      staging.orders:\n        - {order_id: 1, amount: 1, note: a}\n    expect:\n      - {order_id: 1, amount: 1, note2: \"a!\"}\n"));
        var (exit, doc, _) = Test(dir);
        Assert.Equal(1, exit);
        var test = One(doc, "marts.fct_orders");
        Assert.Equal("error", (string)test["status"]!);
        var d = doc["diagnostics"]!.AsArray().Single()!;
        Assert.Equal(("DDB-106", "tests/models/marts/fct_orders.yml"), ((string)d["code"]!, (string)d["location"]!["file"]!));
        Assert.Contains("`tests/models/marts/fct_orders.yml` is a model test of format 1", (string)d["found"]!);
    }

    // ---- running ----

    private const string OrdersColumns = "        columns: [order_id, amount, note]\n        rows:\n";
    private const string FctColumns = "      columns: [order_id, amount, note2]\n";

    private const string Cases =
        "cases:\n" +
        "  - name: passes rows through\n    given:\n      staging.orders:\n" + OrdersColumns + "          - [1, 10, hi]\n          - [2, null, null]\n          - [0, 5, filtered]\n" +
        "    expect:\n" + FctColumns + "      rows:\n        - [1, 10.00, \"hi!\"]\n        - [2, null, null]\n" +
        "  - name: wrong amount\n    given:\n      staging.orders:\n" + OrdersColumns + "          - [1, 10, hi]\n    expect:\n" + FctColumns + "      rows:\n        - [1, 11, \"hi!\"]\n" +
        "  - name: duplicates count\n    given:\n      staging.orders:\n" + OrdersColumns + "          - [1, 1, a]\n          - [1, 1, a]\n    expect:\n" + FctColumns + "      rows:\n        - [1, 1, \"a!\"]\n" +
        "  - name: empty in, empty out\n    expect: {columns: [order_id], rows: []}\n" +
        "  - name: wrong order\n    given:\n      staging.orders:\n" + OrdersColumns + "          - [1, 1, a]\n          - [2, 2, b]\n    expect:\n      ordered: true\n" + FctColumns + "      rows:\n        - [2, 2, \"b!\"]\n        - [1, 1, \"a!\"]\n" +
        "  - name: assert\n    given:\n      staging.orders:\n" + OrdersColumns + "          - [3, -1, a]\n    assert: SELECT * FROM result WHERE amount < 0\n";

    [Fact]
    public void Cases_pass_and_fail_on_rows_amounts_duplicates_order_and_assertions()
    {
        var dir = Project(("marts/fct_orders.yml", "# tags: critical\n" + Cases));
        var (exit, doc, _) = Test(dir);
        Assert.Equal(1, exit);
        Assert.Equal(("pass", "fail", "fail", "pass", "fail", "fail"),
            (Status(doc, "marts.fct_orders::passes rows through"), Status(doc, "marts.fct_orders::wrong amount"), Status(doc, "marts.fct_orders::duplicates count"),
             Status(doc, "marts.fct_orders::empty in, empty out"), Status(doc, "marts.fct_orders::wrong order"), Status(doc, "marts.fct_orders::assert")));

        var wrong = One(doc, "marts.fct_orders::wrong amount");
        Assert.Equal(("model", "marts.fct_orders", "wrong amount", 2), ((string)wrong["kind"]!, (string)wrong["model"]!, (string)wrong["case"]!, (int)wrong["violations"]!));
        Assert.Equal(["_diff", "order_id", "amount", "note2"], wrong["columns"]!.AsArray().Select(c => (string)c!));
        Assert.Equal(["missing|11", "unexpected|10"], wrong["rows"]!.AsArray().Select(r => $"{(string)r!["_diff"]!}|{(decimal)r["amount"]!:0}").Order(StringComparer.Ordinal));
        Assert.Equal(["critical"], wrong["tags"]!.AsArray().Select(t => (string)t!));

        var dup = One(doc, "marts.fct_orders::duplicates count");
        Assert.Equal("unexpected", (string?)dup["rows"]![0]!["_diff"]);                                         // a duplicate is a row too (EXCEPT ALL)
        var order = One(doc, "marts.fct_orders::wrong order");
        Assert.Equal(["position", "expected_order_id", "expected_amount", "expected_note2", "returned_order_id", "returned_amount", "returned_note2"], order["columns"]!.AsArray().Select(c => (string)c!));
        var asserted = One(doc, "marts.fct_orders::assert");
        Assert.Equal((1, -1m), ((int)asserted["violations"]!, (decimal)asserted["rows"]![0]!["amount"]!));
        Assert.Equal(["DDB-601", "DDB-601", "DDB-601", "DDB-601"], doc["diagnostics"]!.AsArray().Select(d => (string)d!["code"]!));
        Assert.Equal((6, 2, 4, 0, 0), ((int)doc["data"]!["counts"]!["total"]!, (int)doc["data"]!["counts"]!["passed"]!, (int)doc["data"]!["counts"]!["failed"]!, (int)doc["data"]!["counts"]!["warned"]!, (int)doc["data"]!["counts"]!["errored"]!));
    }

    [Fact]
    public void Values_are_cast_to_the_declared_types_so_ten_is_ten_point_zero_zero_and_null_is_not_the_text_null()
    {
        var dir = Project(("marts/fct_orders.yml",
            "cases:\n  - name: types\n    given:\n      staging.orders:\n" + OrdersColumns + "          - [\"1\", \"10.5\", \"null\"]\n    expect:\n" + FctColumns + "      rows: [[1, 10.50, \"null!\"]]\n" +
            "  - name: null is not text\n    given:\n      staging.orders:\n" + OrdersColumns + "          - [1, 1, null]\n    expect:\n" + FctColumns + "      rows: [[1, 1, \"null!\"]]\n"));
        var (exit, doc, _) = Test(dir);
        Assert.Equal(1, exit);
        Assert.Equal(("pass", "fail"), (Status(doc, "marts.fct_orders::types"), Status(doc, "marts.fct_orders::null is not text")));   // NULL || '!' is NULL, so the text "null!" is wrong
    }

    [Fact]
    public void A_case_that_cannot_run_says_why_and_is_an_error_whatever_its_severity()
    {
        var dir = Project(("marts/fct_orders.yml",
            "# severity: warning\ncases:\n" +
            "  - name: unread table\n    given:\n      staging.customers: {columns: [id], rows: [[1]]}\n    expect: {columns: [order_id], rows: []}\n" +
            "  - name: unknown column\n    given:\n      staging.orders: {columns: [order_id, colour], rows: [[1, red]]}\n    expect: {columns: [order_id], rows: []}\n" +
            "  - name: missing not null\n    given:\n      staging.orders: {columns: [amount], rows: [[1]]}\n    expect: {columns: [order_id], rows: []}\n" +
            "  - name: null in not null\n    given:\n      staging.orders: {columns: [order_id, amount], rows: [[null, 1]]}\n    expect: {columns: [order_id], rows: []}\n" +
            "  - name: bad value\n    given:\n      staging.orders:\n        columns: [order_id, amount, note]\n        rows:\n          - [one, 1, a]\n    expect: {columns: [order_id], rows: []}\n" +
            "  - name: bad expected value\n    expect: {columns: [order_id], rows: [[two]]}\n" +
            "  - name: unknown expected column\n    expect: {columns: [order_id, nope], rows: [[1, 2]]}\n" +
            "  - name: assert is not a select\n    assert: DROP TABLE result\n" +
            "  - name: assert cannot run\n    assert: SELECT nope FROM result\n" +
            "  - name: fine\n    expect: {columns: [order_id], rows: []}\n"));
        var (exit, doc, err) = Test(dir);
        Assert.Equal(1, exit);
        string Msg(string c) => (string)One(doc, "marts.fct_orders::" + c)["error"]!;
        Assert.Contains("does not read", Msg("unread table"));
        Assert.Equal("`given` of staging.orders, line 9: `colour` is not a column of `staging.orders` (its columns: order_id, amount, note).", Msg("unknown column"));
        Assert.Equal("`given` of staging.orders: `columns` leaves out `order_id`, which is NOT NULL in `staging.orders`; add it to `columns` and give it a value in every row.", Msg("missing not null"));
        Assert.Equal("`given` of staging.orders, line 17: `order_id` is NOT NULL and the row gives it no value.", Msg("null in not null"));
        Assert.Equal("`given` of staging.orders, line 24: `one` is not a value of `order_id` (BIGINT).", Msg("bad value"));
        Assert.Equal("`expect`, line 27: `two` is not a value of `order_id` (BIGINT).", Msg("bad expected value"));
        Assert.Contains("`nope` is not a column of `marts.fct_orders`", Msg("unknown expected column"));
        string[] errors = ["unread table", "unknown column", "missing not null", "null in not null", "bad value", "bad expected value", "unknown expected column", "assert is not a select", "assert cannot run"];
        Assert.All(errors, c => Assert.Equal("error", Status(doc, "marts.fct_orders::" + c)));
        Assert.Equal("pass", Status(doc, "marts.fct_orders::fine"));
        var codes = doc["diagnostics"]!.AsArray().Select(d => (string)d!["code"]!).Order().ToArray();
        Assert.Equal(["DDB-602", "DDB-602", "DDB-602", "DDB-602", "DDB-602", "DDB-602", "DDB-602", "DDB-602", "DDB-603"], codes);
        Assert.Contains("tests/models/marts/fct_orders.yml:", err.Length == 0 ? "tests/models/marts/fct_orders.yml:" : err);
    }

    [Theory]
    [MemberData(nameof(SampleTests.OutsideReads), MemberType = typeof(SampleTests))]
    public void A_model_that_reads_outside_the_test_database_fails_its_test_with_duckdbs_refusal(string sql, string refusal)
    {
        var dir = Project(("marts/fct_orders.yml", "cases:\n  - name: reads\n    expect: {columns: [order_id], rows: []}\n"));
        TestFiles.WriteAllText(Path.Combine(dir, "models/marts/fct_orders.sql"), sql + "\n");
        var (exit, doc, _) = Test(dir);
        Assert.Equal(1, exit);
        Assert.Equal("error", Status(doc, "marts.fct_orders::reads"));
        Assert.StartsWith(refusal, (string)One(doc, "marts.fct_orders::reads")["error"]!);
    }

    [Fact]
    public void A_warning_test_only_reports_and_a_test_for_a_missing_model_is_an_error()
    {
        var dir = Project(
            ("marts/fct_orders.yml", "# severity: warning\ncases:\n  - name: wrong\n    given:\n      staging.orders: {columns: [order_id, amount, note], rows: [[1, 1, a]]}\n    expect: {columns: [order_id], rows: []}\n"),
            ("ghost.yml", "cases:\n  - {name: a, assert: SELECT 1 WHERE false}\n"));
        var (exit, doc, _) = Test(dir);
        Assert.Equal(1, exit);                                                                                // the ghost test is an error
        Assert.Equal(("warn", "error"), (Status(doc, "marts.fct_orders::wrong"), Status(doc, "ghost")));
        Assert.Equal(0, Test(dir, "marts.fct_orders").Exit);                                                  // by itself a warning does not fail the run
        Assert.Equal(1, Test(dir, "marts.fct_orders", "--strict").Exit);
        var w = Test(dir, "marts.fct_orders").Doc["diagnostics"]!.AsArray().Single()!;
        Assert.Equal(("DDB-601", "warning"), ((string)w["code"]!, (string)w["severity"]!));
        Assert.Contains("is not a model of this project", (string)One(doc, "ghost")["error"]!);
    }

    [Fact]
    public void Tests_are_chosen_by_name_kind_and_tag_across_both_kinds_and_nothing_is_written()
    {
        var dir = Project(("marts/fct_orders.yml", "# tags: orders\ncases:\n  - {name: a, expect: {columns: [order_id], rows: []}}\n"));
        Directory.CreateDirectory(Path.Combine(dir, "tests/metadata"));
        TestFiles.WriteAllText(Path.Combine(dir, "tests/metadata/rule.sql"), "-- tags: naming\nSELECT 1 WHERE false\n");
        var before = Snapshot(dir);
        string[] Names(JsonNode d) => d["data"]!["tests"]!.AsArray().Select(t => (string)t!["name"]!).ToArray();
        Assert.Equal(["marts.fct_orders::a", "rule"], Names(Test(dir).Doc));
        Assert.Equal(["rule"], Names(Test(dir, "--kind", "metadata").Doc));
        Assert.Equal(["marts.fct_orders::a"], Names(Test(dir, "--kind", "model").Doc));
        Assert.Equal(["marts.fct_orders::a"], Names(Test(dir, "--tag", "orders").Doc));
        Assert.Equal(["marts.fct_orders::a"], Names(Test(dir, "tests/models/marts/fct_orders.yml").Doc));
        Assert.Equal(["marts.fct_orders::a"], Names(Test(dir, "marts.fct_orders").Doc));
        Assert.Equal(CliApp.ExitUsage, CliApp.Run(["project", "tests", "run", "--project", dir, "--kind", "data"], new StringWriter(), new StringWriter(), environment: _ => null));
        Assert.Equal(before, Snapshot(dir));
    }

    [Fact]
    public void A_model_that_reads_another_model_is_given_that_models_rows()
    {
        var dir = Project(("marts/v_big.yml", "cases:\n  - name: big only\n    given:\n      marts.fct_orders:\n        columns: [order_id, amount, note2]\n        rows:\n          - [1, 5, a]\n          - [2, 500, b]\n    expect:\n      columns: [order_id]\n      rows:\n        - [2]\n"));
        TestFiles.WriteAllText(Path.Combine(dir, "models/marts/v_big.yml"), "name: marts.v_big\nkind: view\ncolumns:\n  - {name: order_id, type: BIGINT, nullable: false}\n");
        TestFiles.WriteAllText(Path.Combine(dir, "models/marts/v_big.sql"), "SELECT f.order_id FROM marts.fct_orders f WHERE f.amount > 100\n");
        var (exit, doc, _) = Test(dir);
        Assert.Equal((0, "pass"), (exit, Status(doc, "marts.v_big::big only")));
    }
}
