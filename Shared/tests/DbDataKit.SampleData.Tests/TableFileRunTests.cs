using DuckDB.NET.Data;

namespace DbDataKit.SampleData.Tests;

/// <summary>Table files and data files in a project's <c>samples/</c> folder, run by <see cref="TableQueryRunner"/>.</summary>
public sealed class TableFileRunTests
{
    private const string Macros = "SET VARIABLE scale = coalesce(getvariable('scale'), 10);\n";

    private static readonly TableShape Customers = new("sales.customers",
        [new ColumnShape("customer_id", "INTEGER", false), new ColumnShape("name", "VARCHAR")], ["customer_id"]);

    private static readonly TableShape Orders = new("sales.orders",
        [new ColumnShape("order_id", "BIGINT", false), new ColumnShape("customer_id", "INTEGER", false), new ColumnShape("status", "VARCHAR")], ["order_id"]);

    private static readonly TableShape Products = new("sales.products",
        [new ColumnShape("sku", "VARCHAR", false), new ColumnShape("price", "DECIMAL(10,2)")], ["sku"]);

    private static List<string> Rows(DuckDBConnection db, string sql)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = sql;
        using var r = cmd.ExecuteReader();
        var rows = new List<string>();
        while (r.Read()) rows.Add(string.Join("|", Enumerable.Range(0, r.FieldCount).Select(i => r.IsDBNull(i) ? "NULL" : Convert.ToString(r.GetValue(i), System.Globalization.CultureInfo.InvariantCulture))));
        return rows;
    }

    /// <summary>Runs the project's samples into an in-memory database under the run's own settings, as <see cref="TableQueryData.Run"/> does.</summary>
    private static (TableQueryData Data, IReadOnlyList<LoadedTable> Tables) Run(TempProject p, int seed = 1, int? scale = null, params TableShape[] shapes)
    {
        var data = TableQueryData.Run(shapes.Length > 0 ? shapes : [Customers, Orders], TableQueryLoader.Load(p.Root), seed, scale);
        return (data, data.Tables);
    }

    private static List<string> All(TableQueryData data, string table, params string[] columns) =>
        data.Batches(table, columns, 1000).SelectMany(b => b).Select(r => string.Join("|", r.Select(v => v == null ? "NULL" : Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture)))).ToList();

    [Fact]
    public void The_loader_reads_table_files_beside_queries_and_leaves_the_data_files_alone()
    {
        using var p = new TempProject()
            .Put("samples/macros.sql", Macros)
            .Put("samples/sales/customers.yaml", "columns: [customer_id, name]\nrows: [[1, Ana]]\n")
            .Put("samples/sales/orders.sql", "SELECT 1 AS order_id, 1 AS customer_id, 'open' AS status")
            .Put("samples/files/orders.sql", "-- a data file, not a query")
            .Put("samples/files/extra.yaml", "not: a table file");
        var set = TableQueryLoader.Load(p.Root);
        Assert.Equal(["sales.orders"], set.Queries.Select(q => q.Name));
        Assert.Equal(["sales.customers"], set.Tables.Select(t => t.Name));
        Assert.Equal("samples/sales/customers.yaml", set.FindTable("SALES.customers")!.File);
        Assert.True(set.Fills("sales.customers") && set.Fills("sales.orders") && !set.Fills("sales.products"));
        Assert.Equal(Path.GetFullPath(p.Root), set.Root);
        Assert.Empty(set.Warnings);
    }

    [Fact]
    public void Fixed_rows_load_and_a_query_reads_them()
    {
        using var p = new TempProject()
            .Put("samples/macros.sql", Macros)
            .Put("samples/sales/customers.yaml", "columns: [customer_id, name]\nrows:\n  - [1, Ana]\n  - [2, ~]\n")
            .Put("samples/sales/orders.sql", "SELECT customer_id * 10 AS order_id, customer_id, 'open' AS status FROM sales.customers");
        var (data, tables) = Run(p);
        using var _ = data;
        Assert.Equal(["sales.customers|samples/sales/customers.yaml|2", "sales.orders|samples/sales/orders.sql|2"], tables.Select(t => $"{t.Name}|{t.File}|{t.Rows}"));
        Assert.Equal(["1|Ana", "2|NULL"], All(data, "sales.customers", "customer_id", "name"));
        Assert.Equal(["10|1|open", "20|2|open"], All(data, "sales.orders", "order_id", "customer_id", "status"));
    }

    [Fact]
    public void A_table_with_both_a_query_and_a_table_file_is_refused_naming_the_two_files()
    {
        using var p = new TempProject()
            .Put("samples/sales/customers.sql", "SELECT 1 AS customer_id, 'Ana' AS name")
            .Put("samples/sales/customers.yaml", "columns: [customer_id, name]\nrows: [[1, Ana]]\n");
        var ex = Assert.Throws<SampleDataException>(() => Run(p));
        Assert.Equal("`sales.customers` has a query, samples/sales/customers.sql, and a table file, samples/sales/customers.yaml; a table has a query or rows, never both. Remove one of the two files.", ex.Message);
    }

    [Fact]
    public void A_table_file_for_a_table_the_project_does_not_declare_is_refused()
    {
        using var p = new TempProject().Put("samples/sales/returns.yaml", "columns: [id]\nrows: [[1]]\n");
        var ex = Assert.Throws<SampleDataException>(() => Run(p));
        Assert.Equal("samples/sales/returns.yaml holds the rows of `sales.returns`, which is not a table the project declares.", ex.Message);
    }

    [Fact]
    public void A_damaged_table_file_fails_the_run_naming_the_file_and_the_line()
    {
        using var p = new TempProject().Put("samples/sales/customers.yaml", "columns: [customer_id, name]\nrows:\n  - [x, Ana]\n");
        var ex = Assert.Throws<SampleDataException>(() => Run(p));
        Assert.Equal("samples/sales/customers.yaml, line 3: `x` is not a value of `customer_id` (INTEGER).", ex.Message);
    }

    [Fact]
    public void Fixed_rows_are_topped_up_by_the_generator_at_the_runs_scale_keeping_keys_unique()
    {
        using var p = new TempProject()
            .Put("samples/macros.sql", Macros)
            .Put("samples/sales/customers.yaml", """
                columns: [customer_id, name]
                rows:
                  - [1, "Zoë O'Brien"]
                  - [3, edge case]
                hints: {}
                """);
        var (data, tables) = Run(p, seed: 7, scale: 25, Customers);
        using var _ = data;
        Assert.Equal(25, tables.Single().Rows);
        var rows = All(data, "sales.customers", "customer_id", "name");
        Assert.Equal(25, rows.Select(r => r.Split('|')[0]).Distinct().Count());
        Assert.Contains("1|Zoë O'Brien", rows);
        Assert.Contains("3|edge case", rows);

        // the macros' scale when the run gives none, and the same rows for the same seed
        var (again, againTables) = Run(p, seed: 7, scale: null, Customers);
        using var __ = again;
        Assert.Equal(10, againTables.Single().Rows);
        var (third, _) = Run(p, seed: 7, scale: null, Customers);
        using var ___ = third;
        Assert.Equal(All(again, "sales.customers", "customer_id", "name"), All(third, "sales.customers", "customer_id", "name"));
    }

    [Fact]
    public void A_table_file_with_rows_and_no_hints_holds_exactly_its_rows()
    {
        using var p = new TempProject().Put("samples/macros.sql", Macros).Put("samples/sales/customers.yaml", "columns: [customer_id, name]\nrows: [[1, Ana]]\n");
        var (data, tables) = Run(p, scale: 50, shapes: Customers);
        using var _ = data;
        Assert.Equal(1, tables.Single().Rows);
    }

    [Fact]
    public void Hints_pick_from_values_and_from_the_rows_of_a_referenced_table()
    {
        using var p = new TempProject()
            .Put("samples/macros.sql", Macros)
            .Put("samples/sales/customers.sql", "SELECT i::INTEGER AS customer_id, 'customer ' || i AS name FROM range(1, getvariable('scale') + 1) AS t(i)")
            .Put("samples/sales/orders.yaml", """
                columns: [order_id, customer_id, status]
                rows:
                  - [1, 2, returned]
                hints:
                  customer_id: {references: sales.customers, per_parent: [2, 4]}
                  status: {values: [shipped, open, cancelled], weights: [80, 15, 5]}
                """);
        var (data, tables) = Run(p, seed: 3, scale: 5);
        using var _ = data;
        Assert.Equal(["sales.customers", "sales.orders"], tables.Select(t => t.Name));
        var orders = All(data, "sales.orders", "order_id", "customer_id", "status").Select(r => r.Split('|')).ToList();
        Assert.InRange(orders.Count, 5 * 2, 5 * 4);
        Assert.Equal(orders.Count, orders.Select(o => o[0]).Distinct().Count());
        Assert.All(orders, o => Assert.InRange(int.Parse(o[1], System.Globalization.CultureInfo.InvariantCulture), 1, 5));
        Assert.Contains(orders, o => o[2] == "returned");
        Assert.All(orders.Where(o => o[0] != "1"), o => Assert.Contains(o[2], new[] { "shipped", "open", "cancelled" }));
        Assert.Equal(5, orders.Select(o => o[1]).Distinct().Count());
    }

    [Fact]
    public void A_hint_value_that_does_not_cast_or_a_null_in_a_not_null_column_is_refused_naming_its_line()
    {
        using var p = new TempProject().Put("samples/sales/customers.yaml", "columns: [customer_id]\nhints:\n  customer_id: {values: [1, two]}\n");
        var ex = Assert.Throws<SampleDataException>(() => Run(p, shapes: Customers));
        Assert.Equal("samples/sales/customers.yaml, line 3: `two` in the values of `customer_id` is not a value of its type (INTEGER).", ex.Message);

        using var q = new TempProject().Put("samples/sales/customers.yaml", "columns: [customer_id]\nhints:\n  customer_id: {values: [1, ~]}\n");
        ex = Assert.Throws<SampleDataException>(() => Run(q, shapes: Customers));
        Assert.Equal("samples/sales/customers.yaml, line 3: the values of `customer_id` hold a NULL, and the column is NOT NULL.", ex.Message);
    }

    [Fact]
    public void A_reference_to_a_table_the_run_does_not_fill_is_refused()
    {
        using var p = new TempProject()
            .Put("samples/sales/orders.yaml", "columns: [order_id]\nhints:\n  customer_id: {references: sales.customers}\n");
        var ex = Assert.Throws<SampleDataException>(() => Run(p));
        Assert.Contains("samples/sales/orders.yaml, line 3: `customer_id` has hints but is not in `columns`", ex.Message);

        using var q = new TempProject()
            .Put("samples/sales/orders.yaml", "columns: [order_id, customer_id]\nhints:\n  customer_id: {references: sales.customers}\n");
        ex = Assert.Throws<SampleDataException>(() => Run(q));
        Assert.Equal("samples/sales/orders.yaml, line 3: `customer_id` references `sales.customers`, which the run has not filled; give it a query or a table file.", ex.Message);
    }

    [Fact]
    public void A_query_reads_a_data_file_in_samples_files_by_a_relative_path()
    {
        using var p = new TempProject()
            .Put("samples/files/products.csv", "sku,price\nA-1,9.99\nB-2,15\n")
            .Put("samples/sales/products.sql", "SELECT sku, price FROM read_csv('samples/files/products.csv')");
        var (data, tables) = Run(p, shapes: Products);
        using var _ = data;
        Assert.Equal(2, tables.Single().Rows);
        Assert.Equal(["A-1|9.99", "B-2|15.00"], All(data, "sales.products", "sku", "price"));

        // the same through a file the run writes
        var path = Path.Combine(p.Root, ".out", "sample.duckdb");
        Assert.Equal(2, TableQueryRunner.WriteFile(path, [Products], TableQueryLoader.Load(p.Root), 1, null).Single().Rows);
    }

    [Theory]
    [InlineData("read_csv('secret.csv')")]
    [InlineData("read_csv('samples/../secret.csv')")]
    [InlineData("read_csv('samples/files/../../secret.csv')")]
    [InlineData("read_csv('{root}/secret.csv')")]
    [InlineData("read_csv('{root}/samples-other/products.csv')")]
    [InlineData("read_text('/etc/hostname')")]
    public void A_query_that_reads_a_file_outside_samples_is_refused(string read)
    {
        using var p = new TempProject();
        p.Put("secret.csv", "sku,price\nX,1\n")
            .Put("samples-other/products.csv", "sku,price\nX,1\n")
            .Put("samples/sales/products.sql", $"SELECT 'x' AS sku, 1 AS price FROM {read.Replace("{root}", p.Root.Replace('\\', '/'))}");
        var ex = Assert.Throws<SampleDataException>(() => Run(p, shapes: Products));
        Assert.StartsWith("samples/sales/products.sql: ", ex.Message);
        Assert.Contains("Permission Error", ex.Message);
    }

    [Fact]
    public void A_set_made_in_memory_reads_no_file_at_all()
    {
        using var p = new TempProject().Put("samples/files/products.csv", "sku,price\nA-1,9.99\n");
        var set = new TableQuerySet("samples", null, null, [new TableQuery("sales.products", "samples/sales/products.sql", $"SELECT sku, price FROM read_csv('{p.Root.Replace('\\', '/')}/samples/files/products.csv')")]);
        using var db = new DuckDBConnection("DataSource=:memory:");
        db.Open();
        Assert.Equal(TableQueryRunner.LockedSettings, TableQueryRunner.SettingsFor(set));
        var ex = Assert.Throws<SampleDataException>(() => TableQueryData.Run([Products], set, 1, null));
        Assert.Contains("Permission Error", ex.Message);
    }

    [Fact]
    public void A_file_over_10_MB_is_warned_about_and_still_read()
    {
        using var p = new TempProject().Put("samples/sales/products.sql", "SELECT 'a' AS sku, 1 AS price");
        var big = Path.Combine(p.Root, "samples", "files", "big.csv");
        Directory.CreateDirectory(Path.GetDirectoryName(big)!);
        using (var f = File.Create(big)) f.SetLength(TableQueryLoader.LargeFileBytes + 1);
        File.WriteAllBytes(Path.Combine(p.Root, "samples", "files", "small.csv"), new byte[10]);
        var set = TableQueryLoader.Load(p.Root);
        var warning = Assert.Single(set.Warnings);
        Assert.StartsWith("samples/files/big.csv is 10.0 MB, more than 10 MB.", warning);
        var (data, tables) = Run(p, shapes: Products);
        using var _ = data;
        Assert.Equal(1, tables.Single().Rows);
    }
}
