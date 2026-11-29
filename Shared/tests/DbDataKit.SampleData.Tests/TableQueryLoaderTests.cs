namespace DbDataKit.SampleData.Tests;

public sealed class TableQueryLoaderTests
{
    [Fact]
    public void A_query_is_named_after_its_path_and_the_macros_are_kept_apart()
    {
        using var p = new TempProject()
            .Put("samples/macros.sql", "SET VARIABLE scale = 10;")
            .Put("samples/sales/orders.sql", "SELECT 1 AS id")
            .Put("samples/sales/customers.sql", "SELECT 1 AS id")
            .Put("samples/readme.txt", "not a query");

        var set = TableQueryLoader.Load(p.Root);

        Assert.Equal("samples", set.Folder);
        Assert.Equal(["sales.customers", "sales.orders"], set.Queries.Select(q => q.Name));
        Assert.Equal(["samples/sales/customers.sql", "samples/sales/orders.sql"], set.Queries.Select(q => q.File));
        Assert.Equal("samples/macros.sql", set.MacrosFile);
        Assert.Equal("SET VARIABLE scale = 10;", set.Macros);
        Assert.Equal("samples/sales/orders.sql", set.Find("SALES.Orders")?.File);
        Assert.Null(set.Find("sales.returns"));
    }

    [Fact]
    public void A_project_without_the_folder_has_no_queries()
    {
        using var p = new TempProject().Put("seeds/ref/country.sql", "SELECT 1 AS id");
        var set = TableQueryLoader.Load(p.Root);
        Assert.Empty(set.Queries);
        Assert.Null(set.Macros);
    }

    [Fact]
    public void Another_folder_of_the_same_layout_reads_the_same_way()
    {
        using var p = new TempProject()
            .Put("seeds/macros.sql", "-- none")
            .Put("seeds/ref/country.sql", "SELECT 'US' AS code")
            .Put("samples/sales/orders.sql", "SELECT 1 AS id");

        var set = TableQueryLoader.Load(p.Root, "seeds");

        Assert.Equal("seeds", set.Folder);
        Assert.Equal(["ref.country"], set.Queries.Select(q => q.Name));
        Assert.Equal("seeds/macros.sql", set.MacrosFile);
    }
}
