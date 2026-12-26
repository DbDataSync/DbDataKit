using System.Security.Cryptography;
using Microsoft.Data.SqlClient;
using EngineNames = DbDataKit.Dialect.EngineNames;

namespace DbDataKit.Host;

/// <summary>
/// The services' logins on a state database, made and given their passwords by the host through a login that may make logins: the state container's
/// superuser, or an administrator's login on an external server given for one command (<see cref="HostAdminLogin"/>). A login gets the right to
/// make its own schemas in the state database and nothing more, so each service owns the schemas it makes and no other. Failures are
/// <see cref="InvalidOperationException"/>s that name the statement or the sign-in that failed.
/// Design: docs/host-service.md#the-state-database
/// </summary>
public interface IStateLogins
{
    /// <summary>The database the logins make their schemas in.</summary>
    string Database { get; }

    /// <summary>Whether the login is on the server.</summary>
    Task<bool> ExistsAsync(string login, CancellationToken cancel);

    /// <summary>
    /// Makes the login when it is missing, sets its password, and lets it make its schemas in <see cref="Database"/>. The password is set whatever
    /// the login had before, so the login and the service's store can be given the same one.
    /// </summary>
    Task SetPasswordAsync(string login, string password, CancellationToken cancel);
}

/// <summary>Picks the logins of a state database by its engine.</summary>
public static class StateLogins
{
    /// <summary>
    /// The logins on the external server <paramref name="state"/> names, through the administrator's login <paramref name="admin"/>: on PostgreSQL
    /// it may make roles (<c>CREATEROLE</c>) and grant on the state database, or is a superuser; on SQL Server it may make logins (<c>securityadmin</c>)
    /// and users in the state database (<c>db_owner</c> or <c>db_securityadmin</c> and <c>db_accessadmin</c> there).
    /// </summary>
    public static IStateLogins OnServer(HostStateDatabase state, HostAdminLogin admin) =>
        state.Engine == EngineNames.SqlServer
            ? new SqlServerLogins(state.Connection, admin)
            : new PostgresLogins(new NpgsqlAdmin(state.Connection, admin), HostStateServer.DatabaseOf(state.Connection));
}

/// <summary>
/// The logins on PostgreSQL. A password is set as its SCRAM verifier (<see cref="HostStateServer.ScramVerifier"/>), so the password itself never
/// reaches the server or its log.
/// </summary>
/// <param name="sql">Runs the statements as a login that may make roles, connected to the server's <c>postgres</c> database.</param>
/// <param name="database">The state database.</param>
public sealed class PostgresLogins(IPostgresAdmin sql, string database) : IStateLogins
{
    public string Database => database;

    public async Task<bool> ExistsAsync(string login, CancellationToken cancel) =>
        (await sql.QueryAsync($"SELECT 'present' FROM pg_roles WHERE rolname = {Text(login)}", cancel)).Contains("present");

    public async Task SetPasswordAsync(string login, string password, CancellationToken cancel)
    {
        if ((await sql.QueryAsync($"SELECT 'present' FROM pg_database WHERE datname = {Text(database)}", cancel)).Count == 0)
            throw new InvalidOperationException($"The state database {database} is not on the server; make it there first, then make the logins again.");
        var verifier = HostStateServer.ScramVerifier(password, RandomNumberGenerator.GetBytes(16));
        // the login is made only when it is missing; its password is set either way
        await sql.ExecuteAsync([
            $"DO $$ BEGIN IF NOT EXISTS (SELECT FROM pg_roles WHERE rolname = {Text(login)}) THEN CREATE ROLE {Id(login)} LOGIN; END IF; END $$",
            $"ALTER ROLE {Id(login)} LOGIN PASSWORD {Text(verifier)}",
            $"GRANT CREATE ON DATABASE {Id(database)} TO {Id(login)}",
        ], cancel);
    }

    /// <summary>A name as PostgreSQL reads it: as it is when it is a plain lower-case identifier, quoted otherwise.</summary>
    public static string Id(string name) =>
        name.Length > 0 && name.All(c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '_') && !char.IsAsciiDigit(name[0])
            ? name
            : "\"" + name.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";

    private static string Text(string value) => "'" + value.Replace("'", "''", StringComparison.Ordinal) + "'";
}

/// <summary>
/// The logins on SQL Server: a login with its password (<c>CREATE LOGIN</c>, or <c>ALTER LOGIN</c> when it is there), and its user in the state
/// database with the rights to make its schemas and tables, the statements <see cref="HostStateServer.Grants"/> prints for an administrator. A user
/// that is there already is mapped to the login again, so a login made again keeps its user.
/// </summary>
/// <param name="connection">The host's state connection: the server and the database, with no login and no password.</param>
/// <param name="admin">The administrator's login.</param>
public sealed class SqlServerLogins(string connection, HostAdminLogin admin) : IStateLogins
{
    public string Database { get; } = HostStateServer.DatabaseOf(connection);

    public async Task<bool> ExistsAsync(string login, CancellationToken cancel)
    {
        await using var db = await OpenAsync("master", cancel);
        await using var command = new SqlCommand("SELECT count(*) FROM sys.server_principals WHERE name = @login", db);
        command.Parameters.AddWithValue("@login", login);
        return Convert.ToInt32(await command.ExecuteScalarAsync(cancel), System.Globalization.CultureInfo.InvariantCulture) > 0;
    }

    public async Task SetPasswordAsync(string login, string password, CancellationToken cancel)
    {
        await using (var master = await OpenAsync("master", cancel))
        {
            await using var check = new SqlCommand("SELECT DB_ID(@db)", master);
            check.Parameters.AddWithValue("@db", Database);
            if (await check.ExecuteScalarAsync(cancel) is null or DBNull)
                throw new InvalidOperationException($"The state database {Database} is not on {StateWayBackLimits.SqlServer}; make it there first, then make the logins again.");
            var exists = await ExistsAsync(login, cancel);
            await ExecuteAsync(master, $"{(exists ? "ALTER" : "CREATE")} LOGIN {Id(login)} WITH PASSWORD = {Text(password)}", $"{(exists ? "ALTER" : "CREATE")} LOGIN {Id(login)} WITH PASSWORD = N'...'", cancel);
        }
        await using var db = await OpenAsync(Database, cancel);
        await ExecuteAsync(db, $"IF USER_ID({Text(login)}) IS NULL CREATE USER {Id(login)} FOR LOGIN {Id(login)} ELSE ALTER USER {Id(login)} WITH LOGIN = {Id(login)}", null, cancel);
        foreach (var grant in HostStateServer.SqlServerGrants(login)) await ExecuteAsync(db, grant, null, cancel);
    }

    private async Task<SqlConnection> OpenAsync(string catalog, CancellationToken cancel)
    {
        var db = new SqlConnection(new SqlConnectionStringBuilder(connection)
        {
            InitialCatalog = catalog,
            UserID = admin.Login,
            Password = admin.Password,
            Pooling = false,
        }.ConnectionString);
        try
        {
            await db.OpenAsync(cancel);
            return db;
        }
        catch (SqlException e)
        {
            await db.DisposeAsync();
            throw new InvalidOperationException($"The host could not sign in to {StateWayBackLimits.StateServer} as {admin.Login}: {e.Message}", e);
        }
    }

    // runs one statement; `shown` is the statement as a message may name it, without the password
    private static async Task ExecuteAsync(SqlConnection db, string statement, string? shown, CancellationToken cancel)
    {
        await using var command = new SqlCommand(statement, db);
        try
        {
            await command.ExecuteNonQueryAsync(cancel);
        }
        catch (SqlException e)
        {
            throw new InvalidOperationException($"The SQL Server refused `{shown ?? statement}`: {e.Message}", e);
        }
    }

    private static string Id(string name) => "[" + name.Replace("]", "]]", StringComparison.Ordinal) + "]";

    private static string Text(string value) => "N'" + value.Replace("'", "''", StringComparison.Ordinal) + "'";
}
