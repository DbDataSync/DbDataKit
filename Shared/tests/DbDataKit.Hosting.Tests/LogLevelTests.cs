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
        // a rule of the framework's settings that names no provider is replaced by the service's levels
        builder.Logging.AddFilter("DbDataKit.Sweep", LogLevel.Trace);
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
}
