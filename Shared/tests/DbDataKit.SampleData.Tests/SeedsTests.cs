using System.Globalization;

namespace DbDataKit.SampleData.Tests;

/// <summary>A project's <c>seeds/</c> folder read and run by <see cref="Seeds"/>: what a seed may hold, and the files it may read.</summary>
public sealed class SeedsTests
{
    internal static readonly TableShape Country = new("ref.country",
        [new ColumnShape("code", "VARCHAR", false), new ColumnShape("name", "VARCHAR"), new ColumnShape("population", "BIGINT"), new ColumnShape("joined", "DATE")], ["code"]);

    internal static readonly TableShape Unit = new("ref.unit", [new ColumnShape("code", "VARCHAR", false), new ColumnShape("label", "VARCHAR")], ["code"]);

    private static readonly TableShape Keyless = new("ref.note", [new ColumnShape("text", "VARCHAR")], []);

    private static readonly TableShape[] Model = [Country, Unit, Keyless];

    private static List<string> All(SeedData data, string table)
    {
        var t = data.Tables.Single(x => x.Name == table);
        return data.Batches(t, 1000).SelectMany(b => b)
            .Select(r => string.Join("|", r.Select(v => v == null ? "NULL" : v is DateOnly d ? d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : Convert.ToString(v, CultureInfo.InvariantCulture)))).ToList();
    }

    private static SampleDataException Refused(TempProject p) => Assert.Throws<SampleDataException>(() => Seeds.Run(Seeds.Load(p.Root), Model).Dispose());

    [Fact]
    public void A_seed_query_reads_a_data_file_in_seeds_files_and_a_table_file_holds_rows()
    {
        using var p = new TempProject()
            .Put("seeds/files/country.csv", "code,name,population,joined\nUS,United States,335,2000-01-01\nCA,Canada,38,2001-07-01\n")
            .Put("seeds/ref/country.sql", "SELECT code, name, population, joined FROM read_csv('seeds/files/country.csv')")
            .Put("seeds/ref/unit.yaml", "columns: [code, label]\nrows:\n  - [kg, kilogram]\n  - [m, metre]\n");
        var set = Seeds.Load(p.Root);
        Assert.Equal("seeds", set.Folder);
        using var data = Seeds.Run(set, Model);
        Assert.Equal(["ref.country", "ref.unit"], data.Tables.Select(t => t.Name).Order());
        Assert.Equal(["CA|Canada|38|2001-07-01", "US|United States|335|2000-01-01"], All(data, "ref.country"));
        Assert.Equal(["kg|kilogram", "m|metre"], All(data, "ref.unit"));
        Assert.Equal("seeds/ref/unit.yaml", data.Tables.Single(t => t.Name == "ref.unit").File);
        Assert.Equal(2, data.Tables.Single(t => t.Name == "ref.country").Rows);
    }

    [Theory]
    [InlineData("read_csv('samples/files/country.csv')")]
    [InlineData("read_csv('seeds/../secret.csv')")]
    [InlineData("read_csv('seeds/files/../../secret.csv')")]
    [InlineData("read_csv('{root}/secret.csv')")]
    [InlineData("read_text('/etc/hostname')")]
    public void A_seed_query_that_reads_a_file_outside_seeds_is_refused(string read)
    {
        using var p = new TempProject();
        p.Put("secret.csv", "code\nX\n")
            .Put("samples/files/country.csv", "code\nX\n")
            .Put("seeds/ref/unit.sql", $"SELECT 'x' AS code, 'y' AS label FROM {read.Replace("{root}", p.Root.Replace('\\', '/'))}");
        var ex = Refused(p);
        Assert.StartsWith("seeds/ref/unit.sql: ", ex.Message);
        Assert.Contains("Permission Error", ex.Message);
    }

    [Fact]
    public void A_file_over_10_MB_in_seeds_is_warned_about_and_the_seeds_still_run()
    {
        using var p = new TempProject().Put("seeds/ref/unit.sql", "SELECT 'kg' AS code, 'kilogram' AS label");
        var big = Path.Combine(p.Root, "seeds", "files", "big.csv");
        Directory.CreateDirectory(Path.GetDirectoryName(big)!);
        using (var f = File.Create(big)) f.SetLength(TableQueryLoader.LargeFileBytes + 1);
        var set = Seeds.Load(p.Root);
        Assert.StartsWith("seeds/files/big.csv is 10.0 MB, more than 10 MB.", Assert.Single(set.Warnings));
        using var data = Seeds.Run(set, Model);
        Assert.Equal(1, data.Tables.Single().Rows);
    }

    [Theory]
    [InlineData("seed")]
    [InlineData("scale")]
    [InlineData("SCALE")]
    public void A_seed_query_that_reads_seed_or_scale_is_refused_naming_the_file(string variable)
    {
        using var p = new TempProject()
            .Put("seeds/ref/unit.sql", $"SELECT 'kg' || getvariable( '{variable}' ) AS code, 'kilogram' AS label");
        Assert.Equal($"seeds/ref/unit.sql reads the variable `{variable.ToLowerInvariant()}`; a seed's rows are the same on every deploy, so a query in seeds/ reads neither `seed` nor `scale`. Generated rows belong in samples/.",
            Refused(p).Message);
    }

    [Fact]
    public void Seeds_macros_that_read_seed_are_refused_and_a_comment_is_not_a_read()
    {
        using var p = new TempProject()
            .Put("seeds/macros.sql", "CREATE OR REPLACE MACRO rnd(i) AS hash(i, getvariable('seed'));")
            .Put("seeds/ref/unit.sql", "-- not getvariable('seed')\nSELECT 'kg' AS code, 'kilogram' AS label");
        Assert.StartsWith("seeds/macros.sql reads the variable `seed`;", Refused(p).Message);

        using var q = new TempProject()
            .Put("seeds/macros.sql", "CREATE OR REPLACE MACRO up(s) AS upper(s);")
            .Put("seeds/ref/unit.sql", "/* getvariable('scale') */ SELECT up('kg') AS code, 'kilogram' AS label");
        using var data = Seeds.Run(Seeds.Load(q.Root), Model);
        Assert.Equal(["KG|kilogram"], All(data, "ref.unit"));
    }

    [Fact]
    public void A_seed_table_file_with_hints_is_refused_naming_the_file_and_the_line()
    {
        using var p = new TempProject()
            .Put("seeds/ref/unit.yaml", "columns: [code, label]\nrows:\n  - [kg, kilogram]\nhints:\n  label: {values: [a, b]}\n");
        Assert.Equal("seeds/ref/unit.yaml, line 4: a seed holds its rows only, so `hints:` is not read in seeds/; write every row under `rows:`, or move generated rows to samples/.",
            Refused(p).Message);
    }

    [Fact]
    public void A_seed_with_no_table_in_the_model_is_refused_naming_the_file()
    {
        using var p = new TempProject().Put("seeds/ref/currency.sql", "SELECT 'EUR' AS code");
        Assert.Equal("seeds/ref/currency.sql is a seed for `ref.currency`, which is not a table of the project's model; a seed supplies the rows of a table the model declares, so declare the table or remove the file.",
            Refused(p).Message);

        using var q = new TempProject().Put("seeds/ref/currency.yaml", "columns: [code]\nrows: [[EUR]]\n");
        Assert.StartsWith("seeds/ref/currency.yaml is a seed for `ref.currency`, which is not a table of the project's model;", Refused(q).Message);
    }

    [Fact]
    public void A_seed_for_a_table_with_no_key_is_refused()
    {
        using var p = new TempProject().Put("seeds/ref/note.sql", "SELECT 'hello' AS text");
        Assert.StartsWith("seeds/ref/note.sql is a seed for `ref.note`, which has no key in the model;", Refused(p).Message);
    }

    [Fact]
    public void A_seed_query_whose_columns_differ_from_the_model_is_refused()
    {
        using var p = new TempProject().Put("seeds/ref/unit.sql", "SELECT 'kg' AS code, 'kilogram' AS title");
        Assert.Equal("seeds/ref/unit.sql returns no column label and the undeclared column title; a query in seeds/ returns exactly the columns of its table.", Refused(p).Message);
    }

    [Fact]
    public void A_seed_with_a_repeated_or_missing_key_is_refused()
    {
        using var p = new TempProject().Put("seeds/ref/unit.sql", "SELECT * FROM (VALUES ('kg', 'kilogram'), ('kg', 'kilo'), ('m', 'metre')) AS t(code, label)");
        Assert.Equal("seeds/ref/unit.sql returns 2 rows with the key code = kg of `ref.unit`; a seed has one row per key.", Refused(p).Message);

        // the model's key is NOT NULL here, so DuckDB refuses the row first; a key column the model leaves nullable is checked by the loader
        var nullableKey = new TableShape("ref.unit", [new ColumnShape("code", "VARCHAR"), new ColumnShape("label", "VARCHAR")], ["code"]);
        using var q = new TempProject().Put("seeds/ref/unit.sql", "SELECT * FROM (VALUES ('kg', 'kilogram'), (NULL, 'none')) AS t(code, label)");
        var ex = Assert.Throws<SampleDataException>(() => Seeds.Run(Seeds.Load(q.Root), [nullableKey]).Dispose());
        Assert.Equal("seeds/ref/unit.sql returns 1 row(s) with no value for the key column `code` of `ref.unit`; every row of a seed has a key.", ex.Message);
    }

    [Fact]
    public void A_seed_table_has_a_query_or_a_table_file_never_both()
    {
        using var p = new TempProject()
            .Put("seeds/ref/unit.sql", "SELECT 'kg' AS code, 'kilogram' AS label")
            .Put("seeds/ref/unit.yaml", "columns: [code, label]\nrows: [[m, metre]]\n");
        Assert.StartsWith("`ref.unit` has a query, seeds/ref/unit.sql, and a table file, seeds/ref/unit.yaml;", Refused(p).Message);
    }
}
