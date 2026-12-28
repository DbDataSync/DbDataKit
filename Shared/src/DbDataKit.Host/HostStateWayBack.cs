using System.Text;
using Microsoft.Data.SqlClient;
using Npgsql;
using PostgresDefaults = DbDataKit.Dialect.PostgresDefaults;

namespace DbDataKit.Host;

/// <summary>
/// The way back of the services' state database before an upgrade: what the state looked like before the new images' first start, kept on the
/// database server, and put back by a rollback. On SQL Server it is a database snapshot of the database; on PostgreSQL, which has no snapshot, a copy
/// of the database made from it as a template. Every service of the machine keeps its schemas in that one database, so the way back covers them all,
/// and the host takes it only with every service stopped.
/// Design: docs/host-service.md#the-way-back
/// </summary>
public interface IStateWayBack
{
    /// <summary>What the way back is, for the host's record and its messages: <c>postgres-copy</c> or <c>mssql-snapshot</c>.</summary>
    string Kind { get; }

    /// <summary>The database the services keep their state in.</summary>
    string Database { get; }

    /// <summary>The database that holds the way back: the copy, or the snapshot.</summary>
    string Copy { get; }

    /// <summary>Takes the way back, replacing one an earlier upgrade left.</summary>
    Task TakeAsync(CancellationToken cancel);

    /// <summary>Puts the database back as it was when the way back was taken, then drops the way back.</summary>
    Task RestoreAsync(CancellationToken cancel);

    /// <summary>Drops the way back, when there is one.</summary>
    Task DropAsync(CancellationToken cancel);
}

/// <summary>
/// How long a statement of the way back may run and wait. A copy, a snapshot or a revert of a large database takes minutes, so a statement gets
/// <see cref="Statement"/>; a statement that waits for a lock another session holds waits <see cref="LockWait"/> and then fails, naming the
/// statement, rather than holding the upgrade or the rollback for that long.
/// Design: docs/host-service.md#the-way-back
/// </summary>
public static class StateWayBackLimits
{
    /// <summary>The longest one statement of the way back runs.</summary>
    public static readonly TimeSpan Statement = TimeSpan.FromMinutes(30);

    /// <summary>The longest one statement of the way back waits for a lock another session holds.</summary>
    public static readonly TimeSpan LockWait = TimeSpan.FromSeconds(60);

    /// <summary>How a message names a PostgreSQL state server, the host's own container or an external one.</summary>
    public const string StateServer = "the state server";

    /// <summary>How a message names an external SQL Server that keeps the state database.</summary>
    public const string SqlServer = "the SQL Server";

    /// <summary>The message of a statement that waited <paramref name="wait"/> for a lock another session of <paramref name="server"/> holds.</summary>
    internal static string LockWaitMessage(string statement, TimeSpan wait, string server) =>
        $"`{Shown(statement)}` waited more than {wait.TotalSeconds:0} seconds for a lock another session of {server} holds; end that session, then try again.";

    /// <summary>The message of a statement that ran past <see cref="Statement"/> on <paramref name="server"/>.</summary>
    internal static string StatementTimeMessage(string statement, string server) =>
        $"`{Shown(statement)}` did not finish within {Statement.TotalMinutes:0} minutes on {server}.";

    /// <summary>A statement as a message names it: a password or its verifier is left out.</summary>
    internal static string Shown(string statement) =>
        System.Text.RegularExpressions.Regex.Replace(statement, @"PASSWORD\s+'[^']*'", "PASSWORD '...'", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
}

/// <summary>
/// An administrator's login on an external state server, which the host needs to take and restore a way back there. Its password is read from
/// standard input for one command and kept nowhere.
/// </summary>
/// <param name="Login">The login's name.</param>
/// <param name="Password">Its password.</param>
public sealed record HostAdminLogin(string Login, string Password)
{
    /// <summary>The login's name alone, so the password never reaches a log or a message.</summary>
    public override string ToString() => Login;
}

/// <summary>
/// The way back on PostgreSQL: <c>CREATE DATABASE &lt;database&gt;_before_upgrade TEMPLATE &lt;database&gt;</c>, closed to every login. A rollback renames
/// the database aside, renames the copy into its place, gives it the owner and the rights the database had (a copy made from a template takes
/// neither), and drops the database the new images had changed.
/// </summary>
/// <param name="sql">Runs the statements as an administrator, connected to the server's <c>postgres</c> database.</param>
/// <param name="database">The database the services keep their state in.</param>
public sealed class PostgresWayBack(IPostgresAdmin sql, string database) : IStateWayBack
{
    public string Kind => "postgres-copy";

    public string Database => database;

    public string Copy => database + "_before_upgrade";

    private string Aside => database + "_after_upgrade";

    public async Task TakeAsync(CancellationToken cancel)
    {
        // a copy needs the database to have no session; every service is stopped, and a session left over from a stopped one is ended
        await sql.ExecuteAsync([Terminate(database), $"DROP DATABASE IF EXISTS {Id(Copy)}", $"CREATE DATABASE {Id(Copy)} TEMPLATE {Id(database)}",
            $"REVOKE ALL ON DATABASE {Id(Copy)} FROM PUBLIC"], cancel);
    }

    public async Task RestoreAsync(CancellationToken cancel)
    {
        if (!await ExistsAsync(Copy, cancel))
            throw new HostUpgradeException($"The way back of the state database {database}, the database {Copy}, is not on the server; the host cannot roll back its state.");
        var owner = (await sql.QueryAsync($"SELECT quote_ident(pg_get_userbyid(datdba)) FROM pg_database WHERE datname = {Text(database)}", cancel)).SingleOrDefault()
            ?? throw new HostUpgradeException($"The state database {database} is not on the server.");
        // the rights on the database, as statements; none when it has the default rights, which a GRANT to PUBLIC then gives back
        var defaults = (await sql.QueryAsync($"SELECT datacl IS NULL FROM pg_database WHERE datname = {Text(database)}", cancel)).Single() == "t";
        var grants = await sql.QueryAsync(
            $"SELECT format('GRANT %s ON DATABASE %I TO %s', a.privilege_type, {Text(database)}, CASE WHEN a.grantee = 0 THEN 'PUBLIC' ELSE quote_ident(pg_get_userbyid(a.grantee)) END) " +
            $"FROM pg_database d, aclexplode(d.datacl) a WHERE d.datname = {Text(database)}", cancel);
        await sql.ExecuteAsync([$"DROP DATABASE IF EXISTS {Id(Aside)}", Terminate(database), $"ALTER DATABASE {Id(database)} RENAME TO {Id(Aside)}"], cancel);
        await sql.ExecuteAsync([$"ALTER DATABASE {Id(Copy)} RENAME TO {Id(database)}", $"ALTER DATABASE {Id(database)} OWNER TO {owner}",
            $"REVOKE ALL ON DATABASE {Id(database)} FROM PUBLIC", .. defaults ? [$"GRANT CONNECT, TEMPORARY ON DATABASE {Id(database)} TO PUBLIC"] : grants,
            $"DROP DATABASE {Id(Aside)}"], cancel);
    }

    public Task DropAsync(CancellationToken cancel) => sql.ExecuteAsync([$"DROP DATABASE IF EXISTS {Id(Copy)}"], cancel);

    private async Task<bool> ExistsAsync(string name, CancellationToken cancel) =>
        (await sql.QueryAsync($"SELECT 1 FROM pg_database WHERE datname = {Text(name)}", cancel)).Count > 0;

    private static string Terminate(string name) =>
        $"SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = {Text(name)} AND pid <> pg_backend_pid()";

    private static string Id(string name) => "\"" + name.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";

    private static string Text(string value) => "'" + value.Replace("'", "''", StringComparison.Ordinal) + "'";
}

/// <summary>Runs SQL on a PostgreSQL server as an administrator, connected to its <c>postgres</c> database, one statement at a time.</summary>
public interface IPostgresAdmin
{
    /// <summary>Runs each statement on its own, outside a transaction, stopping at the first that fails.</summary>
    Task ExecuteAsync(IReadOnlyList<string> statements, CancellationToken cancel);

    /// <summary>The first column of each row the query returns, as text (<c>t</c> and <c>f</c> for a boolean).</summary>
    Task<IReadOnlyList<string>> QueryAsync(string query, CancellationToken cancel);
}

/// <summary>
/// The state container's superuser: <c>psql</c> run in the container as its own account over the container's socket, with the statements on standard
/// input. It needs no password. A statement that waits for a lock or runs past the way back's limits (<see cref="StateWayBackLimits"/>) fails with
/// the message <see cref="NpgsqlAdmin"/> gives, naming the statement: psql reads its input as a file (<c>-f -</c>), so an error names the line the
/// failing statement ends on, and verbose errors carry PostgreSQL's error code.
/// </summary>
public sealed partial class PsqlInContainer(IServiceContainers platform, string container) : IPostgresAdmin
{
    // PostgreSQL's error codes for a lock wait that ran out (lock_not_available) and for a statement that was cancelled (query_canceled), which
    // a statement timeout and a cancel from another session both give
    private const string LockNotAvailable = "55P03";
    private const string QueryCanceled = "57014";

    public async Task ExecuteAsync(IReadOnlyList<string> statements, CancellationToken cancel)
    {
        var result = await RunAsync([], Limits + string.Concat(statements.Select(s => s + ";\n")), cancel);
        if (result.ExitCode != 0) throw Failure(result, statements);
    }

    public async Task<IReadOnlyList<string>> QueryAsync(string query, CancellationToken cancel)
    {
        var result = await RunAsync(["-tA"], Limits + query + ";\n", cancel);
        if (result.ExitCode != 0) throw Failure(result, [query]);
        return result.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    /// <summary>The session's limits (<see cref="StateWayBackLimits"/>), set before the statements on the same standard input.</summary>
    internal static readonly string Limits =
        $"SET statement_timeout = '{(int)StateWayBackLimits.Statement.TotalSeconds}s';\nSET lock_timeout = '{(int)StateWayBackLimits.LockWait.TotalSeconds}s';\n";

    // psql's failure as the host reports it: a lock wait or a statement timeout names the statement, with psql's own output as the inner error;
    // any other failure gives psql's output
    private static HostUpgradeException Failure((int ExitCode, string Stdout, string Stderr) result, IReadOnlyList<string> statements)
    {
        var output = new HostUpgradeException($"psql in the state container exited with {result.ExitCode}: {(result.Stderr + " " + result.Stdout).Trim()}");
        var error = PsqlError().Match(result.Stderr);
        if (!error.Success || StatementEndingOn(int.Parse(error.Groups["line"].Value, System.Globalization.CultureInfo.InvariantCulture), statements) is not { } statement)
            return output;
        return error.Groups["code"].Value switch
        {
            LockNotAvailable => new HostUpgradeException(StateWayBackLimits.LockWaitMessage(statement, StateWayBackLimits.LockWait, StateWayBackLimits.StateServer), output),
            QueryCanceled when error.Groups["text"].Value.Contains("statement timeout", StringComparison.Ordinal) =>
                new HostUpgradeException(StateWayBackLimits.StatementTimeMessage(statement, StateWayBackLimits.StateServer), output),
            _ => output,
        };
    }

    // the statement whose closing ';' is on the line psql names: the limits' lines come first, then each statement ends on a line of its own
    private static string? StatementEndingOn(int line, IReadOnlyList<string> statements)
    {
        var end = Limits.Count(c => c == '\n');
        foreach (var statement in statements)
        {
            end += statement.Count(c => c == '\n') + 1;
            if (line == end) return statement;
        }
        return null;
    }

    // an error as psql prints it for input read as a file, with VERBOSITY=verbose: psql:<stdin>:12: ERROR:  55P03: canceling statement due to lock timeout
    [System.Text.RegularExpressions.GeneratedRegex(@"^psql:<stdin>:(?<line>\d+): ERROR:\s+(?<code>[0-9A-Z]{5}): (?<text>.*)$", System.Text.RegularExpressions.RegexOptions.Multiline)]
    private static partial System.Text.RegularExpressions.Regex PsqlError();

    private Task<(int ExitCode, string Stdout, string Stderr)> RunAsync(string[] options, string input, CancellationToken cancel) =>
        platform.ExecAsync(container, ["psql", "-X", "-q", "-v", "ON_ERROR_STOP=1", "-v", "VERBOSITY=verbose", "-U", HostStateServer.Superuser, "-d", PostgresDefaults.Database, .. options, "-f", "-"],
            Encoding.UTF8.GetBytes(input), cancel);
}

/// <summary>An external PostgreSQL server, through an administrator's login, connected to its <c>postgres</c> database with no connection pool.</summary>
/// <param name="connection">The host's state connection: the server, with no login and no password.</param>
/// <param name="admin">The administrator's login.</param>
/// <param name="lockWait">How long a statement waits for a lock another session holds; <see cref="StateWayBackLimits.LockWait"/> when null.</param>
public sealed class NpgsqlAdmin(string connection, HostAdminLogin admin, TimeSpan? lockWait = null) : IPostgresAdmin
{
    private readonly TimeSpan lockWait = lockWait ?? StateWayBackLimits.LockWait;

    private string Connection => new NpgsqlConnectionStringBuilder(connection)
    {
        Database = PostgresDefaults.Database,
        Username = admin.Login,
        Password = admin.Password,
        Pooling = false,
        CommandTimeout = (int)StateWayBackLimits.Statement.TotalSeconds,
    }.ConnectionString;

    public async Task ExecuteAsync(IReadOnlyList<string> statements, CancellationToken cancel)
    {
        await using var db = await OpenAsync(cancel);
        foreach (var statement in statements)
        {
            await using var command = new NpgsqlCommand(statement, db);
            try
            {
                await command.ExecuteNonQueryAsync(cancel);
            }
            catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.LockNotAvailable)
            {
                throw new HostUpgradeException(StateWayBackLimits.LockWaitMessage(statement, lockWait, StateWayBackLimits.StateServer), e);
            }
            catch (PostgresException e)
            {
                throw new HostUpgradeException($"The state server refused `{StateWayBackLimits.Shown(statement)}`: {e.MessageText}", e);
            }
            catch (NpgsqlException e) when (e.InnerException is TimeoutException)
            {
                throw new HostUpgradeException(StateWayBackLimits.StatementTimeMessage(statement, StateWayBackLimits.StateServer), e);
            }
        }
    }

    public async Task<IReadOnlyList<string>> QueryAsync(string query, CancellationToken cancel)
    {
        await using var db = await OpenAsync(cancel);
        await using var command = new NpgsqlCommand(query, db);
        await using var reader = await command.ExecuteReaderAsync(cancel);
        var rows = new List<string>();
        while (await reader.ReadAsync(cancel))
            rows.Add(reader.GetValue(0) switch { bool b => b ? "t" : "f", var v => Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture) ?? "" });
        return rows;
    }

    private async Task<NpgsqlConnection> OpenAsync(CancellationToken cancel)
    {
        var db = new NpgsqlConnection(Connection);
        try
        {
            await db.OpenAsync(cancel);
        }
        catch (Exception e) when (e is NpgsqlException or System.Net.Sockets.SocketException)
        {
            await db.DisposeAsync();
            throw new HostUpgradeException($"The host could not sign in to {StateWayBackLimits.StateServer} as {admin.Login}: {e.Message}", e);
        }
        await using (var limit = new NpgsqlCommand($"SET lock_timeout = '{(int)lockWait.TotalMilliseconds}ms'", db))
            await limit.ExecuteNonQueryAsync(cancel);
        return db;
    }
}

/// <summary>
/// The way back on SQL Server: a database snapshot, <c>&lt;database&gt;_before_upgrade</c>, with a sparse file beside each data file of the database. A
/// rollback reverts the database to it (<c>RESTORE DATABASE ... FROM DATABASE_SNAPSHOT</c>), which SQL Server allows only while the database has no
/// other snapshot, then drops it. The reverted database's log backup chain is broken, so the server needs a full backup afterwards.
/// </summary>
/// <param name="connection">The host's state connection: the server and the database, with no login and no password.</param>
/// <param name="admin">An administrator's login that may create a database on the server and restore the state database.</param>
/// <param name="lockWait">How long a statement waits for a lock another session holds; <see cref="StateWayBackLimits.LockWait"/> when null.</param>
public sealed class SqlServerWayBack(string connection, HostAdminLogin admin, TimeSpan? lockWait = null) : IStateWayBack
{
    // SQL Server's error numbers for a lock wait that ran out and for a command that ran past its timeout
    private const int LockTimeoutError = 1222;
    private const int CommandTimeoutError = -2;

    private readonly TimeSpan lockWait = lockWait ?? StateWayBackLimits.LockWait;

    public string Kind => "mssql-snapshot";

    public string Database { get; } = HostStateServer.DatabaseOf(connection);

    public string Copy => Database + "_before_upgrade";

    public async Task TakeAsync(CancellationToken cancel)
    {
        await using var db = await OpenAsync(cancel);
        await DropAsync(db, cancel);
        var files = new List<(string Name, string Path)>();
        await using (var command = Command(db, "SELECT name, physical_name FROM sys.master_files WHERE database_id = DB_ID(@db) AND type = 0"))
        {
            command.Parameters.AddWithValue("@db", Database);
            await using var reader = await command.ExecuteReaderAsync(cancel);
            while (await reader.ReadAsync(cancel)) files.Add((reader.GetString(0), reader.GetString(1)));
        }
        if (files.Count == 0) throw new HostUpgradeException($"The state database {Database} is not on {StateWayBackLimits.SqlServer}.");
        // each sparse file goes beside the data file it shadows, in the folder the server already writes; a Windows server's paths use \
        var on = string.Join(", ", files.Select(f =>
        {
            var cut = Math.Max(f.Path.LastIndexOf('/'), f.Path.LastIndexOf('\\'));
            return $"(NAME = {Id(f.Name)}, FILENAME = {Text(f.Path[..(cut + 1)] + Copy + "_" + f.Name + ".ss")})";
        }));
        await ExecuteAsync(db, $"CREATE DATABASE {Id(Copy)} ON {on} AS SNAPSHOT OF {Id(Database)}", cancel);
    }

    public async Task RestoreAsync(CancellationToken cancel)
    {
        await using var db = await OpenAsync(cancel);
        var snapshots = new List<string>();
        await using (var command = Command(db, "SELECT name FROM sys.databases WHERE source_database_id = DB_ID(@db)"))
        {
            command.Parameters.AddWithValue("@db", Database);
            await using var reader = await command.ExecuteReaderAsync(cancel);
            while (await reader.ReadAsync(cancel)) snapshots.Add(reader.GetString(0));
        }
        if (!snapshots.Contains(Copy))
            throw new HostUpgradeException($"The way back of the state database {Database}, the snapshot {Copy}, is not on {StateWayBackLimits.SqlServer}; the host cannot roll back its state.");
        if (snapshots.Count > 1)
            throw new HostUpgradeException($"The state database {Database} has other snapshots than the way back ({string.Join(", ", snapshots.Where(s => s != Copy))}), and SQL Server reverts a database only to its one snapshot. Drop them, then roll back again.");
        await ExecuteAsync(db, $"ALTER DATABASE {Id(Database)} SET SINGLE_USER WITH ROLLBACK IMMEDIATE", cancel);
        HostUpgradeException? failed = null;
        try
        {
            await ExecuteAsync(db, $"RESTORE DATABASE {Id(Database)} FROM DATABASE_SNAPSHOT = {Text(Copy)}", cancel);
        }
        catch (HostUpgradeException e)
        {
            failed = e;
        }
        // the database is opened to every login again whether the revert worked or not; a second failure keeps the first as its cause
        try
        {
            await ExecuteAsync(db, $"ALTER DATABASE {Id(Database)} SET MULTI_USER", CancellationToken.None);
        }
        catch (HostUpgradeException e) when (failed is not null)
        {
            throw new HostUpgradeException($"{failed.Message} Opening {Database} to every login again failed too: {e.Message}", new AggregateException(failed, e));
        }
        if (failed is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failed);
        await DropAsync(db, cancel);
    }

    public async Task DropAsync(CancellationToken cancel)
    {
        await using var db = await OpenAsync(cancel);
        await DropAsync(db, cancel);
    }

    // drops the snapshot of the state database the way back is; a database of that name that is not its snapshot is never dropped
    private async Task DropAsync(SqlConnection db, CancellationToken cancel)
    {
        await using var command = Command(db, "SELECT source_database_id, DB_ID(@db) FROM sys.databases WHERE name = @copy");
        command.Parameters.AddWithValue("@copy", Copy);
        command.Parameters.AddWithValue("@db", Database);
        int? source = null, of = null;
        await using (var reader = await command.ExecuteReaderAsync(cancel))
        {
            if (!await reader.ReadAsync(cancel)) return;
            // source_database_id is an int and DB_ID a smallint
            source = reader.IsDBNull(0) ? null : Convert.ToInt32(reader.GetValue(0), System.Globalization.CultureInfo.InvariantCulture);
            of = reader.IsDBNull(1) ? null : Convert.ToInt32(reader.GetValue(1), System.Globalization.CultureInfo.InvariantCulture);
        }
        if (source is null || source != of)
            throw new HostUpgradeException($"The SQL Server has a database named {Copy} that is not a snapshot of {Database}; the host keeps its way back under that name. Rename that database.");
        await ExecuteAsync(db, $"DROP DATABASE {Id(Copy)}", cancel);
    }

    // a connection to master as the administrator, with the way back's lock wait
    internal async Task<SqlConnection> OpenAsync(CancellationToken cancel)
    {
        var builder = new SqlConnectionStringBuilder(connection)
        {
            InitialCatalog = "master",
            UserID = admin.Login,
            Password = admin.Password,
            Pooling = false,
        };
        var db = new SqlConnection(builder.ConnectionString);
        try
        {
            await db.OpenAsync(cancel);
        }
        catch (SqlException e)
        {
            await db.DisposeAsync();
            throw new HostUpgradeException($"The host could not sign in to {StateWayBackLimits.StateServer} as {admin.Login}: {e.Message}", e);
        }
        await using (var limit = Command(db, $"SET LOCK_TIMEOUT {(int)lockWait.TotalMilliseconds}"))
            await limit.ExecuteNonQueryAsync(cancel);
        return db;
    }

    private async Task ExecuteAsync(SqlConnection db, string statement, CancellationToken cancel)
    {
        await using var command = Command(db, statement);
        try
        {
            await command.ExecuteNonQueryAsync(cancel);
        }
        catch (SqlException e) when (e.Number == LockTimeoutError)
        {
            throw new HostUpgradeException(StateWayBackLimits.LockWaitMessage(statement, lockWait, StateWayBackLimits.SqlServer), e);
        }
        catch (SqlException e) when (e.Number == CommandTimeoutError)
        {
            throw new HostUpgradeException(StateWayBackLimits.StatementTimeMessage(statement, StateWayBackLimits.SqlServer), e);
        }
        catch (SqlException e)
        {
            throw new HostUpgradeException($"The SQL Server refused `{statement}`: {e.Message}", e);
        }
    }

    // a revert or a snapshot of a large database takes longer than SqlClient's 30 seconds, and never longer than the way back's limit
    internal static SqlCommand Command(SqlConnection db, string text) => new(text, db) { CommandTimeout = (int)StateWayBackLimits.Statement.TotalSeconds };

    private static string Id(string name) => "[" + name.Replace("]", "]]", StringComparison.Ordinal) + "]";

    private static string Text(string value) => "N'" + value.Replace("'", "''", StringComparison.Ordinal) + "'";
}
