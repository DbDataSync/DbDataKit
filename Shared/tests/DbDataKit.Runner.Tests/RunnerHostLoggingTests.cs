using System.Collections.Concurrent;
using DbDataKit.State;
using DbDataKit.Testing.State;
using Microsoft.Extensions.Logging;

namespace DbDataKit.Runner.Tests;

/// <summary>The listener task processes talk to writes its entries through the loggers of the program that hosts the runner.</summary>
public sealed class RunnerHostLoggingTests : IDisposable
{
    private readonly TestStateDatabases _engines = new();
    private readonly string _dir = Directory.CreateTempSubdirectory("runner-logging-").FullName;

    public void Dispose()
    {
        _engines.Dispose();
        Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public async Task The_task_listener_writes_its_entries_through_the_hosts_loggers()
    {
        var entries = new ConcurrentQueue<(string Category, string Message)>();
        using var loggers = LoggerFactory.Create(b => b.SetMinimumLevel(LogLevel.Information).AddProvider(new LineCapture(entries)));
        var state = _engines.Create().Open([.. RunnerNames.EngineModules], new StateScope(Group: RunnerNames.DefaultGroup, Service: RunnerNames.ServiceId));
        var settings = new RunnerHostSettings(Path.Combine(_dir, "runner")) { Channels = ["dev"], TaskHostPath = typeof(RunnerHost).Assembly.Location, Loggers = loggers };

        await using (var host = new RunnerHost(settings, state))
        {
            await host.StartAsync(TestContext.Current.CancellationToken);
            await host.StopAsync(TestContext.Current.CancellationToken);
        }

        Assert.Contains(entries, e => e.Category == "Microsoft.Hosting.Lifetime" && e.Message.StartsWith("Now listening on: ", StringComparison.Ordinal));
    }

    private sealed class LineCapture(ConcurrentQueue<(string Category, string Message)> entries) : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName) => new Logger(categoryName, entries);

        public void Dispose()
        {
        }

        private sealed class Logger(string category, ConcurrentQueue<(string Category, string Message)> entries) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
                entries.Enqueue((category, formatter(state, exception)));
        }
    }
}
