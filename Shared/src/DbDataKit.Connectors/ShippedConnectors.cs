using DbDataKit.Connections.Api;
using DbDataKit.Connections.Api.Database;
using DbDataKit.Connections.Api.Files;
using DbDataKit.Connections.Api.Http;
using DbDataKit.Connections.DuckDb;
using DbDataKit.Connections.FlightSql;
using DbDataKit.Connections.Odbc;
using DbDataKit.Connections.MySql;
using DbDataKit.Connections.Oracle;
using DbDataKit.Connections.Postgres;
using DbDataKit.Connections.SqlServer;
using EngineNames = DbDataKit.Dialect.EngineNames;

namespace DbDataKit.Connectors;

/// <summary>A shipped connector: the connection kind or database engine it opens, and the connection APIs and versions it implements.</summary>
public sealed record ConnectorInfo(string Name, IReadOnlyList<ConnectionApiId> Apis);

/// <summary>The connectors that come with the suite and the connection APIs each implements.</summary>
public static class ShippedConnectors
{
    /// <summary>The database providers the database connector opens a connection with, by engine (<c>mariadb</c> is MySQL's).</summary>
    public static ProviderRegistry Databases { get; } = new ProviderRegistry()
        .Register(new SqlServerProvider())
        .Register(new PostgresProvider())
        .Register(new MySqlProvider(), EngineNames.MariaDb)
        .Register(new OracleProvider())
        .Register(new DuckDbProvider())
        .Register(new FlightSqlProvider())
        .Register(new OdbcProvider());

    public static IReadOnlyList<ConnectorInfo> All { get; } =
    [
        new(ConnectionKinds.Sftp, [FilesApi.Id]),
        new(ConnectionKinds.Scp, [FilesApi.Id]),
        new(ConnectionKinds.Ftps, [FilesApi.Id]),
        new(ConnectionKinds.Smb, [FilesApi.Id]),
        new(ConnectionKinds.S3, [FilesApi.Id]),
        new(ConnectionKinds.AzureBlob, [FilesApi.Id]),
        new(EngineNames.SqlServer, [DatabaseApi.Id]),
        new(EngineNames.Postgres, [DatabaseApi.Id]),
        new(EngineNames.MySql, [DatabaseApi.Id]),
        new(EngineNames.MariaDb, [DatabaseApi.Id]),
        new(EngineNames.Oracle, [DatabaseApi.Id]),
        new(EngineNames.DuckDb, [DatabaseApi.Id]),
        new(EngineNames.FlightSql, [DatabaseApi.Id]),
        new(EngineNames.Odbc, [DatabaseApi.Id]),
        new(ConnectionKinds.Http, [HttpApi.Id]),
    ];
}
