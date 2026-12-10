using System.Data.Common;

namespace DbDataKit.Testing.State;

/// <summary>
/// One state engine a test database is made on: everything that differs between PostgreSQL, SQL Server and SQLite when a test makes, reaches and
/// drops its own database. <see cref="TestStateDatabase"/> calls it and never names an engine itself, so another engine is one more class.
/// </summary>
public interface ITestStateEngine
{
    /// <summary>The name a run, a theory row or a test asks for: <c>postgres</c>, <c>mssql</c>, <c>sqlite</c>, or an older server such as <c>postgres16</c>.</summary>
    string Name { get; }

    /// <summary>The engine's id in the state layer (<see cref="DbDataKit.State.StateEngineIds"/>).</summary>
    string Id { get; }

    /// <summary>The engine as a product's <c>state:</c> section names it: <c>postgres</c>, <c>mssql</c> or <c>sqlite</c>.</summary>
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

    /// <summary>The query that counts the tables whose name is like <paramref name="like"/>, outside the engine's own catalogs.</summary>
    string CountTables(string like);
}
