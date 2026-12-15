using DbDataKit.Testing.State;
using DbDataGateway.Server.State;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace DbDataGateway.Tests;

/// <summary>
/// The lease's heartbeat and the end of the host: a heartbeat that is already running when the host is disposed ends before the host's loggers are disposed.
/// A Windows event log logger throws once it is disposed, and a throw from a timer's callback ends the process, so a heartbeat that logged after it crashed the
/// test host on Windows after its last test.
/// </summary>
public sealed class ServingInstanceLeaseTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "dbgateway-lease-" + Guid.NewGuid().ToString("N")[..8]);

    public void Dispose() => DbDataGateway.Tests.Config.TestFolder.Delete(directory);

    [Fact]
    public async Task Disposing_the_host_waits_for_a_heartbeat_under_way_so_it_never_writes_to_a_disposed_logger()
    {
        using var database = TestStateDatabase.Create(TestEngines.AnyServer);
        var state = GatewayState.Open(directory, database.ResolvedSettings);
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var logs = new EventLogLikeProvider(holdOn: "could not be refreshed");
        var services = new ServiceCollection()
            .AddLogging()
            // registered by a factory, as the host registers the event log's provider, so the container disposes it, after the lease that was built with it
            .AddSingleton<ILoggerProvider>(_ => logs)
            .AddSingleton(state)
            .AddSingleton<TimeProvider>(clock)
            .AddSingleton<ServingInstanceLease>()
            .BuildServiceProvider();
        var lease = services.GetRequiredService<ServingInstanceLease>();
        await lease.StartingAsync(TestContext.Current.CancellationToken);

        // the next heartbeat fails (its table is gone) and writes a warning, which the logger holds until the host has been disposed, or would have been
        using (var connection = state.OpenConnection())
        using (var drop = state.Command("serving", connection, "DROP TABLE {table:serving_instance};"))
            drop.ExecuteNonQuery();
        var heartbeat = Task.Run(() => clock.Advance(TimeSpan.FromSeconds(10)), TestContext.Current.CancellationToken);
        Assert.True(logs.Holding.Wait(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken), "The heartbeat wrote no warning.");

        var disposed = Task.Run(services.Dispose, TestContext.Current.CancellationToken);
        // a lease that does not wait lets the host's disposal end here, before the heartbeat writes; one that waits blocks it until the hold is let go
        await Task.WhenAny(disposed, Task.Delay(TimeSpan.FromSeconds(1), TestContext.Current.CancellationToken));
        logs.Release.Set();

        await heartbeat;   // the timer's callback runs on this task: a throw from the logger would end it here
        await disposed;
        Assert.True(logs.Disposed);
        Assert.Contains(logs.Written, m => m.Contains("could not be refreshed", StringComparison.Ordinal));
        Assert.Empty(logs.AfterDispose);
    }

    /// <summary>Stands for the Windows event log's provider: a logger of it throws <see cref="ObjectDisposedException"/> once the provider is disposed.</summary>
    private sealed class EventLogLikeProvider(string holdOn) : ILoggerProvider
    {
        private readonly System.Collections.Concurrent.ConcurrentQueue<string> _written = new();
        private readonly System.Collections.Concurrent.ConcurrentQueue<string> _afterDispose = new();
        private int _held;

        public ManualResetEventSlim Holding { get; } = new();
        public ManualResetEventSlim Release { get; } = new();
        public volatile bool Disposed;

        public IReadOnlyCollection<string> Written => _written;
        public IReadOnlyCollection<string> AfterDispose => _afterDispose;

        public ILogger CreateLogger(string categoryName) => new Logger(this);

        public void Dispose() => Disposed = true;

        private void Write(string message)
        {
            // the first message that matches is held, so the test can dispose the host while it is being written
            if (message.Contains(holdOn, StringComparison.Ordinal) && Interlocked.Exchange(ref _held, 1) == 0)
            {
                Holding.Set();
                Release.Wait(TimeSpan.FromSeconds(60));
            }
            if (Disposed)
            {
                _afterDispose.Enqueue(message);
                throw new ObjectDisposedException("EventLogInternal");
            }
            _written.Enqueue(message);
        }

        private sealed class Logger(EventLogLikeProvider provider) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
                provider.Write(formatter(state, exception));
        }
    }
}
