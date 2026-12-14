using System.Data.Common;
using Microsoft.Data.SqlClient;
using Npgsql;

namespace DbDataSync.Cli.Tests;

/// <summary>
/// The state database of a runner a test starts: a new database on the run's PostgreSQL (<c>DBDATAKIT_TEST_POSTGRES</c>) or, without one, its SQL Server
/// (<c>DBDATAKIT_TEST_MSSQL</c>, as <c>testenv/testenv.sh env dbdatasync</c> names it, or <c>DBDATAKIT_TEST_SQLSERVER</c>), because a runner's state is on one of them. <see cref="Settings"/> names it with the password as a reference to a
/// process variable, so the settings hold no password; <see cref="Dispose"/> drops the database. With neither variable set the test fails, naming them.
/// </summary>
internal sealed class RunnerStateDatabase : IDisposable
{
    private readonly string _admin;
    private readonly string _name = $"dds_runner_{Guid.NewGuid():N}";
    private readonly string _passwordVariable = "DDS_RUNNER_STATE_PW_" + Guid.NewGuid().ToString("N")[..8];
    private readonly bool _sqlServer;

    private RunnerStateDatabase(bool sqlServer, string admin)
    {
        _sqlServer = sqlServer;
        _admin = admin;
        Run(admin, sqlServer ? $"CREATE DATABASE [{_name}];" : $"CREATE DATABASE \"{_name}\";");
        string password, connection;
        if (sqlServer)
        {
            var builder = new SqlConnectionStringBuilder(admin) { InitialCatalog = _name };
            password = builder.Password;
            builder.Password = "env:" + _passwordVariable;
            connection = builder.ConnectionString;
        }
        else
        {
            var builder = new NpgsqlConnectionStringBuilder(admin) { Database = _name };
            password = builder.Password ?? "";
            builder.Password = "env:" + _passwordVariable;
            connection = builder.ConnectionString;
        }

        // the runner resolves the reference from the process's environment
        Environment.SetEnvironmentVariable(_passwordVariable, password);
        Settings = new StateSettings(sqlServer ? StateEngineIds.SqlServer : StateEngineIds.Postgres, connection);
    }

    /// <summary>The runner's <c>state:</c> settings.</summary>
    public StateSettings Settings { get; }

    public static RunnerStateDatabase Create()
    {
        if (Environment.GetEnvironmentVariable("DBDATAKIT_TEST_POSTGRES") is { Length: > 0 } postgres) return new RunnerStateDatabase(false, postgres);
        foreach (var variable in new[] { "DBDATAKIT_TEST_MSSQL", "DBDATAKIT_TEST_SQLSERVER" })
            if (Environment.GetEnvironmentVariable(variable) is { Length: > 0 } sqlServer) return new RunnerStateDatabase(true, sqlServer);
        throw new InvalidOperationException("A runner keeps its state on PostgreSQL or SQL Server: set DBDATAKIT_TEST_POSTGRES, DBDATAKIT_TEST_MSSQL or DBDATAKIT_TEST_SQLSERVER (eval \"$(testenv/testenv.sh env dbdatakit)\" after testenv/testenv.sh up postgres).");
    }

    private void Run(string connectionString, string sql)
    {
        using DbConnection connection = _sqlServer ? new SqlConnection(connectionString) : new NpgsqlConnection(connectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    public void Dispose()
    {
        if (_sqlServer) SqlConnection.ClearAllPools(); else NpgsqlConnection.ClearAllPools();
        try { Run(_admin, _sqlServer ? $"ALTER DATABASE [{_name}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{_name}];" : $"DROP DATABASE IF EXISTS \"{_name}\" WITH (FORCE);"); }
        catch (DbException) { /* a database left behind on a test engine is dropped with the engine's container */ }
        Environment.SetEnvironmentVariable(_passwordVariable, null);
    }
}
