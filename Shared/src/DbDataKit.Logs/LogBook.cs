using System.Collections.Concurrent;
using System.Globalization;
using DbDataKit.Failures;
using DbDataKit.Secrets;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace DbDataKit.Logs;

/// <summary>One entry of a service's log, as it is kept.</summary>
/// <param name="Id">Its number in the log: a later entry has a higher one.</param>
/// <param name="At">When it was written.</param>
/// <param name="Level">Its level.</param>
/// <param name="Category">The logger that wrote it (<c>DbDataRunner.Engine</c>).</param>
/// <param name="EventId">Its event's number, 0 when it has none.</param>
/// <param name="EventName">Its event's name, when it has one (<c>Failure</c>).</param>
/// <param name="Message">Its text, redacted.</param>
/// <param name="Exception">The whole exception it carries (type, message, inner exceptions and stacks), redacted; null when it carries none.</param>
/// <param name="FailureId">The id of the failure it writes, when it is a failure's entry.</param>
public sealed record LogEntry(long Id, DateTimeOffset At, LogLevel Level, string Category, int EventId, string? EventName, string Message, string? Exception, string? FailureId);

/// <summary>How a search orders the entries it gives.</summary>
public enum LogSort
{
    /// <summary>The newest first.</summary>
    Newest,

    /// <summary>The oldest first.</summary>
    Oldest,

    /// <summary>The highest level first, the newest first within a level.</summary>
    Level,
}

/// <summary>What a search counts the entries it matches by.</summary>
public enum LogCountBy
{
    /// <summary>No counts, only the total.</summary>
    None,

    /// <summary>By level.</summary>
    Level,

    /// <summary>By the logger that wrote them.</summary>
    Category,

    /// <summary>By the hour they were written in (UTC).</summary>
    Hour,
}

/// <summary>
/// A search of a service's log. Every filter is optional: <paramref name="From"/> and <paramref name="To"/> bound the time (from inclusive, to
/// exclusive), <paramref name="Level"/> is the lowest level, <paramref name="Category"/> matches a logger's name and every name under it
/// (<c>DbDataRunner</c> matches <c>DbDataRunner.Engine</c>), <paramref name="FailureId"/> the entry of one failure, and
/// <paramref name="Text"/> a piece of the message or the exception, letter case ignored. <paramref name="Before"/> gives the entries numbered below it,
/// to read the page after one sorted newest first.
/// </summary>
public sealed record LogQuery(
    DateTimeOffset? From = null,
    DateTimeOffset? To = null,
    LogLevel? Level = null,
    string? Category = null,
    string? FailureId = null,
    string? Text = null,
    LogSort Sort = LogSort.Newest,
    int Limit = LogQuery.DefaultLimit,
    LogCountBy CountBy = LogCountBy.None,
    long? Before = null)
{
    /// <summary>How many entries a search gives when it does not say.</summary>
    public const int DefaultLimit = 100;

    /// <summary>The most entries one search gives.</summary>
    public const int MaxLimit = 1000;
}

/// <summary>How many entries matched in one group of a search's counts: a level's name, a logger's name or an hour (<c>2026-12-24T09:00:00Z</c>).</summary>
public sealed record LogCount(string Key, long Count);

/// <summary>What a search found: the entries, sorted and at most the limit; how many matched in all; and the counts it asked for.</summary>
public sealed record LogSearchResult(IReadOnlyList<LogEntry> Entries, long Total, IReadOnlyList<LogCount> Counts);

/// <summary>
/// A service's log, kept in <c>logs.db</c> beside its state file, apart from its state database: every entry at the level of its settings (<see cref="LogSettings"/>)
/// or the level an administrator set while it runs (<see cref="Levels"/>),
/// and the detail of every failure, at any level, which <c>failure show</c> reads by id. An entry is written by the logging provider
/// (<see cref="LogBookProvider"/>), a little later than it was logged; a failure's detail is written when the failure path keeps it
/// (<see cref="Keep"/>), and once whichever of the two comes first. Every text passes through the redactor before it is written. Entries and
/// details older than the days the service keeps are deleted when the log opens and every hour after.
/// <para>
/// The service makes its folder at the folder step of its start, after its logging is set up. Until the folder exists the log holds what it is
/// given and writes nothing, and a search finds nothing; the file is made at the first write after the folder is there. The log never makes the
/// folder, so the folder step makes it with the service's own access.
/// </para>
/// <para>
/// A search reads what was written up to its start: the entries still waiting are written first. The time, the level, the logger's name and the
/// failure id are indexed, so a search bounded by any of them reads only what it needs.
/// </para>
/// Design: docs/error-handling.md#the-log-a-service-keeps
/// </summary>
public sealed class LogBook : IFailureDetails, IDisposable
{
    /// <summary>The file's name, beside the service's state file.</summary>
    public const string FileName = "logs.db";

    /// <summary>The version of the file's tables, kept in its <c>user_version</c>.</summary>
    public const int Version = 1;

    /// <summary>How long the writer waits to gather entries before it writes them.</summary>
    private static readonly TimeSpan WriteEvery = TimeSpan.FromMilliseconds(500);

    /// <summary>How often the entries older than the period are deleted.</summary>
    private static readonly TimeSpan PruneEvery = TimeSpan.FromHours(1);

    /// <summary>The most entries the writer holds before it writes them at once.</summary>
    private const int WriteAt = 1000;

    /// <summary>The most entries waiting to be written; a burst beyond it loses the newest, and the next write says how many.</summary>
    private const int MaxWaiting = 100_000;

    private readonly string _connectionString;
    private readonly IRedactor _redactor;
    private readonly TimeProvider _time;
    private readonly object _write = new();
    private SqliteConnection? _writer;
    private readonly ConcurrentQueue<LogEntry> _waiting = new();
    private readonly ConcurrentQueue<FailureDetail> _details = new();
    private readonly SemaphoreSlim _wake = new(0);
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _loop;
    private int _waitingCount;
    private long _dropped;
    private DateTimeOffset _pruned;
    private bool _disposed;

    private LogBook(string path, LogSettings settings, IRedactor redactor, TimeProvider time)
    {
        Path = path;
        _settings = settings;
        Levels = new LogLevels(settings.Level, time);
        _redactor = redactor;
        _time = time;
        _connectionString = new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString();
        // a file that is there already is checked now, so a log of another version stops the start
        lock (_write) Writer();
        _loop = Task.Run(() => LoopAsync(_stop.Token));
    }

    /// <summary>The file.</summary>
    public string Path { get; }

    private LogSettings _settings;

    /// <summary>The days the log keeps and its level: the <c>logs:</c> section the service read last (<see cref="Apply"/>).</summary>
    public LogSettings Settings => Volatile.Read(ref _settings);

    /// <summary>
    /// Takes a <c>logs:</c> section the service read again, when a new copy of its configuration folder arrived: its level is the level of the next entry
    /// (<see cref="LogLevels.Start"/>), and its days decide the next deletion of old entries, which runs at once when the log keeps fewer days than before.
    /// The levels an administrator set while the service runs stay until their end.
    /// </summary>
    public void Apply(LogSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var before = Interlocked.Exchange(ref _settings, settings);
        Levels.Start = settings.Level;
        if (settings.KeepDays < before.KeepDays) Prune();
    }

    /// <summary>The levels the service writes at now: the level of <see cref="Settings"/>, and the levels an administrator set while it runs.</summary>
    public LogLevels Levels { get; }

    /// <summary>
    /// Opens the log in <paramref name="folder"/> (the folder of the service's state file), making the file the first time. A file of another version is refused,
    /// naming it: the log of an older version is deleted by hand, and the service starts a new one.
    /// </summary>
    /// <exception cref="InvalidDataException">The file holds a log of another version, or is not a log.</exception>
    public static LogBook Open(string folder, LogSettings? settings = null, IRedactor? redactor = null, TimeProvider? time = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(folder);
        return new LogBook(System.IO.Path.Combine(folder, FileName), settings ?? LogSettings.Default, redactor ?? Redactor.Process, time ?? TimeProvider.System);
    }

    /// <summary>
    /// Opens the log with the settings <paramref name="source"/> reads now, and hands it the log, so <see cref="LogSettingsSource.Reload"/> applies the
    /// section the service reads again when a new copy of its configuration folder arrives.
    /// </summary>
    public static LogBook Open(string folder, LogSettingsSource source, IRedactor? redactor = null, TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        var book = Open(folder, source.Read(), redactor, time);
        source.Attach(book);
        return book;
    }

    // the writer's connection, opened and checked the first time the folder is there; null before. The caller holds the write lock
    private SqliteConnection? Writer()
    {
        if (_writer is not null) return _writer;
        if (!Directory.Exists(System.IO.Path.GetDirectoryName(Path))) return null;
        var connection = new SqliteConnection(_connectionString);
        try
        {
            connection.Open();
            Prepare(connection, Path);
        }
        catch (Exception)
        {
            connection.Dispose();
            throw;
        }
        _writer = connection;
        PruneOld(connection);
        return connection;
    }

    private static void Prepare(SqliteConnection connection, string path)
    {
        Execute(connection, "PRAGMA journal_mode = WAL; PRAGMA synchronous = NORMAL;");
        // the check and the tables are one transaction, taken before the check: two processes that open a new file at once see either no
        // tables or the whole log, and a process stopped half way leaves no tables behind
        Execute(connection, "BEGIN IMMEDIATE;");
        var version = Convert.ToInt32(Scalar(connection, "PRAGMA user_version;"), CultureInfo.InvariantCulture);
        var tables = Convert.ToInt64(Scalar(connection, "SELECT count(*) FROM sqlite_master WHERE type = 'table';"), CultureInfo.InvariantCulture);
        if (version == Version)
        {
            Execute(connection, "COMMIT;");
            return;
        }
        if (version != 0 || tables != 0)
        {
            Execute(connection, "ROLLBACK;");
            throw new InvalidDataException(
                $"The log {FileName} beside the service's state file is of version {version}, and this version of the service keeps version {Version}. Delete the file to start a new log; the entries in it are not read.");
        }
        Execute(connection, """
            CREATE TABLE entry (
                id INTEGER PRIMARY KEY,
                at INTEGER NOT NULL,
                level INTEGER NOT NULL,
                category TEXT NOT NULL,
                event_id INTEGER NOT NULL,
                event_name TEXT,
                message TEXT NOT NULL,
                exception TEXT,
                failure_id TEXT
            );
            CREATE INDEX entry_at ON entry (at);
            CREATE INDEX entry_level_at ON entry (level, at);
            CREATE INDEX entry_category_at ON entry (category, at);
            CREATE INDEX entry_failure ON entry (failure_id) WHERE failure_id IS NOT NULL;
            CREATE TABLE failure (
                id TEXT PRIMARY KEY,
                at INTEGER NOT NULL,
                detail TEXT NOT NULL
            );
            CREATE INDEX failure_at ON failure (at);
            PRAGMA user_version = 1;
            COMMIT;
            """);
    }

    /// <summary>
    /// Takes an entry to write; it is written within half a second, or at once when <see cref="Flush"/> or a search runs. Its texts are redacted when
    /// it is written.
    /// </summary>
    public void Append(DateTimeOffset at, LogLevel level, string category, EventId eventId, string message, string? exception, string? failureId)
    {
        if (_disposed) return;
        if (Interlocked.Increment(ref _waitingCount) > MaxWaiting)
        {
            Interlocked.Decrement(ref _waitingCount);
            Interlocked.Increment(ref _dropped);
            return;
        }
        _waiting.Enqueue(new LogEntry(0, at, level, category, eventId.Id, eventId.Name, message, exception, failureId));
        if (Volatile.Read(ref _waitingCount) >= WriteAt) _wake.Release();
    }

    /// <summary>Writes the entries that wait.</summary>
    public void Flush()
    {
        lock (_write)
        {
            if (_disposed) return;
            WriteWaiting();
        }
    }

    // the caller holds the write lock
    private void WriteWaiting()
    {
        if (_waiting.IsEmpty && _details.IsEmpty && Volatile.Read(ref _dropped) == 0) return;
        if (Writer() is not { } writer) return;
        var dropped = Interlocked.Exchange(ref _dropped, 0);
        using var transaction = writer.BeginTransaction();
        using var keep = writer.CreateCommand();
        keep.Transaction = transaction;
        keep.CommandText = "INSERT OR IGNORE INTO failure (id, at, detail) VALUES ($id, $at, $detail);";
        var keptId = keep.Parameters.Add("$id", SqliteType.Text);
        var keptAt = keep.Parameters.Add("$at", SqliteType.Integer);
        var keptDetail = keep.Parameters.Add("$detail", SqliteType.Text);
        while (_details.TryDequeue(out var detail))
        {
            keptId.Value = detail.Id;
            keptAt.Value = detail.At.ToUnixTimeMilliseconds();
            keptDetail.Value = FailureDetailJson.Write(detail);
            keep.ExecuteNonQuery();
        }
        using var insert = writer.CreateCommand();
        insert.Transaction = transaction;
        insert.CommandText = "INSERT INTO entry (at, level, category, event_id, event_name, message, exception, failure_id) VALUES ($at, $level, $category, $event_id, $event_name, $message, $exception, $failure_id);";
        var at = insert.Parameters.Add("$at", SqliteType.Integer);
        var level = insert.Parameters.Add("$level", SqliteType.Integer);
        var category = insert.Parameters.Add("$category", SqliteType.Text);
        var eventId = insert.Parameters.Add("$event_id", SqliteType.Integer);
        var eventName = insert.Parameters.Add("$event_name", SqliteType.Text);
        var message = insert.Parameters.Add("$message", SqliteType.Text);
        var exception = insert.Parameters.Add("$exception", SqliteType.Text);
        var failureId = insert.Parameters.Add("$failure_id", SqliteType.Text);
        void Insert(LogEntry entry)
        {
            at.Value = entry.At.ToUnixTimeMilliseconds();
            level.Value = (int)entry.Level;
            category.Value = entry.Category;
            eventId.Value = entry.EventId;
            eventName.Value = (object?)entry.EventName ?? DBNull.Value;
            message.Value = _redactor.Redact(entry.Message);
            exception.Value = entry.Exception is { } text ? _redactor.Redact(text) : DBNull.Value;
            failureId.Value = (object?)entry.FailureId ?? DBNull.Value;
            insert.ExecuteNonQuery();
        }
        if (dropped > 0)
            Insert(new LogEntry(0, _time.GetUtcNow(), LogLevel.Warning, typeof(LogBook).FullName!, 0, null,
                $"{dropped} log entries were not kept: more than {MaxWaiting} waited to be written at once.", null, null));
        while (_waiting.TryDequeue(out var entry))
        {
            Interlocked.Decrement(ref _waitingCount);
            Insert(entry);
        }
        transaction.Commit();
    }

    /// <summary>Keeps a failure's detail, redacted again, for <c>failure show</c>; a detail with an id the log holds already is not written again.</summary>
    public void Keep(FailureDetail detail)
    {
        ArgumentNullException.ThrowIfNull(detail);
        if (_disposed) return;
        // written at once with what waits, so failure show finds it as soon as the person is told its id
        _details.Enqueue(FailureDetailJson.Redacted(detail, _redactor));
        Flush();
    }

    /// <summary>The detail of the failure with this id, or null when the log does not hold it (an id it never kept, or one older than the period).</summary>
    public FailureDetail? Find(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        using var connection = Read();
        if (connection is null) return null;
        using var select = connection.CreateCommand();
        select.CommandText = "SELECT detail FROM failure WHERE id = $id;";
        select.Parameters.AddWithValue("$id", id.Trim());
        return select.ExecuteScalar() is string json ? FailureDetailJson.Read(json) : null;
    }

    /// <summary>The newest failures' details, newest first, at most <paramref name="count"/>.</summary>
    public IReadOnlyList<FailureDetail> Recent(int count)
    {
        if (count <= 0) return [];
        using var connection = Read();
        if (connection is null) return [];
        using var select = connection.CreateCommand();
        select.CommandText = "SELECT detail FROM failure ORDER BY at DESC, rowid DESC LIMIT $count;";
        select.Parameters.AddWithValue("$count", count);
        var details = new List<FailureDetail>();
        using var reader = select.ExecuteReader();
        while (reader.Read())
            if (FailureDetailJson.Read(reader.GetString(0)) is { } detail) details.Add(detail);
        return details;
    }

    /// <summary>Searches the log: the entries <paramref name="query"/> matches, sorted, at most its limit; how many matched; and the counts it asks for.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The limit is not from 1 to <see cref="LogQuery.MaxLimit"/>.</exception>
    public LogSearchResult Search(LogQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (query.Limit is < 1 or > LogQuery.MaxLimit)
            throw new ArgumentOutOfRangeException(nameof(query), query.Limit, $"A search gives from 1 to {LogQuery.MaxLimit} entries.");
        using var connection = Read();
        if (connection is null) return new LogSearchResult([], 0, []);
        var where = new List<string>();
        using var select = connection.CreateCommand();
        if (query.From is { } from) { where.Add("at >= $from"); select.Parameters.AddWithValue("$from", from.ToUnixTimeMilliseconds()); }
        if (query.To is { } to) { where.Add("at < $to"); select.Parameters.AddWithValue("$to", to.ToUnixTimeMilliseconds()); }
        if (query.Level is { } level) { where.Add("level >= $level"); select.Parameters.AddWithValue("$level", (int)level); }
        if (!string.IsNullOrWhiteSpace(query.Category))
        {
            // the name and every name under it, as a range the index on the name reads
            var name = query.Category.Trim().TrimEnd('.');
            where.Add("(category = $category OR (category >= $under AND category < $past))");
            select.Parameters.AddWithValue("$category", name);
            select.Parameters.AddWithValue("$under", name + ".");
            select.Parameters.AddWithValue("$past", name + "/");
        }
        if (!string.IsNullOrWhiteSpace(query.FailureId)) { where.Add("failure_id = $failure"); select.Parameters.AddWithValue("$failure", query.FailureId.Trim()); }
        if (!string.IsNullOrEmpty(query.Text))
        {
            where.Add("(instr(lower(message), $text) > 0 OR instr(lower(coalesce(exception, '')), $text) > 0)");
            select.Parameters.AddWithValue("$text", query.Text.ToLowerInvariant());
        }
        var filter = where.Count == 0 ? "" : " WHERE " + string.Join(" AND ", where);

        select.CommandText = $"SELECT count(*) FROM entry{filter};";
        var total = Convert.ToInt64(select.ExecuteScalar(), CultureInfo.InvariantCulture);

        var counts = new List<LogCount>();
        if (query.CountBy != LogCountBy.None)
        {
            var key = query.CountBy switch
            {
                LogCountBy.Level => "level",
                LogCountBy.Category => "category",
                _ => "(at / 3600000) * 3600000",
            };
            select.CommandText = $"SELECT {key} AS k, count(*) FROM entry{filter} GROUP BY k ORDER BY k;";
            using var reader = select.ExecuteReader();
            while (reader.Read())
            {
                var name = query.CountBy switch
                {
                    LogCountBy.Level => LogSettings.NameOf((LogLevel)reader.GetInt32(0)),
                    LogCountBy.Category => reader.GetString(0),
                    _ => DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(0)).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
                };
                counts.Add(new LogCount(name, reader.GetInt64(1)));
            }
        }

        var page = query.Before is { } before ? (filter.Length == 0 ? " WHERE " : filter + " AND ") + "id < $before" : filter;
        if (query.Before is { } b) select.Parameters.AddWithValue("$before", b);
        var order = query.Sort switch
        {
            LogSort.Oldest => "at ASC, id ASC",
            LogSort.Level => "level DESC, at DESC, id DESC",
            _ => "at DESC, id DESC",
        };
        select.CommandText = $"SELECT id, at, level, category, event_id, event_name, message, exception, failure_id FROM entry{page} ORDER BY {order} LIMIT $limit;";
        select.Parameters.AddWithValue("$limit", query.Limit);
        var entries = new List<LogEntry>();
        using (var reader = select.ExecuteReader())
        {
            while (reader.Read())
            {
                entries.Add(new LogEntry(
                    reader.GetInt64(0),
                    DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(1)),
                    (LogLevel)reader.GetInt32(2),
                    reader.GetString(3),
                    reader.GetInt32(4),
                    reader.IsDBNull(5) ? null : reader.GetString(5),
                    reader.GetString(6),
                    reader.IsDBNull(7) ? null : reader.GetString(7),
                    reader.IsDBNull(8) ? null : reader.GetString(8)));
            }
        }
        return new LogSearchResult(entries, total, counts);
    }

    /// <summary>Deletes the entries and the details older than the days the log keeps; returns how many entries went.</summary>
    public int Prune()
    {
        lock (_write)
        {
            if (_disposed || Writer() is not { } writer) return 0;
            return PruneOld(writer);
        }
    }

    // the caller holds the write lock
    private int PruneOld(SqliteConnection writer)
    {
        var now = _time.GetUtcNow();
        var cutoff = (now - Settings.Keep).ToUnixTimeMilliseconds();
        using var delete = writer.CreateCommand();
        delete.CommandText = "DELETE FROM entry WHERE at < $cutoff;";
        delete.Parameters.AddWithValue("$cutoff", cutoff);
        var gone = delete.ExecuteNonQuery();
        delete.CommandText = "DELETE FROM failure WHERE at < $cutoff;";
        delete.ExecuteNonQuery();
        _pruned = now;
        return gone;
    }

    // a connection of its own for each read, so a search does not wait for the writer
    private SqliteConnection? Read()
    {
        Flush();
        if (!File.Exists(Path)) return null;
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        return connection;
    }

    private async Task LoopAsync(CancellationToken stop)
    {
        string? lastProblem = null;
        while (!stop.IsCancellationRequested)
        {
            try
            {
                await _wake.WaitAsync(WriteEvery, stop).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                return;
            }
            try
            {
                Flush();
                if (_time.GetUtcNow() - _pruned >= PruneEvery) Prune();
                lastProblem = null;
            }
            catch (Exception ex) when (ex is SqliteException or IOException or InvalidOperationException or InvalidDataException)
            {
                // retry: the entries stay waiting and the writer tries again at its next pass. The log cannot hold its own failure, so the whole
                // exception goes to the process's error output, once until it changes
                if (ex.Message == lastProblem) continue;
                lastProblem = ex.Message;
                await Console.Error.WriteLineAsync($"The log {FileName} could not be written; it tries again. {_redactor.Redact(ex.ToString())}").ConfigureAwait(false);
            }
        }
    }

    /// <summary>Writes what waits and closes the file.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _stop.Cancel();
        _loop.Wait(TimeSpan.FromSeconds(10));
        lock (_write)
        {
            try
            {
                WriteWaiting();
            }
            catch (Exception ex) when (ex is SqliteException or IOException or InvalidOperationException or InvalidDataException)
            {
                // recovery: closing never replaces an error already on its way out of the service; the entries that could not be written are
                // lost, and the whole exception goes to the process's error output, as the loop's do
                Console.Error.WriteLine($"The log {FileName} could not be written as it closed. {_redactor.Redact(ex.ToString())}");
            }
            _disposed = true;
            _writer?.Dispose();
        }
        _stop.Dispose();
        _wake.Dispose();
    }

    private static void Execute(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static object? Scalar(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }
}
