using System.Collections.Concurrent;
using DbDataKit.Logs;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace DbDataKit.Hosting.Tests;

public class LogLevelTests
{
    private sealed class Capture : ILoggerProvider
    {
        public ConcurrentQueue<string> Lines { get; } = new();
        public ILogger CreateLogger(string categoryName) => new Logger(this);
        public void Dispose() { }

        private sealed class Logger(Capture capture) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
                capture.Lines.Enqueue(formatter(state, exception));
        }
    }

    [Fact]
    public async Task A_raise_to_debug_for_10_minutes_writes_debug_entries_and_after_10_minutes_the_level_is_back()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 24, 9, 0, 0, TimeSpan.Zero));
        var capture = new Capture();
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton<TimeProvider>(time);
        builder.Logging.ClearProviders().AddProvider(capture);
        // the rules of the framework's settings are replaced by the service's levels, those that name no provider and those that name one
        builder.Logging.AddFilter("DbDataKit.Sweep", LogLevel.Trace);
        builder.Logging.AddFilter<Capture>("DbDataKit.Sweep", LogLevel.Trace);
        builder.Logging.AddFilter<Capture>(null, LogLevel.Trace);
        var logs = Directory.CreateTempSubdirectory("dbdatakit-hosting-levels-").FullName;
        builder.UseDbDataHost(o => { o.Product = "TestProduct"; o.Version = "1.2.3"; o.LogFolder = logs; }, args: []);
        await using var app = builder.Build();
        await app.StartAsync(TestContext.Current.CancellationToken);
        var book = app.Services.GetRequiredService<LogBook>();
        var log = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("DbDataKit.Sweep");
        var framework = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Microsoft.AspNetCore.Routing");

        log.LogDebug("Before the raise.");
        book.Levels.Set(null, LogLevel.Debug, TimeSpan.FromMinutes(10), "omar");
        log.LogDebug("During the raise.");
        framework.LogDebug("A request matched a route.");
        time.Advance(TimeSpan.FromMinutes(10));
        log.LogDebug("After the raise.");
        log.LogInformation("Information as before.");

        var written = book.Search(new LogQuery(From: DateTimeOffset.MinValue, Category: "DbDataKit.Sweep", Sort: LogSort.Oldest)).Entries.Select(e => e.Message);
        Assert.Equal(["During the raise.", "Information as before."], written);
        Assert.Equal(0, book.Search(new LogQuery(From: DateTimeOffset.MinValue, Category: "Microsoft")).Total);
        // every provider without a rule of its own follows the same levels: the standard output gets what the log gets
        Assert.Contains("During the raise.", capture.Lines);
        Assert.DoesNotContain("Before the raise.", capture.Lines);
        Assert.DoesNotContain("After the raise.", capture.Lines);
        Assert.DoesNotContain("A request matched a route.", capture.Lines);
        Assert.Empty(book.Levels.Current);
        await app.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task The_windows_event_log_gets_warnings_and_up_and_nothing_below_the_services_level()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.Configure<LoggerFilterOptions>(o => o.Rules.Add(new LoggerFilterRule(DbDataHostExtensions.EventLogProvider, null, LogLevel.Trace, null)));
        var logs = Directory.CreateTempSubdirectory("dbdatakit-hosting-eventlog-").FullName;
        builder.UseDbDataHost(o => { o.Product = "TestProduct"; o.Version = "1.2.3"; o.LogFolder = logs; }, args: []);
        await using var app = builder.Build();
        var levels = app.Services.GetRequiredService<LogBook>().Levels;
        var rules = app.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<LoggerFilterOptions>>().Value.Rules;

        bool Writes(string? provider, LogLevel level) => rules.Where(r => r.ProviderName == provider).All(r => r.Filter!(provider, "DbDataRunner.Engine", level));
        Assert.Equal(2, rules.Count);
        Assert.False(Writes(null, LogLevel.Debug));
        Assert.True(Writes(null, LogLevel.Information));
        Assert.False(Writes(DbDataHostExtensions.EventLogProvider, LogLevel.Information));
        Assert.True(Writes(DbDataHostExtensions.EventLogProvider, LogLevel.Warning));
        levels.Set(null, LogLevel.Error, TimeSpan.FromMinutes(10), "omar");
        Assert.False(Writes(DbDataHostExtensions.EventLogProvider, LogLevel.Warning));
    }
}
