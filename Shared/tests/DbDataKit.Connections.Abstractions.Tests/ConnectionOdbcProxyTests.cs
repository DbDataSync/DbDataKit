using DbDataKit.Config.Yaml;

namespace DbDataKit.Connections.Abstractions.Tests;

/// <summary>
/// A database connection reached through an ODBC proxy (<c>odbc_proxy:</c> on an <c>odbc</c> connection, connection/2, additive): it keeps its engine, names a joined proxy and the source, and is read-only; the connection's own
/// address, connection string and login are refused by name, and so are the proxy's address, group and certificate pin, naming the file and the key; a program that keeps the database group (Sync, Build, the Store, the Gateway's
/// data sources) refuses the whole connection naming the file.
/// </summary>
public sealed class ConnectionOdbcProxyTests
{
    private const string Good = "schema: connection/2\nname: sales-access\nengine: odbc\naccess: readonly\nodbc_proxy: { proxy: winsrv01, source: sales }\n";

    private static string[] Problems(string yaml) => [.. ConnectionDefinitionLoader.LoadConnectionOfAnyKind(yaml, "connections/sales-access.yml").Diagnostics.Where(d => d.Severity == ConfigSeverity.Error).Select(d => d.Message)];

    [Fact]
    public void A_proxy_source_is_an_odbc_database_connection_that_names_the_proxy_and_its_source()
    {
        var result = ConnectionDefinitionLoader.LoadConnectionOfAnyKind(Good, "connections/sales-access.yml");
        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == ConfigSeverity.Error);
        var d = result.Definition!;
        Assert.Equal((ConnectionKinds.Database, "odbc", "winsrv01", "sales", AccessMode.Readonly), (d.KindName, d.Engine, d.OdbcProxy!.Proxy, d.OdbcProxy.Source, d.Access));
    }

    private static string Write(string text)
    {
        var path = Path.Combine(Path.GetTempPath(), "dbdatakit-proxy-" + Guid.NewGuid().ToString("N") + ".yml");
        File.WriteAllText(path, text);
        return path;
    }

    [Fact]
    public void A_program_that_reads_through_the_connection_api_keeps_it_and_the_others_refuse_it_naming_the_file()
    {
        var path = Write(Good);
        try
        {
            Assert.DoesNotContain(ConnectionDefinitionLoader.LoadDatabaseOrProxyFile(path).Diagnostics, d => d.Severity == ConfigSeverity.Error);
        }
        finally { File.Delete(path); }
        var refused = ConnectionDefinitionLoader.LoadDatabaseConnection(Good, "connections/sales-access.yml");
        var message = Assert.Single(refused.Diagnostics, x => x.Severity == ConfigSeverity.Error).Message;
        Assert.Contains("sales-access", message, StringComparison.Ordinal);
        Assert.Contains("`odbc_proxy`", message, StringComparison.Ordinal);
        Assert.Contains("connections/sales-access.yml", message, StringComparison.Ordinal);
        Assert.Contains("does not read from or write to a proxy source", message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_proxy_source_that_may_write_or_is_not_odbc_is_refused()
    {
        Assert.Contains(Problems(Good.Replace("access: readonly", "access: readwrite", StringComparison.Ordinal)), p => p.Contains("only reads", StringComparison.Ordinal));
        Assert.Contains(Problems(Good.Replace("access: readonly\n", "", StringComparison.Ordinal)), p => p.Contains("only reads", StringComparison.Ordinal));
        Assert.Contains(Problems(Good.Replace("engine: odbc", "engine: postgres", StringComparison.Ordinal)), p => p.Contains("through ODBC drivers", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("address: { host: db1 }", "address")]
    [InlineData("connection_string: 'Driver={x};Dbq=y'", "connection_string")]
    [InlineData("auth: { mode: sql, user: a, password_secret: 'secret:x' }", "auth")]
    [InlineData("read_login: { mode: sql, user: a, password_secret: 'secret:x' }", "read_login")]
    public void The_connections_own_address_connection_string_and_login_are_refused_naming_the_connection_and_the_field(string added, string field)
    {
        var problems = Problems(Good + added + "\n");
        Assert.Contains(problems, p => p.Contains("'sales-access'", StringComparison.Ordinal) && p.Contains($"`{field}`", StringComparison.Ordinal) && p.Contains("odbc_proxy", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("source: sales", "source: ''", "`source`")]
    [InlineData("proxy: winsrv01", "proxy: ''", "`proxy`")]
    [InlineData("proxy: winsrv01", "proxy: 'https://winsrv01:7881'", "`proxy`")]
    public void The_proxy_and_the_source_are_checked(string was, string now, string expected)
    {
        Assert.Contains(Problems(Good.Replace(was, now, StringComparison.Ordinal)), p => p.Contains(expected, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("address: 'https://winsrv01:7860'")]
    [InlineData("group: windows")]
    [InlineData("certificate: 'sha256:0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef'")]
    public void A_section_that_names_the_proxy_by_its_address_group_or_pin_is_refused_naming_the_file_and_the_key(string added)
    {
        var key = added[..added.IndexOf(':', StringComparison.Ordinal)];
        var refused = ConnectionDefinitionLoader.LoadConnectionOfAnyKind(Good.Replace("source: sales", "source: sales, " + added, StringComparison.Ordinal), "connections/sales-access.yml");
        var problem = Assert.Single(refused.Diagnostics, d => d.Severity == ConfigSeverity.Error);
        Assert.Contains($"`odbc_proxy.{key}`", problem.Message, StringComparison.Ordinal);
        Assert.Contains("connections/sales-access.yml", problem.Message, StringComparison.Ordinal);
        Assert.Contains("`proxy:`", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_section_belongs_to_an_odbc_database_connection_of_format_2_only()
    {
        Assert.Contains(Problems("schema: connection/2\nkind: http\nname: a\nendpoint: https://x.example.com\n" + "odbc_proxy: { proxy: winsrv01, source: s }\n"), p => p.Contains("odbc_proxy", StringComparison.Ordinal));
        Assert.Contains(Problems(Good.Replace("schema: connection/2", "schema: connection/1", StringComparison.Ordinal)), p => p.Contains("odbc_proxy", StringComparison.Ordinal));
    }
}
