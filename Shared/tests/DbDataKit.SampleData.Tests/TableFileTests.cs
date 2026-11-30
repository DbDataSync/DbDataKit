using DbDataKit.Config.Yaml;
using DuckDB.NET.Data;

namespace DbDataKit.SampleData.Tests;

public sealed class TableFileTests
{
    private static readonly TableShape Country = new("ref.country",
        [new ColumnShape("code", "VARCHAR(2)", false), new ColumnShape("name", "VARCHAR"), new ColumnShape("population", "BIGINT")], ["code"]);

    private static DuckDBConnection Open()
    {
        var db = new DuckDBConnection("DataSource=:memory:");
        db.Open();
        return db;
    }

    private static List<string> Rows(DuckDBConnection db, string sql)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = sql;
        using var r = cmd.ExecuteReader();
        var rows = new List<string>();
        while (r.Read()) rows.Add(string.Join("|", Enumerable.Range(0, r.FieldCount).Select(i => r.IsDBNull(i) ? "NULL" : Convert.ToString(r.GetValue(i), System.Globalization.CultureInfo.InvariantCulture))));
        return rows;
    }

    private static List<string> Load(TableShape? model, string yaml, string name = "ref.country")
    {
        var file = TableFile.Parse(yaml, "seeds/ref/country.yaml");
        var shape = file.Shape(name, model);
        using var db = Open();
        TableQueryRunner.Create(db, shape);
        TableRows.InsertFixed(db, shape, file);
        var (schema, table) = (name.Split('.')[0], name.Split('.')[1]);
        return Rows(db, $"SELECT * FROM {schema}.{table} ORDER BY ALL");
    }

    [Fact]
    public void Rows_are_typed_by_the_model()
    {
        var rows = Load(Country, """
            columns: [code, name, population]
            rows:
              - [US, United States, 340000000]
              - [CA, Canada, "41000000"]
            """);
        Assert.Equal(["CA|Canada|41000000", "US|United States|340000000"], rows);
    }

    [Fact]
    public void The_same_block_comes_as_json()
    {
        var rows = Load(Country, """{"columns": ["code", "name"], "rows": [["US", "United States"], ["CA", null]]}""");
        Assert.Equal(["CA|NULL|NULL", "US|United States|NULL"], rows);
    }

    [Fact]
    public void A_table_with_no_model_takes_its_types_and_key_from_columns()
    {
        var file = TableFile.Parse("""
            columns:
              - {name: territory, type: string, key: true}
              - {name: share, type: "DECIMAL(5,2)", nullable: false}
              - {name: since, type: date}
            rows:
              - [Pacific, 0.25, 2024-01-31]
              - [Atlantic, 1, ~]
            """, "adhoc/territories.yaml");
        var shape = file.Shape("adhoc.territories", null);
        Assert.Equal(["territory VARCHAR", "share DECIMAL(5,2)", "since DATE"], shape.Columns.Select(c => $"{c.Name} {c.Type}"));
        Assert.Equal(["territory"], shape.Key);
        Assert.False(shape.Columns[1].Nullable);
        using var db = Open();
        TableQueryRunner.Create(db, shape);
        TableRows.InsertFixed(db, shape, file);
        Assert.Equal(["Atlantic|1.00|NULL", "Pacific|0.25|2024-01-31"], Rows(db, "SELECT territory, share, CAST(since AS VARCHAR) FROM adhoc.territories ORDER BY ALL"));
    }

    [Fact]
    public void A_column_with_no_type_needs_a_model()
    {
        var file = TableFile.Parse("columns: [{name: territory, type: string}, notes]\nrows: [[Pacific, x]]\n", "adhoc/t.yaml");
        var ex = Assert.Throws<SampleDataException>(() => file.Shape("adhoc.t", null));
        Assert.Contains("adhoc/t.yaml, line 1: `notes` has no type, and no model declares `adhoc.t`", ex.Message);
    }

    [Fact]
    public void Null_is_a_plain_null_tilde_or_empty_value_and_the_quoted_text_is_a_string()
    {
        var file = TableFile.Parse("""
            columns: [code, name, population]
            rows:
              - [AA, null, ~]
              - [BB, "null", NULL]
              - [CC, 'NULL', Null]
              -
                - DD
                -
                - 5
              - [EE, "", ""]
            """, "seeds/ref/country.yaml");
        Assert.Equal([null, "null", "NULL", null, ""], file.Rows!.Select(r => r.Values[1]));
        Assert.Equal([null, null, null, "5", ""], file.Rows!.Select(r => r.Values[2]));
        // a quoted empty value is the empty string, which a number column does not take
        var ex = Assert.Throws<SampleDataException>(() => Load(Country, "columns: [code, population]\nrows: [[EE, \"\"]]\n"));
        Assert.Contains("line 2: `` is not a value of `population` (BIGINT)", ex.Message);
        // the text "null" (lower case) against SQL NULL (printed NULL)
        Assert.Equal(["AA|null|NULL", "BB|NULL|NULL"], Load(Country, "columns: [code, name]\nrows: [[AA, \"null\"], [BB, null]]\n"));
    }

    [Fact]
    public void A_value_that_does_not_cast_fails_naming_its_line()
    {
        var ex = Assert.Throws<SampleDataException>(() => Load(Country, """
            columns: [code, name, population]
            rows:
              - [US, United States, 340000000]
              - [CA, Canada, many]
            """));
        Assert.Equal("seeds/ref/country.yaml, line 4: `many` is not a value of `population` (BIGINT).", ex.Message);
    }

    [Fact]
    public void A_null_in_a_not_null_column_and_a_key_given_twice_fail_naming_the_lines()
    {
        var ex = Assert.Throws<SampleDataException>(() => Load(Country, "columns: [code, name]\nrows:\n  - [US, a]\n  - [~, b]\n"));
        Assert.Equal("seeds/ref/country.yaml, line 4: `code` is NOT NULL and the row gives it no value.", ex.Message);
        ex = Assert.Throws<SampleDataException>(() => Load(Country, "columns: [code, name]\nrows:\n  - [US, a]\n  - [CA, b]\n  - [US, c]\n"));
        Assert.Equal("seeds/ref/country.yaml, lines 3 and 5: the two rows have the same key (code).", ex.Message);
        ex = Assert.Throws<SampleDataException>(() => Load(Country, "columns: [name]\nrows:\n  - [a]\n"));
        Assert.Contains("`columns` leaves out `code`, which is NOT NULL in `ref.country`", ex.Message);
    }

    [Fact]
    public void A_column_the_model_does_not_have_or_types_otherwise_is_refused()
    {
        var ex = Assert.Throws<SampleDataException>(() => Load(Country, "columns: [code, capital]\nrows: [[US, DC]]\n"));
        Assert.Contains("seeds/ref/country.yaml, line 1: `capital` is not a column of `ref.country`", ex.Message);
        ex = Assert.Throws<SampleDataException>(() => Load(Country, "columns: [code, {name: population, type: string}]\nrows: [[US, '1']]\n"));
        Assert.Contains("`population` is string here and BIGINT in the model of `ref.country`", ex.Message);
        Assert.Equal(["US|NULL|1"], Load(Country, "columns: [code, {name: population, type: bigint}]\nrows: [[US, 1]]\n"));
    }

    [Theory]
    [InlineData("columns: [a, b]\nrows:\n  - [1]\n", "line 3: The row has 1 value(s) and `columns` names 2")]
    [InlineData("columns: [a]\nrows:\n  - [[1, 2]]\n", "line 3: A value is a single value")]
    [InlineData("columns: [a]\nrows:\n  - {a: 1}\n", "line 3: A row is a list of values")]
    [InlineData("columns: [a, A]\nrows: []\n", "line 1: `A` is named twice in `columns`")]
    [InlineData("rows: [[1]]\n", "line 1: Required key `columns` is missing")]
    [InlineData("columns: [a]\n", "A table file has `rows`, `hints` or both")]
    [InlineData("columns: [a]\nrow: [[1]]\n", "Unknown key `row` in a table file. Did you mean `rows`?")]
    [InlineData("columns: [a]\nhints:\n  a: {values: [x, y], weights: [1]}\n", "line 3: `weights` has 1 number(s) and `values` has 2")]
    [InlineData("columns: [a]\nhints:\n  a: {per_parent: [1, 3]}\n", "`per_parent` goes with `references`")]
    [InlineData("columns: [a]\nhints:\n  b: {values: [x]}\n", "line 3: `b` has hints but is not in `columns`")]
    [InlineData("columns: [a]\nhints:\n  a: {values: [x], references: s.t}\n", "A column takes its values from `values` or from `references`, not both")]
    [InlineData("columns: [a]\nhints:\n  a: {pattern: x}\n", "Unknown key `pattern` in the hints of `a`")]
    [InlineData("columns: [a]\nrows: [[1]]\nrows: [[2]]\n", "line 3:")]
    public void A_damaged_file_is_refused_naming_the_file_and_the_line(string yaml, string expected)
    {
        var ex = Assert.Throws<SampleDataException>(() => TableFile.Parse(yaml, "samples/s/t.yaml"));
        Assert.StartsWith("samples/s/t.yaml", ex.Message);
        Assert.Contains(expected, ex.Message);
    }

    [Fact]
    public void An_editor_gets_every_problem_as_a_diagnostic()
    {
        var diags = new List<ConfigDiagnostic>();
        Assert.Null(TableFile.Read("columns: [a, b]\nrows:\n  - [1]\n  - [1, 2, 3]\n", "samples/s/t.yaml", diags));
        Assert.Equal([3, 4], diags.Select(d => d.Line));
    }

    [Fact]
    public void The_hints_are_read_with_their_values_and_weights()
    {
        var file = TableFile.Parse("""
            columns: [order_id, customer_id, status]
            rows:
              - [1, 10, shipped]
            hints:
              customer_id: {references: sales.customers, per_parent: [1, 20]}
              status: {values: [shipped, open, ~], weights: [80, 15, 5]}
            """, "samples/sales/orders.yaml");
        Assert.Equal(["customer_id", "status"], file.Hints!.Select(h => h.Column));
        Assert.Equal(("sales.customers", (1, 20)), (file.Hints![0].References, file.Hints![0].PerParent));
        Assert.Equal(["shipped", "open", null], file.Hints![1].Values!);
        Assert.Equal([80.0, 15, 5], file.Hints![1].Weights!);
        Assert.Equal(["sales.customers"], TableRows.Reads(file));
    }

    [Fact]
    public void A_damaged_file_is_answered_with_diagnostics_and_never_an_exception()
    {
        const string text = "columns: [order_id, {name: status, type: string}]\nrows:\n  - [1, shipped]\n  - [2, ~]\nhints:\n  status: {values: [a, b], weights: [1, 2]}\n  order_id: {references: s.t, per_parent: [1, 3]}\n";
        var rng = new Random(20261129);
        const string alphabet = "[]{},:-~'\" \n\tax1";
        for (var i = 0; i < 2000; i++)
        {
            var chars = text.ToCharArray().ToList();
            for (var m = rng.Next(1, 4); m > 0; m--)
            {
                var at = rng.Next(chars.Count);
                switch (rng.Next(3))
                {
                    case 0: chars.RemoveAt(at); break;
                    case 1: chars.Insert(at, alphabet[rng.Next(alphabet.Length)]); break;
                    default: chars[at] = alphabet[rng.Next(alphabet.Length)]; break;
                }
            }
            var diags = new List<ConfigDiagnostic>();
            var file = TableFile.Read(new string([.. chars]), "samples/s/t.yaml", diags);
            Assert.True(file != null || diags.HasErrors(), new string([.. chars]));
        }
    }
}
