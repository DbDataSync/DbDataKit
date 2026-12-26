using System.Collections.Concurrent;
using DbDataKit.Logs;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace DbDataKit.Hosting.Tests;

public class ServiceLoggingTests
{
    private static (WebApplication App, ConcurrentQueue<string> Lines, LogBook Book) Host(EarlyLoggers? early = null, string level = "information") => Host(early, LogSettingsSource.Fixed(
        LogSettings.FromSection(new Dictionary<string, string> { ["level"] = level }, "runner.yaml")));

    private static (WebApplication App, ConcurrentQueue<string> Lines, LogBook Book) Host(EarlyLoggers? early, LogSettingsSource source)
    {
        var lines = new ConcurrentQueue<string>();
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Logging.AddProvider(new LineLoggerProvider(lines.Enqueue));
        var folder = Directory.CreateTempSubdirectory("dbdatakit-hosting-lines-").FullName;
        builder.UseDbDataHost(o =>
        {
            o.Product = "TestProduct";
            o.Version = "1.2.3";
            o.LogFolder = folder;
            o.Logs = source;
            o.EarlyLoggers = early;
        }, args: []);
        var app = builder.Build();
        return (app, lines, app.Services.GetRequiredService<LogBook>());
    }

    private static IEnumerable<string> Kept(LogBook book, string category) =>
        book.Search(new LogQuery(From: DateTimeOffset.MinValue, Category: category, Sort: LogSort.Oldest)).Entries.Select(e => e.Message);

    [Fact]
    public async Task The_error_stream_follows_the_services_level_and_a_raise_to_debug_reaches_it()
    {
        var (app, lines, book) = Host(level: "warning");
        await using var _ = app;
        var log = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("DbDataRunner.Engine");
        var framework = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Microsoft.AspNetCore.Routing");

        log.LogInformation("Below the level.");
        log.LogWarning("At the level.");
        book.Levels.Set(null, LogLevel.Debug, TimeSpan.FromMinutes(10), "omar");
        log.LogDebug("During the raise.");
        framework.LogInformation("A request matched a route.");

        Assert.Equal(["Warning: At the level.", "Debug: During the raise."], lines.Where(l => !l.Contains("route", StringComparison.Ordinal)));
        Assert.DoesNotContain(lines, l => l.Contains("A request matched a route.", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_new_copy_of_the_logs_section_changes_what_every_provider_writes_without_a_restart()
    {
        var section = new LogSettings(Level: LogLevel.Information);
        var source = new LogSettingsSource(() => section);
        var (app, lines, book) = Host(null, source);
        await using var _ = app;
        var log = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("DbDataRunner.Engine");

        log.LogInformation("orders is paused: 3 change(s) of sales do not start it.");
        section = new LogSettings(KeepDays: 30, Level: LogLevel.Warning);
        source.Reload();
        log.LogInformation("orders is paused: 1 change(s) of sales do not start it.");
        log.LogWarning("At the new level.");

        Assert.Equal(LogLevel.Warning, book.Levels.Start);
        Assert.Equal(30, book.Settings.KeepDays);
        Assert.Equal(["orders is paused: 3 change(s) of sales do not start it.", "At the new level."], Kept(book, "DbDataRunner.Engine"));
        Assert.Equal(["Information: orders is paused: 3 change(s) of sales do not start it.", "Warning: At the new level."], lines.Where(l => !l.Contains("Microsoft", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task A_logger_made_before_the_host_writes_to_the_log_and_the_error_stream_at_the_services_level()
    {
        var early = new EarlyLoggers();
        var log = early.CreateLogger("DbDataRunner.Outbound");
        log.LogWarning("The connection crm is left out: its host is not on the outbound list.");
        log.LogDebug("Below the level, before the host.");

        var (app, lines, book) = Host(early);
        await using var _ = app;
        log.LogInformation("After the host was made.");
        log.LogDebug("Below the level, after the host.");
        book.Levels.Set("DbDataRunner.Outbound", LogLevel.Debug, TimeSpan.FromMinutes(10), "omar");
        log.LogDebug("During the raise.");
        early.Lines("DbDataRunner.Certificate")("Renewed the certificate.");

        Assert.Equal(["The connection crm is left out: its host is not on the outbound list.", "After the host was made.", "During the raise."], Kept(book, "DbDataRunner.Outbound"));
        Assert.Equal(["Renewed the certificate."], Kept(book, "DbDataRunner.Certificate"));
        Assert.Contains("Warning: The connection crm is left out: its host is not on the outbound list.", lines);
        Assert.Contains("Information: Renewed the certificate.", lines);
        Assert.DoesNotContain(lines, l => l.Contains("Below the level", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Entries_past_the_most_held_before_the_host_are_counted_in_one_warning()
    {
        var early = new EarlyLoggers();
        var log = early.CreateLogger("DbDataRunner.Outbound");
        for (var i = 0; i < EarlyLoggers.MaxHeld + 5; i++) log.LogWarning("Entry {Number}.", i);

        var (app, lines, book) = Host(early);
        await using var _ = app;

        Assert.Equal(EarlyLoggers.MaxHeld, book.Search(new LogQuery(From: DateTimeOffset.MinValue, Category: "DbDataRunner.Outbound", Limit: 1000)).Total);
        Assert.Contains(lines, l => l.StartsWith("Warning: 5 entries written before the host started were left out", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_listener_of_its_own_writes_through_the_services_loggers()
    {
        var (app, lines, book) = Host(level: "warning");
        await using var _ = app;
        var inner = WebApplication.CreateSlimBuilder();
        inner.WebHost.UseTestServer();
        inner.Logging.ForwardTo(app.Services.GetRequiredService<ILoggerFactory>());
        await using var listener = inner.Build();
        var log = listener.Services.GetRequiredService<ILoggerFactory>().CreateLogger("DbDataGateway.Feeds");

        log.LogInformation("Below the level.");
        log.LogWarning("A feed could not be read.");
        book.Levels.Set("DbDataGateway.Feeds", LogLevel.Debug, TimeSpan.FromMinutes(10), "omar");
        log.LogDebug("During the raise.");

        Assert.Equal(["A feed could not be read.", "During the raise."], Kept(book, "DbDataGateway.Feeds"));
        Assert.Equal(["Warning: A feed could not be read.", "Debug: During the raise."], lines.Where(l => !l.StartsWith("Warning: Microsoft", StringComparison.Ordinal)));
    }
}
