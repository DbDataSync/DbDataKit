namespace DbDataKit.Connections.Abstractions.Tests;

/// <summary>
/// <c>kerberos_account</c>: an <c>integrated</c> login of a SQL Server or PostgreSQL connection, and the <c>integrated</c> sign-in of an <c>http</c> or
/// <c>report-catalog</c> connection, name the Kerberos account they sign in as; anywhere else it is refused, naming the key.
/// </summary>
public sealed class KerberosAccountLoginTests
{
    private static ConnectionLoadResult Database(string engine, string auth) => ConnectionDefinitionLoader.LoadDatabaseConnection($$"""
        schema: connection/2
        name: warehouse
        engine: {{engine}}
        address: { host: db1.example.com, database: dw }
        auth: {{auth}}
        """, "connections/warehouse.yaml");

    [Theory]
    [InlineData("sqlserver")]
    [InlineData("postgres")]
    public void An_integrated_login_of_SQL_Server_or_PostgreSQL_names_its_account(string engine)
    {
        var loaded = Database(engine, "{ mode: integrated, kerberos_account: etl }");
        Assert.True(loaded.Ok, string.Join("\n", loaded.Diagnostics));
        Assert.Equal("etl", loaded.Definition!.Auth!.KerberosAccount);
    }

    [Theory]
    [InlineData("postgres", "{ mode: sql, user: u, password_secret: env:PW, kerberos_account: etl }", "this login is `sql`")]
    [InlineData("mysql", "{ mode: integrated, kerberos_account: etl }", "engine is `mysql`")]
    [InlineData("sqlserver", "{ mode: integrated, connection_string_secret: env:CS, kerberos_account: etl }", "connection_string_secret")]
    public void An_account_anywhere_else_is_refused_naming_the_key(string engine, string auth, string why)
    {
        var loaded = Database(engine, auth);
        Assert.False(loaded.Ok);
        var diagnostic = Assert.Single(loaded.Diagnostics, d => d.ToString().Contains("kerberos_account", StringComparison.Ordinal)).ToString();
        Assert.Contains(why, diagnostic, StringComparison.Ordinal);
    }

    [Fact]
    public void An_account_name_out_of_the_pattern_is_refused()
    {
        Assert.False(Database("postgres", "{ mode: integrated, kerberos_account: 'two words' }").Ok);
    }

    [Fact]
    public void An_integrated_sign_in_of_an_http_connection_names_its_account_and_another_method_may_not()
    {
        static ConnectionLoadResult Http(string signIn) => ConnectionDefinitionLoader.LoadConnectionOfAnyKind(
            $"schema: connection/2\nkind: http\nname: api\nendpoint: https://api.example.com/\nsign_in: {signIn}\n", "connections/api.yaml");

        var loaded = Http("{ method: integrated, kerberos_account: etl }");
        Assert.True(loaded.Ok, string.Join("\n", loaded.Diagnostics));
        Assert.Equal("etl", loaded.Definition!.SignIn!.KerberosAccount);

        var refused = Http("{ method: api_key, key_secret: env:T, kerberos_account: etl }");
        Assert.False(refused.Ok);
        Assert.Contains(refused.Diagnostics, d => d.Message.Contains("`kerberos_account`", StringComparison.Ordinal) && d.Message.Contains("`api_key`", StringComparison.Ordinal));
    }
}
