using Xunit;
using DbDataKit.Build.Commands;
using EngineNames = DbDataKit.Dialect.EngineNames;

namespace DbDataBuild.Tests.Conformance;

/// <summary>
/// Environment variables that point the conformance suite at throwaway local engines. `testenv/testenv.sh up` starts them and `testenv/testenv.sh env dbdatabuild` prints
/// the exports. Without them the tests are reported as skipped, with this reason; they are never silently passed.
/// </summary>
public static class EngineEnv
{
    public const string SqlServer = "DBDATAKIT_TEST_MSSQL";
    public const string SqlServer2025 = "DBDATAKIT_TEST_MSSQL2025";
    public const string Postgres = "DBDATAKIT_TEST_POSTGRES";
    public const string Oracle = "DBDATAKIT_TEST_ORACLE_KV";
    public const string Spark = "DBDATAKIT_TEST_SPARK";
    public const string BigQuery = "DBDATAKIT_TEST_BIGQUERY";

    public static string? Get(string name) => Environment.GetEnvironmentVariable(name) is { Length: > 0 } v ? v : null;

    /// <summary>Creates the engine for a test, or skips the test (visibly) when it is not configured.</summary>
    public static Engine Require(string engine)
    {
        var variable = engine == EngineNames.SqlServer ? SqlServer : Postgres;
        Skip.If(Get(variable) == null, $"Set {variable} to a connection string for a local throwaway {engine} (run testenv/testenv.sh up mssql postgres).");
        return engine == EngineNames.SqlServer ? new SqlServerEngine() : new PostgresEngine();
    }

    /// <summary>
    /// The engine for a dialect probe: the two the whole tool runs on, or one of the engines that are only probed (Oracle, Spark SQL, the BigQuery emulator). A test is skipped, visibly, when the engine is not running.
    /// </summary>
    public static IProbeEngine RequireProbe(string engine)
    {
        var variable = engine switch { EngineNames.SqlServer => SqlServer, "sqlserver2025" or "sqlserver2025-160" => SqlServer2025, EngineNames.Postgres => Postgres, EngineNames.Oracle => Oracle, "spark" => Spark, "bigquery" => BigQuery, _ => throw new ArgumentException($"Unknown engine `{engine}`.") };
        Skip.If(Get(variable) == null, $"Set {variable} to a connection for a local throwaway {engine} (run testenv/testenv.sh up {engine}).");
        return engine switch
        {
            EngineNames.SqlServer => new SqlServerEngine(version: 16),
            "sqlserver2025" => new SqlServerEngine(SqlServer2025, 170, "sqlserver2025", 17),                    // a 2025 server at its own level: the T-SQL of version 17
            "sqlserver2025-160" => new SqlServerEngine(SqlServer2025, 160, "sqlserver2025-160", 16),           // the same server with the database at the level of 2022: what version 16 means
            EngineNames.Postgres => new PostgresEngine(),
            EngineNames.Oracle => new OracleProbeEngine(Get(variable)!),
            "spark" => new SparkProbeEngine(Get(variable)!),
            _ => new BigQueryProbeEngine(Get(variable)!),
        };
    }
}
