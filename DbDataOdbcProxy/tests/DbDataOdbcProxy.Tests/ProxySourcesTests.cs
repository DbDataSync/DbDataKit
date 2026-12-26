using DbDataKit.Connections.Api;
using DbDataKit.Hosting.Startup;
using DbDataKit.Secrets;

namespace DbDataOdbcProxy.Tests;

/// <summary>
/// The sources a console publishes to the proxy: a file each under <c>sources/</c> and the logins in the proxy's own store, never in a file. What a
/// console sends is checked before anything is written.
/// </summary>
public sealed class ProxySourcesTests : IDisposable
{
    private const string Access = "Driver={Microsoft Access Driver (*.mdb, *.accdb)};Dbq=C:\\data\\sales.accdb;Uid=reader;";
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("proxy-sources-");
    private readonly ProxySecretStore _store;
    private readonly ProxySources _sources;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ProxySourcesTests()
    {
        _store = new ProxySecretStore(SuiteServices.OdbcProxy32, _folder.FullName);
        _sources = new ProxySources(_folder.FullName, _store);
    }

    public void Dispose() => _folder.Delete(recursive: true);

    private static Dictionary<string, string> Login(string reference, string value) => new() { [reference] = value };

    [Fact]
    public async Task A_source_is_kept_as_a_file_with_references_and_its_login_in_the_store()
    {
        var reference = ProxySources.LoginReference("sales");
        var view = await _sources.WriteAsync("sales", new ProxySourceWrite(Access + "Pwd=" + reference, null, Login(reference, "s3cret-pw")), Ct);

        Assert.True(view.Valid, string.Join(" ", view.Problems));
        Assert.Equal([new ProxySourceLogin(reference, true)], view.Logins);
        var file = File.ReadAllText(Path.Combine(_folder.FullName, "sources", "sales.yaml"));
        Assert.Contains("schema: connection/2", file, StringComparison.Ordinal);
        Assert.Contains("access: readonly", file, StringComparison.Ordinal);
        Assert.DoesNotContain("s3cret-pw", file, StringComparison.Ordinal);
        Assert.DoesNotContain(_folder.EnumerateFiles("*", SearchOption.AllDirectories), f => File.ReadAllText(f.FullName).Contains("s3cret-pw", StringComparison.Ordinal));

        // the source to read carries the login resolved, as its whole connection string
        var source = _sources.Find("sales")!;
        Assert.True(source.Context.ReadOnly);
        Assert.Equal(Access + "Pwd=s3cret-pw", source.Context.Login!.ConnectionString!.RevealString());

        // a change names the version it was read at; another version is refused, and leaving the login out keeps the stored one
        var stale = await Assert.ThrowsAsync<ProxySourceRefusedException>(() => _sources.WriteAsync("sales", new ProxySourceWrite(Access + "Pwd=" + reference, "0000", null), Ct));
        Assert.Equal(409, stale.Status);
        var again = await Assert.ThrowsAsync<ProxySourceRefusedException>(() => _sources.WriteAsync("sales", new ProxySourceWrite(Access + "Pwd=" + reference, null, null), Ct));
        Assert.Equal(409, again.Status);
        var changed = await _sources.WriteAsync("sales", new ProxySourceWrite(Access.Replace("sales.accdb", "sales2.accdb", StringComparison.Ordinal) + "Pwd=" + reference, view.Version, null), Ct);
        Assert.True(changed.Valid);
        Assert.Equal("s3cret-pw", _sources.Find("sales")!.Context.Login!.ConnectionString!.RevealString()[^9..]);

        // removing the source removes its login
        Assert.True(await _sources.DeleteAsync("sales", Ct));
        Assert.Null(_sources.Find("sales"));
        Assert.False(await _store.Open().ExistsAsync(SecretName.Parse(ProxySources.LoginPrefix("sales")), Ct));
    }

    [Theory]
    [InlineData("Pwd=s3cret-pw", "holds a value")]
    [InlineData("Pwd=secret:dbdatakit:proxy:source:hr", "under its own name")]
    [InlineData("Pwd=env:ERP_PASSWORD", "under its own name")]
    public async Task A_login_that_is_not_a_reference_to_the_sources_own_name_in_the_store_is_refused(string credential, string words)
    {
        var refused = await Assert.ThrowsAsync<ProxySourceRefusedException>(() => _sources.WriteAsync("sales", new ProxySourceWrite(Access + credential, null, null), Ct));
        Assert.Equal(400, refused.Status);
        Assert.Contains(words, refused.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(_folder.FullName, "sources", "sales.yaml")));
    }

    [Fact]
    public async Task A_login_the_connection_string_does_not_name_is_refused_and_a_missing_one_fails_the_read_as_a_login()
    {
        var reference = ProxySources.LoginReference("sales");
        var refused = await Assert.ThrowsAsync<ProxySourceRefusedException>(() =>
            _sources.WriteAsync("sales", new ProxySourceWrite(Access + "Pwd=" + reference, null, Login(reference + ":other", "x")), Ct));
        Assert.Contains("does not name", refused.Message, StringComparison.Ordinal);

        var view = await _sources.WriteAsync("sales", new ProxySourceWrite(Access + "Pwd=" + reference, null, null), Ct);
        Assert.False(view.Valid);
        Assert.Equal([new ProxySourceLogin(reference, false)], view.Logins);
        var failed = Assert.Throws<ConnectionApiException>(() => _sources.Find("sales"));
        Assert.Equal((ConnectionApiFailureKind.Login, "login-missing"), (failed.Failure.Kind, failed.Failure.Code));
    }

    [Theory]
    [InlineData("1sales")]
    [InlineData("../sales")]
    [InlineData("")]
    public async Task A_name_that_is_not_a_sources_name_is_refused(string name)
    {
        var refused = await Assert.ThrowsAsync<ProxySourceRefusedException>(() => _sources.WriteAsync(name, new ProxySourceWrite(Access, null, null), Ct));
        Assert.Equal(400, refused.Status);
        Assert.Null(_sources.Find(name));
    }

    [Fact]
    public void A_part_the_console_sends_is_taken_only_when_each_file_is_a_read_only_odbc_source_named_for_its_file_with_references_for_its_logins()
    {
        const string Good = "Driver={x};Dbq=C:\\data\\sales.accdb;Pwd=secret:dbdatakit:proxy:source:sales";
        Assert.Null(ProxySources.Check(new Dictionary<string, string> { ["sources/sales.yaml"] = ProxySources.FileText("sales", Good) }));

        Assert.Contains("sources/sales.yaml: line 6",
            ProxySources.Check(new Dictionary<string, string> { ["sources/sales.yaml"] = ProxySources.FileText("sales", "Driver={x};Pwd=typed") }));
        Assert.Contains("it is named for its file, 'orders'",
            ProxySources.Check(new Dictionary<string, string> { ["sources/orders.yaml"] = ProxySources.FileText("sales", Good) }));
        Assert.Contains("names secret:dbdatakit:proxy:source:sales",
            ProxySources.Check(new Dictionary<string, string> { ["sources/orders.yaml"] = ProxySources.FileText("orders", Good) }));
        Assert.Contains("read-only",
            ProxySources.Check(new Dictionary<string, string> { ["sources/sales.yaml"] = ProxySources.FileText("sales", Good).Replace("access: readonly", "access: readwrite", StringComparison.Ordinal) }));
        Assert.Contains("a source is a file sources/<name>.yaml",
            ProxySources.Check(new Dictionary<string, string> { ["sources/notes.txt"] = "x" }));
    }

    [Fact]
    public void The_copy_holds_proxy_yaml_beside_the_sources_and_its_logs_section_is_checked_and_read_from_it()
    {
        Assert.True(_sources.Copy.Manages(DbDataKit.Web.Trust.ProxyConfig.FileName));
        Assert.False(_sources.Copy.Manages("server.yaml"));
        Assert.Null(ProxySources.Check(new Dictionary<string, string> { ["proxy.yaml"] = "schema: proxy/1\nlogs:\n  level: warning\n  keep_days: 30\n" }));
        Assert.Contains("proxy.yaml: logs.level",
            ProxySources.Check(new Dictionary<string, string> { ["proxy.yaml"] = "schema: proxy/1\nlogs:\n  level: loud\n" }));
        Assert.Contains("proxy/1",
            ProxySources.Check(new Dictionary<string, string> { ["proxy.yaml"] = "schema: runner/2\n" }));

        var source = DbDataKit.Web.Trust.LogsSection.Source(DbDataKit.Web.Trust.ProxyConfig.Open(_sources.Copy));
        Assert.Equal(DbDataKit.Logs.LogSettings.Default, source.Read());
        File.WriteAllText(Path.Combine(_folder.FullName, "proxy.yaml"), "schema: proxy/1\nlogs:\n  level: warning\n  keep_days: 30\n");
        Assert.Equal(new DbDataKit.Logs.LogSettings(30, Microsoft.Extensions.Logging.LogLevel.Warning), source.Read());
    }
}
