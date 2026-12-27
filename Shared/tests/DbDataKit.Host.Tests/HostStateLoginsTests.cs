using Microsoft.Data.SqlClient;
using Npgsql;
using EngineNames = DbDataKit.Dialect.EngineNames;

namespace DbDataKit.Host.Tests;

/// <summary>
/// The services' logins an administrator's login makes on an external server: the login signs in with the password it was given and may make its own
/// schemas in the state database, and a password set again replaces the one before. The tests run against the suite's test engines
/// (<c>DBDATAKIT_TEST_POSTGRES</c>, <c>DBDATAKIT_TEST_SQLSERVER</c>) and skip without them.
/// </summary>
public sealed class HostStateLoginsTests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact(Timeout = HostTestTimeouts.Ordinary)]
    public async Task On_PostgreSQL_an_administrator_s_login_makes_a_service_s_login_that_makes_its_own_schemas()
    {
        var admin = Environment.GetEnvironmentVariable("DBDATAKIT_TEST_POSTGRES");
        if (string.IsNullOrEmpty(admin)) Assert.Skip("DBDATAKIT_TEST_POSTGRES names no PostgreSQL server");
        var builder = new NpgsqlConnectionStringBuilder(admin);
        var database = "dbdatakit_logins_" + Guid.NewGuid().ToString("N")[..8];
        var login = database + "_runner";
        // the server and the database, as the host's settings name them: no login and no password
        var state = new HostStateDatabase(EngineNames.Postgres, $"Host={builder.Host};Port={builder.Port};Database={database}");
        var logins = StateLogins.OnServer(state, new HostAdminLogin(builder.Username!, builder.Password!));
        var missing = await Assert.ThrowsAsync<InvalidOperationException>(() => logins.SetPasswordAsync(login, HostStateServer.NewPassword(), Cancel));
        Assert.Contains($"The state database {database} is not on the server", missing.Message);
        await Pg(admin, $"CREATE DATABASE {database}");
        try
        {
            Assert.False(await logins.ExistsAsync(login, Cancel));
            var first = HostStateServer.NewPassword();
            await logins.SetPasswordAsync(login, first, Cancel);
            Assert.True(await logins.ExistsAsync(login, Cancel));

            // the login signs in with its password and makes a schema of its own, which it owns
            var asLogin = new NpgsqlConnectionStringBuilder(admin) { Database = database, Username = login, Password = first, Pooling = false }.ConnectionString;
            await Pg(asLogin, $"CREATE SCHEMA {login}_registry", $"CREATE TABLE {login}_registry.t (id int)");
            Assert.Equal(login, await PgScalar(new NpgsqlConnectionStringBuilder(admin) { Database = database }.ConnectionString, $"SELECT pg_get_userbyid(nspowner) FROM pg_namespace WHERE nspname = '{login}_registry'"));

            // a password set again replaces the one before, and the login keeps its schemas
            var second = HostStateServer.NewPassword();
            await logins.SetPasswordAsync(login, second, Cancel);
            await Assert.ThrowsAsync<PostgresException>(() => Pg(asLogin, "SELECT 1"));
            await Pg(new NpgsqlConnectionStringBuilder(asLogin) { Password = second }.ConnectionString, $"INSERT INTO {login}_registry.t VALUES (1)");
        }
        finally
        {
            await Pg(admin, $"DROP DATABASE IF EXISTS {database} WITH (FORCE)", $"DROP ROLE IF EXISTS {login}");
        }
    }

    [Fact(Timeout = HostTestTimeouts.Ordinary)]
    public async Task On_SQL_Server_an_administrator_s_login_makes_a_service_s_login_and_user_that_make_their_own_schemas()
    {
        var admin = Environment.GetEnvironmentVariable("DBDATAKIT_TEST_SQLSERVER");
        if (string.IsNullOrEmpty(admin)) Assert.Skip("DBDATAKIT_TEST_SQLSERVER names no SQL Server");
        var builder = new SqlConnectionStringBuilder(admin) { Pooling = false };
        var database = "dbdatakit_logins_" + Guid.NewGuid().ToString("N")[..8];
        var login = database + "_runner";
        var state = new HostStateDatabase(EngineNames.SqlServer, $"Server={builder.DataSource};Database={database};TrustServerCertificate=true");
        var logins = StateLogins.OnServer(state, new HostAdminLogin(builder.UserID, builder.Password));
        var missing = await Assert.ThrowsAsync<InvalidOperationException>(() => logins.SetPasswordAsync(login, HostStateServer.NewPassword(), Cancel));
        Assert.Contains($"The state database {database} is not on {StateWayBackLimits.SqlServer}", missing.Message);
        await MsSql(builder.ConnectionString, $"CREATE DATABASE [{database}]");
        try
        {
            Assert.False(await logins.ExistsAsync(login, Cancel));
            var first = HostStateServer.NewPassword();
            await logins.SetPasswordAsync(login, first, Cancel);
            Assert.True(await logins.ExistsAsync(login, Cancel));

            var asLogin = new SqlConnectionStringBuilder(builder.ConnectionString) { InitialCatalog = database, UserID = login, Password = first }.ConnectionString;
            await MsSql(asLogin, $"EXEC('CREATE SCHEMA [{login}_registry]'); CREATE TABLE [{login}_registry].t (id int)");
            Assert.Equal(login, await MsScalar(new SqlConnectionStringBuilder(builder.ConnectionString) { InitialCatalog = database }.ConnectionString,
                $"SELECT p.name FROM sys.schemas s JOIN sys.database_principals p ON p.principal_id = s.principal_id WHERE s.name = '{login}_registry'"));

            // a password set again replaces the one before; the user stays mapped to the login
            var second = HostStateServer.NewPassword();
            await logins.SetPasswordAsync(login, second, Cancel);
            await Assert.ThrowsAsync<SqlException>(() => MsSql(asLogin, "SELECT 1"));
            await MsSql(new SqlConnectionStringBuilder(asLogin) { Password = second }.ConnectionString, $"INSERT INTO [{login}_registry].t VALUES (1)");
        }
        finally
        {
            await MsSql(builder.ConnectionString, $"IF DB_ID('{database}') IS NOT NULL BEGIN ALTER DATABASE [{database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{database}] END");
            await MsSql(builder.ConnectionString, $"IF SUSER_ID('{login}') IS NOT NULL DROP LOGIN [{login}]");
        }
    }

    [Fact]
    public void A_new_password_has_an_upper_case_and_a_lower_case_letter_and_a_digit_and_needs_no_quoting()
    {
        for (var i = 0; i < 200; i++)
        {
            var password = HostStateServer.NewPassword();
            Assert.Matches("^[A-Za-z0-9_-]{43}$", password);
            Assert.Contains(password, char.IsAsciiLetterUpper);
            Assert.Contains(password, char.IsAsciiLetterLower);
            Assert.Contains(password, char.IsAsciiDigit);
        }
    }

    private static async Task Pg(string connection, params string[] statements)
    {
        await using var db = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(connection) { Pooling = false }.ConnectionString);
        await db.OpenAsync(Cancel);
        foreach (var statement in statements)
        {
            await using var command = new NpgsqlCommand(statement, db);
            await command.ExecuteNonQueryAsync(Cancel);
        }
    }

    private static async Task<string?> PgScalar(string connection, string query)
    {
        await using var db = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(connection) { Pooling = false }.ConnectionString);
        await db.OpenAsync(Cancel);
        await using var command = new NpgsqlCommand(query, db);
        return Convert.ToString(await command.ExecuteScalarAsync(Cancel), System.Globalization.CultureInfo.InvariantCulture);
    }

    private static async Task MsSql(string connection, string statement)
    {
        await using var db = new SqlConnection(new SqlConnectionStringBuilder(connection) { Pooling = false }.ConnectionString);
        await db.OpenAsync(Cancel);
        await using var command = new SqlCommand(statement, db);
        await command.ExecuteNonQueryAsync(Cancel);
    }

    private static async Task<string?> MsScalar(string connection, string query)
    {
        await using var db = new SqlConnection(new SqlConnectionStringBuilder(connection) { Pooling = false }.ConnectionString);
        await db.OpenAsync(Cancel);
        await using var command = new SqlCommand(query, db);
        return Convert.ToString(await command.ExecuteScalarAsync(Cancel), System.Globalization.CultureInfo.InvariantCulture);
    }
}
