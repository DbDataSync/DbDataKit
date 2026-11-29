namespace DbDataKit.SampleData.Tests;

public sealed class SampleGeneratorTests
{
    private static TableShape Table(string type, bool nullable = false, params string[] key) => new("s.t", [new ColumnShape("c", type, nullable)], key);

    private static readonly TableShape Orders = new("sales.orders",
        [new ColumnShape("order_id", "BIGINT", false), new ColumnShape("status", "VARCHAR"), new ColumnShape("amount", "DECIMAL(10,2)"), new ColumnShape("placed", "DATE")], ["order_id"]);

    [Fact]
    public void The_same_seed_gives_the_same_rows_and_another_seed_gives_others()
    {
        var a = SampleGenerator.Rows(Orders, 40, 1).Select(r => string.Join("|", r)).ToList();
        Assert.Equal(a, SampleGenerator.Rows(Orders, 40, 1).Select(r => string.Join("|", r)));
        Assert.NotEqual(a, SampleGenerator.Rows(Orders, 40, 2).Select(r => string.Join("|", r)));
    }

    [Fact]
    public void A_key_is_unique_alone_and_as_a_combination()
    {
        Assert.Equal(200, SampleGenerator.Rows(Orders, 200, 3).Select(r => r[0]).Distinct().Count());

        var composite = new TableShape("s.lines", [new ColumnShape("order_id", "INTEGER", false), new ColumnShape("line", "INTEGER", false)], ["order_id", "line"]);
        var rows = SampleGenerator.Rows(composite, 100, 1);
        Assert.Equal(100, rows.Select(r => r[0] + "/" + r[1]).Distinct().Count());
        Assert.True(rows.Select(r => r[0]).Distinct().Count() < 100);         // the first key column repeats, so joins find matches
    }

    [Fact]
    public void Values_are_awkward_on_purpose_and_fit_the_declared_length()
    {
        var wide = SampleGenerator.Rows(Table("VARCHAR(50)", nullable: true), 400, 1).Select(r => r[0]).ToList();
        Assert.Contains("NULL", wide);
        Assert.Contains("'alpha'", wide); Assert.Contains("'ALPHA'", wide); Assert.Contains("'alpha '", wide);
        Assert.Contains("'O''Brien'", wide);
        Assert.All(SampleGenerator.Rows(Table("VARCHAR(3)"), 300, 1), r => Assert.True(r[0][1..^1].Replace("''", "'").Length <= 3, r[0]));   // the text inside the quotes
        Assert.DoesNotContain("NULL", SampleGenerator.Rows(Table("INTEGER"), 300, 1).Select(r => r[0]));
    }

    [Fact]
    public void A_type_with_no_values_names_the_table_the_column_and_the_type()
    {
        var ex = Assert.Throws<UnsupportedSampleTypeException>(() => SampleGenerator.Rows(new TableShape("s.t", [new ColumnShape("p", "GEOMETRY", false)], []), 5, 1));
        Assert.Equal(("s.t", "p", "GEOMETRY"), (ex.Table, ex.Column, ex.Type));
        Assert.Contains("column `p` of type GEOMETRY", ex.Message);
    }
}
