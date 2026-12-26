using Microsoft.Extensions.Logging;

namespace DbDataKit.Hosting;

/// <summary>
/// Writes each entry of a service's loggers as one line to a function: the service's error stream, which the container platform keeps as the service
/// container's log. It has no level of its own: the service's levels decide which entries reach it, as for every provider (<see cref="ServiceLogLevels"/>).
/// A line is <c>Warning: text</c>, with the whole exception after the text when the entry has one.
/// Design: docs/error-handling.md#the-log-a-service-keeps
/// </summary>
public sealed class LineLoggerProvider(Action<string> write) : ILoggerProvider
{
    public ILogger CreateLogger(string categoryName) => new LineLogger(write);

    public void Dispose()
    {
    }

    private sealed class LineLogger(Action<string> write) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            ArgumentNullException.ThrowIfNull(formatter);
            if (!IsEnabled(logLevel)) return;
            write($"{logLevel}: {formatter(state, exception)}" + (exception is null ? "" : $" ({exception})"));
        }
    }
}
