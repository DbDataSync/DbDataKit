using DuckDB.NET.Data;

namespace DbDataKit.SampleData.Tests;

public sealed class TableQueryRunnerTests
{
    private const string Macros = """
        SET VARIABLE scale = coalesce(getvariable('scale'), 10);
        CREATE OR REPLACE MACRO rnd(i, salt) AS (hash(i, salt, getvariable('seed')) % 1000000) / 1000000.0;
        CREATE OR REPLACE MACRO pick(i, salt, n) AS CAST(floor(rnd(i, salt) * n) AS INTEGER);
        """;

    private static readonly TableShape Customers = new("sales.customers",
        [new ColumnShape("customer_id", "INTEGER", false), new ColumnShape("name", "VARCHAR")], ["customer_id"]);

    private static readonly TableShape Orders = new("sales.orders",
        [new ColumnShape("order_id", "BIGINT", false), new ColumnShape("customer_id", "INTEGER", false), new ColumnShape("amount", "DECIMAL(10,2)")], ["order_id"]);

    private static TableQuerySet Set(params (string Name, string Sql)[] queries) =>
        new("samples", Macros, "samples/macros.sql", queries.Select(q => new TableQuery(q.Name, $"samples/{q.Name.Replace('.', '/')}.sql", q.Sql)).ToList());

    private static readonly TableQuerySet Shop = Set(
        ("sales.orders", """
            -- every order belongs to a customer of sales.customers
            SELECT o.i AS order_id, c.customer_id, round(rnd(o.i, 'amount') * 100, 2) AS amount
            FROM range(1, getvariable('scale') * 3 + 1) AS o(i)
            JOIN sales.customers AS c ON c.customer_id = 1 + pick(o.i, 'customer', getvariable('scale'))
            """),
        ("sales.customers", "SELECT i::INTEGER AS customer_id, 'customer ' || i AS name FROM range(1, getvariable('scale') + 1) AS t(i)"));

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

    private static List<string> Run(int seed, int? scale)
    {
        using var db = Open();
        TableQueryRunner.Load(db, [Customers, Orders], Shop, null, seed, scale);
        return Rows(db, "SELECT * FROM sales.orders ORDER BY order_id");
    }

    [Fact]
    public void A_query_runs_after_the_queries_whose_tables_it_reads()
    {
        Assert.Equal(["sales.customers", "sales.orders"], TableQueryRunner.Order(Shop, null).Select(q => q.Name));
        Assert.Equal(["sales.customers", "sales.orders"], TableQueryRunner.Order(Shop, ["sales.orders"]).Select(q => q.Name));
        Assert.Equal(["sales.customers"], TableQueryRunner.Order(Shop, ["sales.customers"]).Select(q => q.Name));
    }

    [Fact]
    public void A_name_in_a_comment_is_not_a_read()
    {
        var set = Set(("sales.customers", "-- not sales.orders\nSELECT 1 AS customer_id, 'x' AS name"), ("sales.orders", "SELECT 1 AS order_id, 1 AS customer_id, 1 AS amount /* sales.customers */"));
        Assert.Equal(["sales.customers", "sales.orders"], TableQueryRunner.Order(set, null).Select(q => q.Name));
        Assert.Equal(["sales.orders"], TableQueryRunner.Order(set, ["sales.orders"]).Select(q => q.Name));
    }

    [Fact]
    public void Queries_that_read_each_other_in_a_cycle_are_refused()
    {
        var set = Set(("sales.customers", "SELECT * FROM sales.orders"), ("sales.orders", "SELECT * FROM sales.customers"));
        var ex = Assert.Throws<SampleDataException>(() => TableQueryRunner.Order(set, null));
        Assert.Contains("the queries in samples/ read each other in a cycle through `sales.", ex.Message);
    }

    [Fact]
    public void The_same_seed_and_scale_give_the_same_rows_and_another_seed_gives_others()
    {
        var first = Run(7, null);
        Assert.Equal(30, first.Count);                                   // the default scale of macros.sql, three orders per customer
        Assert.Equal(first, Run(7, null));
        Assert.NotEqual(first, Run(8, null));
        Assert.Equal(60, Run(7, 20).Count);                              // the scale given wins over macros.sql's default
    }

    [Fact]
    public void A_table_is_created_with_its_declared_types_and_counted()
    {
        using var db = Open();
        var loaded = TableQueryRunner.Load(db, [Customers, Orders], Shop, null, 1, 4);
        Assert.Equal([new LoadedTable("sales.customers", "samples/sales/customers.sql", 4), new LoadedTable("sales.orders", "samples/sales/orders.sql", 12)], loaded);
        Assert.Equal(["order_id|BIGINT|NO", "customer_id|INTEGER|NO", "amount|DECIMAL(10,2)|YES"],
            Rows(db, "SELECT column_name, data_type, is_nullable FROM information_schema.columns WHERE table_schema = 'sales' AND table_name = 'orders' ORDER BY ordinal_position"));
    }

    [Fact]
    public void A_query_that_returns_other_columns_than_its_table_names_the_file_and_the_columns()
    {
        using var db = Open();
        var set = Set(("sales.customers", "SELECT 1 AS customer_id, 'x' AS full_name"));
        var ex = Assert.Throws<SampleDataException>(() => TableQueryRunner.Load(db, [Customers], set, null, 1, null));
        Assert.Equal("samples/sales/customers.sql returns no column name and the undeclared column full_name; a query in samples/ returns exactly the columns of its table.", ex.Message);
    }

    [Fact]
    public void A_query_for_a_table_the_project_does_not_declare_is_refused()
    {
        using var db = Open();
        var set = Set(("sales.returns", "SELECT 1 AS id"));
        var ex = Assert.Throws<SampleDataException>(() => TableQueryRunner.Load(db, [Customers], set, null, 1, null));
        Assert.Contains("samples/sales/returns.sql is a query for `sales.returns`", ex.Message);
    }

    [Fact]
    public void A_query_DuckDB_refuses_names_the_file_and_keeps_DuckDB_s_error()
    {
        using var db = Open();
        var set = Set(("sales.customers", "SELECT customer_id, name FROM no_such_table"));
        var ex = Assert.Throws<SampleDataException>(() => TableQueryRunner.Load(db, [Customers], set, null, 1, null));
        Assert.StartsWith("samples/sales/customers.sql: ", ex.Message);
        Assert.IsType<DuckDBException>(ex.InnerException);
    }

    [Fact]
    public void Broken_macros_name_the_macros_file()
    {
        using var db = Open();
        var set = new TableQuerySet("samples", "CREATE MACRO broken(", "samples/macros.sql", []);
        var ex = Assert.Throws<SampleDataException>(() => TableQueryRunner.Load(db, [], set, null, 1, null));
        Assert.StartsWith("samples/macros.sql: ", ex.Message);
        Assert.NotNull(ex.InnerException);
    }

    [Fact]
    public void A_second_set_reads_the_tables_the_first_one_filled()
    {
        using var db = Open();
        var reference = new TableQuerySet("first", null, null, [new TableQuery("sales.customers", "first/sales/customers.sql", "SELECT * FROM (VALUES (1, 'Ann'), (2, 'Bo')) AS t(customer_id, name)")]);
        TableQueryRunner.Load(db, [Customers], reference, null, 1, null);
        var orders = Set(("sales.orders", "SELECT row_number() OVER () AS order_id, customer_id, 1.5 AS amount FROM sales.customers, range(3)"));

        var loaded = TableQueryRunner.Load(db, [Customers, Orders], orders, null, 1, null);

        Assert.Equal(6, Assert.Single(loaded).Rows);
        Assert.Equal(["1|3", "2|3"], Rows(db, "SELECT customer_id, count(*) FROM sales.orders GROUP BY customer_id ORDER BY customer_id"));
    }

    [Fact]
    public void A_file_written_cannot_read_files_and_a_failed_run_leaves_no_file()
    {
        using var p = new TempProject().Put("outside.csv", "customer_id,name\n1,Ann\n");
        var path = Path.Combine(p.Root, ".out", "samples.duckdb");

        var loaded = TableQueryRunner.WriteFile(path, [Customers, Orders], Shop, 3, 5);
        Assert.Equal([5L, 15L], loaded.Select(t => t.Rows));
        Assert.True(File.Exists(path));

        var reading = Set(("sales.customers", $"SELECT * FROM read_csv('{Path.Combine(p.Root, "outside.csv").Replace("'", "''")}')"));
        var ex = Assert.Throws<SampleDataException>(() => TableQueryRunner.WriteFile(path, [Customers], reading, 1, null));
        Assert.StartsWith("samples/sales/customers.sql: ", ex.Message);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void The_rows_are_read_back_in_batches_in_a_fixed_order_with_nulls()
    {
        var set = Set(("sales.customers", "SELECT * FROM (VALUES (3, NULL), (1, 'Ann'), (2, 'Bo')) AS t(customer_id, name)"));
        using var data = TableQueryData.Run([Customers], set, 1, null);

        Assert.Equal("sales.customers", Assert.Single(data.Tables).Name);
        var batches = data.Batches("sales.customers", ["customer_id", "name"], 2).ToList();

        Assert.Equal([2, 1], batches.Select(b => b.Count));
        Assert.Equal([1, 2, 3], batches.SelectMany(b => b).Select(r => Convert.ToInt32(r[0], System.Globalization.CultureInfo.InvariantCulture)));
        Assert.Null(batches[1][0][1]);
    }
}
