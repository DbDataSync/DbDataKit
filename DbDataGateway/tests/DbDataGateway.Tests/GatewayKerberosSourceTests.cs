using DbDataGateway.Server.Configuration;
using DbDataKit.Config.Yaml;

namespace DbDataGateway.Tests;

/// <summary>A data source whose <c>integrated</c> login names a Kerberos account: the connection string names the account with the key the composer takes out before the driver sees it, and holds no password.</summary>
public sealed class GatewayKerberosSourceTests
{
    private static Dictionary<string, string?> Read(string auth, string engine = "postgres")
    {
        var diagnostics = new List<ConfigDiagnostic>();
        var values = new Dictionary<string, string?>();
        // a PostgreSQL source is written as a connection string; a SQL Server one may be an address
        var where = engine == "postgres" ? "connection_string: 'Host=db.example.com;Database=sales'" : "address: {host: db.example.com, database: sales}";
        GatewayConnectionFile.Read("erp.yaml", "erp", $"schema: connection/2\nname: erp\nengine: {engine}\n{where}\nauth: {auth}\n", diagnostics, (key, value, _) => values[key] = value);
        Assert.DoesNotContain(diagnostics, d => d.Severity == ConfigSeverity.Error);
        return values;
    }

    [Theory]
    [InlineData("postgres", "{mode: integrated, kerberos_account: etl, user: reporting}", "Username=reporting")]
    [InlineData("sqlserver", "{mode: integrated, kerberos_account: etl}", null)]
    public void An_integrated_login_with_an_account_names_it_in_the_connection_string(string engine, string auth, string? user)
    {
        var text = Assert.Single(Read(auth, engine), kv => kv.Key.EndsWith(":ConnectionString", StringComparison.Ordinal)).Value!;
        Assert.Contains($"{DbDataKit.Kerberos.KerberosConnectionString.Key}=etl", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Password", text, StringComparison.OrdinalIgnoreCase);
        if (user is not null) Assert.Contains(user, text, StringComparison.Ordinal);
        else Assert.DoesNotContain("Integrated Security", text, StringComparison.Ordinal);
    }
}
