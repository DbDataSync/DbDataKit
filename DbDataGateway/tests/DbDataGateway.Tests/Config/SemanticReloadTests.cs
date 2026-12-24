using DbDataKit.Serving.Semantic;
using DbDataGateway.Server.Configuration;
using DbDataGateway.Server.Serving;

namespace DbDataGateway.Tests.Config;

public sealed class SemanticReloadTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("semantic-reload").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private static string Sample => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "semantic", "catalog.yaml"));

    private GatewayOptions Options(params string[] files)
    {
        var options = new GatewayOptions();
        foreach (var file in files) options.Semantic.Models.Add(new SemanticModelOptions { Catalog = file });
        return options;
    }

    [Fact]
    public void A_changed_catalog_replaces_the_model_a_broken_one_leaves_it_and_a_removed_one_stops_serving()
    {
        File.WriteAllText(Path.Combine(_directory, "sales.yaml"), Sample);
        var problems = new List<string>();
        var models = SemanticModelsLoader.Load(Options("sales.yaml"), _directory);
        var configured = SemanticModelsLoader.Reload(models, Options("sales.yaml"), _directory, new HashSet<string>(), problems.Add);
        var first = models.Find("sales_catalog")!;
        Assert.Contains("sales_catalog", configured);

        File.WriteAllText(Path.Combine(_directory, "sales.yaml"), Sample.Replace("Governed sales", "Sales, changed"));
        configured = SemanticModelsLoader.Reload(models, Options("sales.yaml"), _directory, configured, problems.Add);
        Assert.NotSame(first, models.Find("sales_catalog"));

        var second = models.Find("sales_catalog");
        File.WriteAllText(Path.Combine(_directory, "sales.yaml"), "not: [a catalog");
        configured = SemanticModelsLoader.Reload(models, Options("sales.yaml"), _directory, configured, problems.Add);
        Assert.Same(second, models.Find("sales_catalog"));
        Assert.Single(problems);

        SemanticModelsLoader.Reload(models, Options(), _directory, configured, problems.Add);
        Assert.Null(models.Find("sales_catalog"));
    }

    private sealed class Fallback : DbDataKit.Semantic.Abstractions.ISourceExecutor
    {
        public bool RunsNativeText => false;

        public DbDataKit.Semantic.Abstractions.QueryRows Execute(DbDataKit.Semantic.Abstractions.CompiledQuery query, int maxRows) => throw new NotSupportedException();

        public DbDataKit.Semantic.Abstractions.QueryRows ExecuteNativeText(string source, DbDataKit.Semantic.Abstractions.NativeQuery native, int maxRows) => throw new NotSupportedException();
    }

    [Fact]
    public void A_model_s_analysis_services_connection_that_names_a_joined_proxy_is_read_through_it_and_any_other_with_adomd()
    {
        File.WriteAllText(Path.Combine(_directory, "sales.yaml"), Sample);
        var options = Options("sales.yaml");
        options.Semantic.Models[0].Ssas["viaproxy"] = "proxy=winsrv01;source=budget";
        options.Semantic.Models[0].Ssas["direct"] = "Data Source=ssas1.lab.test;Catalog=qis_budget";
        var asked = 0;
        var models = SemanticModelsLoader.Load(options, _directory, proxyClient: () => { asked++; return null; }, proxies: () => []);
        var model = models.Find("sales_catalog")!;

        var proxied = models.SsasExecutor!(model, "viaproxy", new Fallback());
        Assert.IsType<DbDataKit.OdbcProxy.ProxySsasExecutor>(proxied);
        Assert.IsType<DbDataKit.Semantic.Ssas.SsasExecutor>(models.SsasExecutor!(model, "direct", new Fallback()));
        // a host that holds no suite certificate says so when the source is read, naming the proxy and the source
        var failure = Assert.Throws<InvalidOperationException>(() => proxied.ExecuteNativeText("viaproxy", new DbDataKit.Semantic.Abstractions.NativeQuery("dax", "EVALUATE x"), 1));
        Assert.Contains("'winsrv01'", failure.Message, StringComparison.Ordinal);
        Assert.Contains("budget", failure.Message, StringComparison.Ordinal);
        Assert.Equal(1, asked);
    }

    [Theory]
    [InlineData("proxy=https://winsrv01:7881;group=windows;source=budget", "`group`")]
    [InlineData("proxy=https://winsrv01:7881;source=budget", "`proxy` is no longer an address")]
    [InlineData("proxy=winsrv01;certificate=sha256:aaaa;source=budget", "`certificate`")]
    public void A_model_s_connection_with_the_proxy_s_address_group_or_pin_is_refused_naming_the_model_and_the_key(string connection, string key)
    {
        File.WriteAllText(Path.Combine(_directory, "sales.yaml"), Sample);
        var options = Options("sales.yaml");
        options.Semantic.Models[0].Ssas["budget"] = connection;
        var refused = Assert.Throws<InvalidOperationException>(() => SemanticModelsLoader.Load(options, _directory));
        Assert.Contains("The model 'sales_catalog' reads its Analysis Services source 'budget' through an ODBC proxy", refused.Message, StringComparison.Ordinal);
        Assert.Contains(key, refused.Message, StringComparison.Ordinal);
        // the same connection kept as a secret is refused the same way when a query reads it
        var target = Assert.Throws<InvalidOperationException>(() => SemanticModelsLoader.ProxyTarget("sales_catalog", "budget", connection));
        Assert.Contains(key, target.Message, StringComparison.Ordinal);
    }
}
