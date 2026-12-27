namespace DbDataKit.Metadata;

/// <summary>The statements that read the database settings checks name. SQL Server's take the database's name as the parameter <see cref="DatabaseParameter"/>.</summary>
public static class ServerSettingQueries
{
    /// <summary>The parameter of the SQL Server statements: the database asked about.</summary>
    public const string DatabaseParameter = "@database";

    /// <summary>A row when change tracking is on for the database.</summary>
    public const string ChangeTracking = "SELECT 1 FROM sys.change_tracking_databases WHERE database_id = DB_ID(@database);";

    /// <summary>Whether change data capture is on for the database.</summary>
    public const string ChangeDataCapture = "SELECT is_cdc_enabled FROM sys.databases WHERE database_id = DB_ID(@database);";

    /// <summary>The database's snapshot isolation state: 1 is on.</summary>
    public const string SnapshotIsolationState = "SELECT snapshot_isolation_state FROM sys.databases WHERE database_id = DB_ID(@database);";

    public const string WalLevel = "SELECT current_setting('wal_level');";

    /// <summary>Null on a server that predates the setting.</summary>
    public const string OutputPluginLibraries = "SELECT current_setting('output_plugin_libraries', true);";
}
