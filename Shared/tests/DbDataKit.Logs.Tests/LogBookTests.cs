using DbDataKit.Failures;
using DbDataKit.Operations;
using DbDataKit.Secrets;
using DbDataKit.Web;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace DbDataKit.Logs.Tests;

public sealed class LogBookTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("dbdatakit-logs-").FullName;
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 24, 9, 0, 0, TimeSpan.Zero));

    // no pool is cleared: the log opens its connections without one, so a log a test left open fails the delete on Windows
    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private LogBook Open(LogSettings? settings = null, IRedactor? redactor = null) => LogBook.Open(_folder, settings, redactor, _time);

    private static ILogger Logger(LogBook book, string category, TimeProvider time)
    {
        var factory = LoggerFactory.Create(b => b.SetMinimumLevel(LogLevel.Trace).AddProvider(new LogBookProvider(book, time)));
        return factory.CreateLogger(category);
    }

    private static Exception Thrown(string message)
    {
        try { throw new InvalidOperationException(message); }
        catch (InvalidOperationException ex) { return ex; }
    }

    [Fact]
    public void Entries_and_a_failures_detail_survive_a_restart()
    {
        string id;
        using (var book = Open())
        {
            var log = Logger(book, "DbDataRunner.Engine", _time);
            log.LogInformation("The task {Task} started.", "nightly");
            id = log.Fail(Thrown("the input has no rows"), "the task 'nightly'", time: _time).Id;
        }

        using var reopened = Open();
        var found = reopened.Search(new LogQuery(Category: "DbDataRunner"));
        Assert.Equal(2, found.Total);
        Assert.Contains(found.Entries, e => e.Message == "The task nightly started.");
        var failure = Assert.Single(found.Entries, e => e.FailureId == id);
        Assert.Contains("the input has no rows", failure.Exception, StringComparison.Ordinal);
        Assert.Contains("LogBookTests.Thrown", failure.Exception, StringComparison.Ordinal);   // the stack is kept
        var detail = reopened.Find(id);
        Assert.NotNull(detail);
        Assert.Equal("the task 'nightly'", detail.Where);
        Assert.Equal("the input has no rows", detail.Exceptions[0].Message);
    }

    [Fact]
    public async Task Log_search_finds_a_failure_by_its_id_and_counts_the_entries_of_an_hour_by_level()
    {
        using var book = Open();
        var log = Logger(book, "DbDataKit.Gateway", _time);
        log.LogInformation("Before the hour.");
        _time.Advance(TimeSpan.FromMinutes(5));
        var start = _time.GetUtcNow();
        log.LogInformation("One.");
        log.LogInformation("Two.");
        log.LogWarning("A slow query.");
        var id = log.Fail(Thrown("column \"regoin\" does not exist"), "the data source 'erp'", time: _time).Id;
        _time.Advance(TimeSpan.FromMinutes(70));
        log.LogInformation("After the hour.");

        var operations = new FailureOperations(book);
        var search = (Func<OperationCaller, LogSearchInput, CancellationToken, Task<LogSearchFound>>)operations.LogSearch.Handler;
        var caller = new OperationCaller("omar", new HashSet<string> { "admin" }, OperationConnection.Web);

        var byId = await search(caller, new LogSearchInput(Failure: id), CancellationToken.None);
        var entry = Assert.Single(byId.Entries);
        Assert.Equal("error", entry.Level);
        Assert.Equal(id, entry.Failure);
        Assert.Contains("regoin", entry.Exception, StringComparison.Ordinal);

        var hour = await search(caller, new LogSearchInput(From: start.ToString("O"), To: start.AddHours(1).ToString("O"), CountBy: "level"), CancellationToken.None);
        Assert.Equal(4, hour.Total);
        Assert.Equal([new LogCount("information", 2), new LogCount("warning", 1), new LogCount("error", 1)], hour.Counts);

        var byLevel = await search(caller, new LogSearchInput(From: start.ToString("O"), Sort: "level", Limit: 2), CancellationToken.None);
        Assert.Equal(["error", "warning"], byLevel.Entries.Select(e => e.Level));
        Assert.Equal(5, byLevel.Total);

        var byText = await search(caller, new LogSearchInput(Text: "SLOW"), CancellationToken.None);
        Assert.Equal("A slow query.", Assert.Single(byText.Entries).Message);

        Assert.Equal(id, operations.FailureShow.Handler is Func<OperationCaller, FailureShowInput, CancellationToken, Task<FailureDetail>> show
            ? (await show(caller, new FailureShowInput(id), CancellationToken.None)).Id : null);
    }

    [Fact]
    public void Entries_and_details_older_than_the_period_are_gone()
    {
        using var book = Open(new LogSettings(KeepDays: 14));
        var log = Logger(book, "DbDataKit.Workspace", _time);
        log.LogInformation("Old.");
        var old = log.Fail(Thrown("old"), "an old request", time: _time).Id;
        _time.Advance(TimeSpan.FromDays(10));
        log.LogInformation("Recent.");
        _time.Advance(TimeSpan.FromDays(5));
        book.Flush();

        book.Prune();

        Assert.Equal("Recent.", Assert.Single(book.Search(new LogQuery(From: DateTimeOffset.MinValue)).Entries).Message);
        Assert.Null(book.Find(old));
    }

    [Fact]
    public void A_log_whose_folder_is_not_there_yet_holds_its_entries_and_writes_them_once_the_folder_is_made()
    {
        // the service's folder step makes the folder after the logging is set up; the log never makes it
        var folder = Path.Combine(_folder, "volume");
        using var book = LogBook.Open(folder, time: _time);
        var log = Logger(book, "DbDataKit.Gateway", _time);
        log.LogInformation("Starting.");
        var id = log.Fail(Thrown("too early"), "the start", time: _time).Id;

        Assert.False(Directory.Exists(folder));
        Assert.Equal(0, book.Search(new LogQuery(From: DateTimeOffset.MinValue)).Total);
        Assert.Null(book.Find(id));

        Directory.CreateDirectory(folder);
        Assert.Equal(2, book.Search(new LogQuery(From: DateTimeOffset.MinValue)).Total);
        Assert.NotNull(book.Find(id));
    }

    [Fact]
    public void The_newest_failures_come_first()
    {
        using var book = Open();
        var details = Enumerable.Range(0, 3).Select(i =>
        {
            _time.Advance(TimeSpan.FromSeconds(1));
            return FailureLog.Detail(Thrown($"failure {i}"), "a step", time: _time);
        }).ToList();
        foreach (var detail in details) book.Keep(detail);
        book.Keep(details[0]);   // kept once

        Assert.Equal([details[2].Id, details[1].Id], book.Recent(2).Select(d => d.Id));
        Assert.Equal(3, book.Recent(10).Count);
    }

    [Fact]
    public void A_failure_below_the_level_keeps_its_detail_and_writes_no_entry()
    {
        using var book = Open(new LogSettings(Level: LogLevel.Error));
        var log = Logger(book, "DbDataRunner.Engine", _time);
        log.LogInformation("Not kept.");
        var id = log.Fail(Thrown("a pass failed"), "a pass of the sweep", book, LogLevel.Warning, time: _time).Id;

        Assert.Equal(0, book.Search(new LogQuery(From: DateTimeOffset.MinValue)).Total);
        Assert.NotNull(book.Find(id));
    }

    [Fact]
    public void The_frameworks_loggers_are_kept_from_warning_up()
    {
        using var book = Open();
        Logger(book, "Microsoft.AspNetCore.Hosting.Diagnostics", _time).LogInformation("Request starting.");
        Logger(book, "Microsoft.AspNetCore.Server.Kestrel", _time).LogWarning("A connection was reset.");

        Assert.Equal("A connection was reset.", Assert.Single(book.Search(new LogQuery(From: DateTimeOffset.MinValue)).Entries).Message);
    }

    [Fact]
    public void A_secret_the_process_knows_is_never_written()
    {
        var redactor = new Redactor();
        redactor.Register("hunter2-very-secret");
        using (var book = Open(redactor: redactor))
        {
            var log = Logger(book, "DbDataKit.Console", _time);
            log.LogWarning(Thrown("login hunter2-very-secret refused"), "The password hunter2-very-secret was refused.");
            var id = log.Fail(Thrown("again hunter2-very-secret"), "a request", time: _time).Id;

            Assert.DoesNotContain(book.Search(new LogQuery(From: DateTimeOffset.MinValue)).Entries, e => (e.Message + e.Exception).Contains("hunter2", StringComparison.Ordinal));
            Assert.DoesNotContain("hunter2", book.Find(id)!.Exceptions[0].Message, StringComparison.Ordinal);
        }

        // the bytes are read once the log is closed: while it is open its connection holds the file for writing, and Windows refuses
        // File.ReadAllBytes, which shares the file for reading only. Closing the last connection also moves the write-ahead log into the file
        var path = Path.Combine(_folder, LogBook.FileName);
        var text = File.ReadAllBytes(path).Concat(File.Exists(path + "-wal") ? File.ReadAllBytes(path + "-wal") : []).ToArray();
        Assert.DoesNotContain("hunter2-very-secret", System.Text.Encoding.UTF8.GetString(text), StringComparison.Ordinal);
    }

    [Fact]
    public void Closing_the_log_lets_go_of_its_file()
    {
        using (var book = Open())
        {
            Logger(book, "DbDataRunner.Engine", _time).LogWarning("Kept.");
            Assert.Single(book.Search(new LogQuery(From: DateTimeOffset.MinValue)).Entries);
        }

        // no pool is cleared first: the log opens its connections without one, so the file is free once the log is closed. Windows refuses to
        // open a file for itself alone, or to delete it, while another handle is open; Linux does not, so only the Windows run proves this
        var path = Path.Combine(_folder, LogBook.FileName);
        using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
        File.Delete(path);
        Assert.False(File.Exists(path + "-wal"));
    }

    [Fact]
    public void A_log_of_another_version_is_refused_naming_the_file()
    {
        using (var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Path.Combine(_folder, LogBook.FileName)};Pooling=false"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "CREATE TABLE entry (id INTEGER); PRAGMA user_version = 7;";
            command.ExecuteNonQuery();
        }

        var refused = Assert.Throws<InvalidDataException>(() => Open());
        Assert.Contains("logs.db", refused.Message, StringComparison.Ordinal);
        Assert.Contains("version 7", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_logs_section_names_the_days_and_the_level_and_refuses_what_it_does_not_know()
    {
        Assert.Equal(new LogSettings(30, LogLevel.Warning), LogSettings.FromSection(new Dictionary<string, string> { ["keep_days"] = "30", ["level"] = "warning" }, "runner.yaml"));
        Assert.Equal(LogSettings.Default, LogSettings.FromSection(null, "runner.yaml"));
        Assert.Equal(14, LogSettings.Default.KeepDays);

        Assert.Contains("keep_days", Assert.Throws<LogSettingsException>(() => LogSettings.FromSection(new Dictionary<string, string> { ["keep"] = "30" }, "runner.yaml")).Message, StringComparison.Ordinal);
        Assert.Contains("runner.yaml: logs.level", Assert.Throws<LogSettingsException>(() => LogSettings.FromSection(new Dictionary<string, string> { ["level"] = "loud" }, "runner.yaml")).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_logs_section_left_in_a_settings_file_stops_the_start_naming_both_files()
    {
        var file = Path.Combine(_folder, "server.yaml");
        File.WriteAllText(file, "listen: https://0.0.0.0:7900\n");
        LogSettings.RefuseIn(file, "runner.yaml of the Runner group's configuration folder");

        File.WriteAllText(file, "listen: https://0.0.0.0:7900\nlogs:\n  level: warning\n");
        var refused = Assert.Throws<LogSettingsException>(() => LogSettings.RefuseIn(file, "runner.yaml of the Runner group's configuration folder"));
        Assert.StartsWith("server.yaml: the `logs:` section (line 2)", refused.Message, StringComparison.Ordinal);
        Assert.Contains("runner.yaml of the Runner group's configuration folder", refused.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(_folder, refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_section_applied_while_the_service_runs_sets_the_level_and_deletes_what_the_fewer_days_no_longer_keep()
    {
        using var book = Open(new LogSettings(KeepDays: 14));
        var log = Logger(book, "DbDataRunner.Engine", _time);
        log.LogInformation("Old.");
        _time.Advance(TimeSpan.FromDays(10));
        log.LogInformation("Recent.");
        book.Flush();

        book.Apply(new LogSettings(KeepDays: 7, Level: LogLevel.Warning));
        log.LogInformation("Below the new level.");
        log.LogWarning("At the new level.");
        book.Flush();

        Assert.Equal(LogLevel.Warning, book.Levels.Start);
        Assert.Equal(7, book.Settings.KeepDays);
        Assert.Equal(["Recent.", "At the new level."], book.Search(new LogQuery(From: DateTimeOffset.MinValue, Sort: LogSort.Oldest)).Entries.Select(e => e.Message));
    }
}
