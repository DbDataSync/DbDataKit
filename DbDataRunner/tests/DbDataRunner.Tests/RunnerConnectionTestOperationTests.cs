using System.Net;
using DbDataKit.Connections;
using DbDataKit.Connections.SqlServer;
using DbDataKit.Metadata;
using DbDataKit.Secrets;
using DbDataKit.Web.Trust;
using Microsoft.Data.SqlClient;

namespace DbDataRunner.Tests;

/// <summary>
/// The Runner's operation <c>connection test</c> (<c>POST /api/v1/operations/connection/test</c>): it opens a connection the runner holds with the login it resolves here and, for SQL Server, lists the databases
/// the login can open, which the console's connection form offers to pick from. The database is part of a connection: the one made from the second database reads that database's tables. Runs on SQL Server when
/// <c>DBDATAKIT_TEST_SQLSERVER</c> is set; the answers that need no engine run everywhere.
/// </summary>
public sealed class RunnerConnectionTestOperationTests
{
    private const string Route = "/api/v1/operations/connection/test";

    [Fact]
    public async Task A_connection_the_runner_lacks_and_one_whose_secret_is_not_set_are_answered_in_words_and_only_an_administrator_tests()
    {
        const string variable = "DBDATAKIT_TEST_CONNTEST_UNSET";
        Environment.SetEnvironmentVariable(variable, null);
        await using var h = new RunnerHarness();
        await h.StartAsync();

        var (_, lacking) = await h.CallAsync(HttpMethod.Post, Route, ServerRole.Admin, new { connection = "erp" });
        Assert.False((bool)lacking!["ok"]!);
        Assert.Equal("connection", (string)lacking["step"]!);
        Assert.Contains("holds no connection 'erp'", (string)lacking["message"]!);

        Directory.CreateDirectory(Path.Combine(h.Directory, "connections"));
        File.WriteAllText(Path.Combine(h.Directory, "connections", "erp.yaml"),
            $"schema: connection/2\nname: erp\nengine: sqlserver\naddress: {{ host: sql01, database: Erp }}\nauth: {{ mode: sql, user: u, password_secret: 'env:{variable}' }}\n");
        var (_, unset) = await h.CallAsync(HttpMethod.Post, Route, ServerRole.Admin, new { connection = "erp" });
        Assert.False((bool)unset!["ok"]!);
        Assert.Equal("login", (string)unset["step"]!);
        Assert.Contains(variable, (string)unset["message"]!);

        var (refused, _) = await h.CallAsync(HttpMethod.Post, Route, ServerRole.Viewer, new { connection = "erp" });
        Assert.Equal(HttpStatusCode.Forbidden, refused);
    }

    [Fact]
    public async Task A_login_that_reads_two_databases_sees_both_and_the_connection_made_from_the_second_reads_its_tables()
    {
        var server = Environment.GetEnvironmentVariable("DBDATAKIT_TEST_SQLSERVER");
        if (string.IsNullOrWhiteSpace(server))
        {
            Assert.False(string.Equals(Environment.GetEnvironmentVariable("DBDATAKIT_TEST_REQUIRE_SQLSERVER"), "true", StringComparison.OrdinalIgnoreCase), "sqlserver is required");
            Assert.Skip("set DBDATAKIT_TEST_SQLSERVER to run on SQL Server");
            return;
        }

        var id = Guid.NewGuid().ToString("N")[..10];
        string first = $"conntest_a_{id}", second = $"conntest_b_{id}", login = $"conntest_{id}";
        var password = "Pw-" + Guid.NewGuid().ToString("N") + "!a1";
        var variable = $"DBDATAKIT_TEST_CONNTEST_{id}";
        Execute(server, "master", $"CREATE DATABASE [{first}];", $"CREATE DATABASE [{second}];", $"CREATE LOGIN [{login}] WITH PASSWORD = '{password}', CHECK_POLICY = OFF;");
        try
        {
            Execute(server, first, $"CREATE USER [{login}] FOR LOGIN [{login}];", $"ALTER ROLE db_datareader ADD MEMBER [{login}];");
            Execute(server, second, $"CREATE USER [{login}] FOR LOGIN [{login}];", $"ALTER ROLE db_datareader ADD MEMBER [{login}];", "CREATE TABLE dbo.budget_lines (id int NOT NULL PRIMARY KEY, amount decimal(12, 2) NOT NULL);");
            Environment.SetEnvironmentVariable(variable, password);

            await using var h = new RunnerHarness();
            await h.StartAsync();
            var source = new SqlConnectionStringBuilder(server).DataSource.Split(',');
            var port = source.Length > 1 ? $", port: {source[1]}" : "";
            string File(string name, string? database) =>
                $"schema: connection/2\nname: {name}\nengine: sqlserver\naddress: {{ host: {source[0]}{port}{(database is null ? "" : ", database: " + database)} }}\ntls: {{ encrypt: false, trust_server_certificate: true }}\nauth: {{ mode: sql, user: {login}, password_secret: 'env:{variable}' }}\n";
            Directory.CreateDirectory(Path.Combine(h.Directory, "connections"));

            // the server's connection, before a database is picked: Test lists both databases the login can open
            System.IO.File.WriteAllText(Path.Combine(h.Directory, "connections", "finance.yaml"), File("finance", null));
            var (status, listed) = await h.CallAsync(HttpMethod.Post, Route, ServerRole.Admin, new { connection = "finance" });
            Assert.Equal(HttpStatusCode.OK, status);
            Assert.True((bool)listed!["ok"]!, listed.ToJsonString());
            Assert.True((bool)listed["connected"]!);
            var databases = listed["databases"]!.AsArray().Select(d => (string)d!).ToList();
            Assert.Contains(first, databases);
            Assert.Contains(second, databases);
            Assert.DoesNotContain(password, listed.ToJsonString());

            // the connection made from the second database opens there and reads its tables
            var text = File("budget", second);
            System.IO.File.WriteAllText(Path.Combine(h.Directory, "connections", "budget.yaml"), text);
            var (_, budget) = await h.CallAsync(HttpMethod.Post, Route, ServerRole.Admin, new { connection = "budget" });
            Assert.True((bool)budget!["ok"]!, budget.ToJsonString());
            var definition = ConnectionDefinitionLoader.LoadConnectionOfAnyKind(text, "budget.yaml").Definition!;
            using var resolved = new ResolvedLogin(LoginRole.Default, AuthMode.Sql, "test") { UserName = login, Password = SecretValue.From(password) };
            await using var connection = await new SqlServerProvider().OpenAsync(new ConnectionContext { Definition = definition, Login = resolved });
            var tables = new List<string>();
            await foreach (var table in new SqlServerCatalogReader(connection).ListTablesAsync()) tables.Add(table.Name);
            Assert.Contains("budget_lines", tables);
        }
        finally
        {
            Environment.SetEnvironmentVariable(variable, null);
            SqlConnection.ClearAllPools();
            try
            {
                Execute(server, "master", $"ALTER DATABASE [{first}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{first}];",
                    $"ALTER DATABASE [{second}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{second}];", $"DROP LOGIN [{login}];");
            }
            catch (SqlException) { /* a test database left behind is dropped with the engine */ }
        }
    }

    private static void Execute(string server, string database, params string[] statements)
    {
        using var connection = new SqlConnection(new SqlConnectionStringBuilder(server) { InitialCatalog = database }.ConnectionString);
        connection.Open();
        foreach (var sql in statements)
        {
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            command.ExecuteNonQuery();
        }
    }
}
