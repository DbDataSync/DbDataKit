using System.Data.Common;

namespace DbDataKit.Testing.State;

/// <summary>
/// One state engine a test database is made on: everything that differs between PostgreSQL, SQL Server and SQLite when a test makes, reaches and
/// drops its own database. <see cref="TestStateDatabase"/> calls it and never names an engine itself, so another engine is one more class.
/// </summary>
public interface ITestStateEngine
{
    /// <summary>The name a run, a theory row or a test asks for: <c>postgres</c>, <c>sqlserver</c>, <c>sqlite</c>, or an older server such as <c>postgres16</c>.</summary>
    string Name { get; }

    /// <summary>The engine's id in the state layer (<see cref="DbDataKit.State.StateEngineIds"/>).</summary>
    string Id { get; }

    /// <summary>The engine as a product's <c>state:</c> section names it: <c>postgres</c>, <c>sqlserver</c> or <c>sqlite</c>.</summary>
    string Setting { get; }

    /// <summary>Whether the engine is a server that several processes and logins reach (not a file).</summary>
    bool IsServer { get; }

    /// <summary>Null when a database can be made here; otherwise why not and how to start the engine.</summary>
    string? Unavailable();

    /// <summary>Whether a test that asks for this engine fails, rather than skips, when the engine is unavailable.</summary>
    bool Required { get; }

    /// <summary>
    /// A new, empty database. With <paramref name="folder"/>, the database of a service's folder: for SQLite that is the folder's own
    /// <c>state.db</c>, which the service makes; for a server, a new database as without one.
    /// </summary>
    TestStateDatabase Create(string? folder);

    /// <summary>Drops the database, and clears the connection pool of that database alone.</summary>
    void Drop(TestStateDatabase database);

    /// <summary>A closed connection to the database, with the real password.</summary>
    DbConnection Connect(TestStateDatabase database);

    /// <summary>
    /// The connection string of <paramref name="database"/> with another database on the same server, another user or another password (each
    /// left as it is when null), with the real password unless one is given.
    /// </summary>
    string ConnectionWith(TestStateDatabase database, string? databaseName, string? user, string? password);

    /// <summary>Makes a login with <paramref name="password"/> that may connect to <paramref name="database"/>, holding no rights in it yet.</summary>
    void CreateLogin(TestStateDatabase database, string login, string password);

    /// <summary>Drops a login <see cref="CreateLogin"/> made, after the database is dropped.</summary>
    void DropLogin(TestStateDatabase database, string login);

    /// <summary>The server's address, the database and the login of <paramref name="database"/>; null on a file engine.</summary>
    TestStateLogin? Login(TestStateDatabase database);

    /// <summary>The query that counts the tables whose name is like <paramref name="like"/>, outside the engine's own catalogs.</summary>
    string CountTables(string like);
}

/// <summary>
/// Where a server test database is and how to log in to it, for a test that writes it into a file of another format (a <c>connection/1</c> file, a
/// data source of the Gateway) or hands the login to a program, without parsing a provider's connection string.
/// </summary>
/// <param name="Host">The server's host name or address.</param>
/// <param name="Port">The server's port; null for the engine's default.</param>
/// <param name="Database">The test database's name.</param>
/// <param name="User">The login's user name.</param>
/// <param name="Password">The login's password.</param>
public sealed record TestStateLogin(string Host, int? Port, string Database, string User, string Password)
{
    /// <summary>The server's address as SQL Server's <c>Server=</c> takes it: <c>host,port</c>, or the host alone.</summary>
    public string HostAndPort(char separator = ',') => Port is { } port ? $"{Host}{separator}{port}" : Host;
}
