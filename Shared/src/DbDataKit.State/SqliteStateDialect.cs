using System.Data.Common;
using Microsoft.Data.Sqlite;

namespace DbDataKit.State;

/// <summary>
/// The default engine, and the only one that needs a retry loop.
/// <para>
/// Everything here is what the state store did before phase 63 gave it a choice of engine — the SQL
/// this renders is the SQL that was hand-written, so an existing SQLite state database is read and
/// written with the same statements as before.
/// </para>
/// </summary>
public sealed class SqliteStateDialect : StateDialect
{
    public static SqliteStateDialect Instance { get; } = new();

    private SqliteStateDialect() { }

    public override string Engine => StateEngineIds.Sqlite;

    public override string Parameter(string name) => $"${name}";

    public override DbConnection CreateConnection(string connectionString) => new SqliteConnection(connectionString);

    // Microsoft.Data.Sqlite matches on the sigil, so the bound name carries it.
    public override string ParameterName(string name) => $"${name}";

    public override string Limit(string parameterName) => $"LIMIT {Parameter(parameterName)}";

    public override string InsertOrIgnore(
        string table, string columns, string values, string? conflictTarget, string? conflictWhere = null) =>
        $"INSERT INTO {table} ({columns}) VALUES ({values}) " +
        $"ON CONFLICT{(conflictTarget is null ? "" : $" ({conflictTarget})")}" +
        $"{(conflictWhere is null ? "" : $" WHERE {conflictWhere}")} DO NOTHING;";

    public override string Upsert(
        string table, string columns, string values, string conflictTarget, string updates) =>
        $"INSERT INTO {table} AS existing ({columns}) VALUES ({values}) " +
        $"ON CONFLICT ({conflictTarget}) DO UPDATE SET {updates.Replace("EXCLUDED.", "excluded.").Replace("EXISTING.", "existing.")};";

    public override string IdentityKey(string column) => $"{column} INTEGER PRIMARY KEY AUTOINCREMENT";

    public override string Text => "TEXT";

    // SQLite's column types are advisory, so there is nothing to bound and no reason to pretend
    // otherwise. See StateDialect.Text for why the distinction exists at all.
    public override string KeyText => "TEXT";

    public override string Integer => "INTEGER";

    public override string Uuid => "TEXT";

    public override string Time => "TEXT";

    public override string Json => "TEXT";

    public override string Bool => "INTEGER";

    public override string Decimal => "TEXT";

    public override string Blob => "BLOB";

    public override int GetSchemaVersion(DbConnection connection)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "PRAGMA user_version;";
        return Convert.ToInt32(cmd.ExecuteScalar());
    }

    public override void SetSchemaVersion(DbConnection connection, int version)
    {
        // PRAGMA does not accept bound parameters for its value; `version` is internally controlled
        // (a migration index), never external input.
        using var cmd = connection.CreateCommand();
        cmd.CommandText = $"PRAGMA user_version = {version};";
        cmd.ExecuteNonQuery();
    }

    /// <summary>
    /// The settings of every connection to a state file: a 5-second busy timeout, the write-ahead log (WAL) and <c>synchronous = NORMAL</c>.
    /// <para>
    /// With the rollback journal, a reader holds a lock that keeps a writer from committing, and every commit flushes the journal and the file to
    /// disk. Each store call opens a connection of its own, so on Windows, where a flush takes tens of milliseconds, a server's loops and its API
    /// calls queue behind each other: on a GitHub Windows runner one store write took about 35 ms alone, and with four writers and two readers on
    /// one file a write waited up to 5 s and a read up to 1.3 s. In WAL mode readers and the writer do not block each other, and with
    /// <c>synchronous = NORMAL</c> a commit appends to the log without a flush (the log is flushed when its pages are copied into the file). The
    /// same load then waited at most about 0.35 s per write and 0.3 s per read. A crash of the program loses nothing; a power cut or a crash of
    /// the operating system can lose the last commits, never the file's consistency.
    /// </para>
    /// <para>
    /// The journal mode is stored in the file, so a file made with the rollback journal is switched the first time it is opened; a read-only
    /// connection leaves the file as it is. The processes that share a file in WAL mode share the log's index through the <c>-shm</c> file beside
    /// it, so they run on one machine, as the suite's services and the processes they start do.
    /// </para>
    /// </summary>
    public override void OnConnectionOpened(DbConnection connection)
    {
        using var pragma = connection.CreateCommand();
        pragma.CommandText = "PRAGMA busy_timeout = 5000;" + (IsReadOnly(connection) ? "" : " PRAGMA journal_mode = WAL;") + " PRAGMA synchronous = NORMAL;";
        pragma.ExecuteNonQuery();
    }

    private static bool IsReadOnly(DbConnection connection) =>
        new SqliteConnectionStringBuilder(connection.ConnectionString).Mode == SqliteOpenMode.ReadOnly;

    // SQLITE_BUSY = 5, SQLITE_LOCKED = 6. One writer holds a lock on the whole file and everyone else
    // is refused rather than queued, which is the entire reason this engine — and only this engine —
    // needs an application-level retry.
    public override bool ShouldRetry(Exception exception) =>
        exception is SqliteException { SqliteErrorCode: 5 or 6 };

    public override bool IsUniqueViolation(Exception exception) =>
        exception is SqliteException { SqliteErrorCode: 19, SqliteExtendedErrorCode: 1555 or 2067 };

    public override bool MigratesInOneTransaction => true;

    public override DbTransaction BeginMigrationTransaction(DbConnection connection) =>
        ((SqliteConnection)connection).BeginTransaction(deferred: false);

    /// <summary>
    /// Attaches the file of every namespace that has one, under the alias the layout gave it, with the main file's journal mode and
    /// <c>synchronous</c> (both are kept per file). A relative path is relative to the main file's directory.
    /// </summary>
    public override void OnConnectionOpened(DbConnection connection, StateLayout layout)
    {
        var main = Path.GetDirectoryName(Path.GetFullPath(connection.DataSource))!;
        foreach (var ns in layout.Namespaces.Where(n => n.File is not null).DistinctBy(n => n.Schema))
        {
            var path = Path.IsPathRooted(ns.File!) ? ns.File! : Path.Combine(main, ns.File!);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var cmd = connection.CreateCommand();
            cmd.CommandText = $"ATTACH DATABASE $path AS {ns.Schema}; PRAGMA {ns.Schema}.journal_mode = WAL; PRAGMA {ns.Schema}.synchronous = NORMAL;";
            var parameter = cmd.CreateParameter();
            parameter.ParameterName = "$path";
            parameter.Value = path;
            cmd.Parameters.Add(parameter);
            cmd.ExecuteNonQuery();
        }
    }

    public override bool TableExists(DbConnection connection, string qualifiedName)
    {
        // a table in an attached file is alias.name, and its catalogue is alias.sqlite_master
        var dot = qualifiedName.IndexOf('.', StringComparison.Ordinal);
        var catalogue = dot < 0 ? "sqlite_master" : qualifiedName[..dot] + ".sqlite_master";
        qualifiedName = dot < 0 ? qualifiedName : qualifiedName[(dot + 1)..];
        using var cmd = connection.CreateCommand();
        cmd.CommandText = $"SELECT 1 FROM {catalogue} WHERE type = 'table' AND name = $name;";
        var parameter = cmd.CreateParameter();
        parameter.ParameterName = "$name";
        parameter.Value = qualifiedName;
        cmd.Parameters.Add(parameter);
        return cmd.ExecuteScalar() is not null;
    }

    public override string? FindLegacySchemaVersion(DbConnection connection)
    {
        var version = GetSchemaVersion(connection);
        return version > 0 ? $"PRAGMA user_version is {version}" : null;
    }
}
