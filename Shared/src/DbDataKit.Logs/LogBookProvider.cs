using DbDataKit.Failures;
using Microsoft.Extensions.Logging;

namespace DbDataKit.Logs;

/// <summary>
/// The logging provider that writes a service's entries to its log (<see cref="LogBook"/>): every entry at the level the log's levels give its logger
/// (<see cref="LogLevels.LowestFor"/>) or above, with its whole exception, read again for each entry, so a level an administrator sets while the service
/// runs takes effect at once. A failure's entry (<see cref="FailureLog"/>) is written with its id, and its detail is kept for <c>failure show</c>.
/// Design: docs/error-handling.md#the-log-a-service-keeps
/// </summary>
[ProviderAlias("LogBook")]
public sealed class LogBookProvider(LogBook book, TimeProvider? time = null) : ILoggerProvider
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    public ILogger CreateLogger(string categoryName) => new LogBookLogger(book, categoryName, _time);

    // the log is the service's to close: a provider ends with the logger factory, and the log with the service
    public void Dispose()
    {
    }

    private sealed class LogBookLogger(LogBook book, string category, TimeProvider time) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None && logLevel >= book.Levels.LowestFor(category);

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            // a failure's detail is kept at every level, as the failure path keeps it in its store
            var failureId = FailureIdOf(state);
            if (state is FailureEntry entry) book.Keep(entry.Detail);
            else if (exception is KeptFailureException kept) book.Keep(kept.Detail);
            if (!IsEnabled(logLevel)) return;
            book.Append(time.GetUtcNow(), logLevel, category, eventId, formatter(state, exception), exception?.ToString(), failureId);
        }

        // the failure's id from its entry's values, whichever logger passed them on (a redacting logger gives its own copy of the values)
        private static string? FailureIdOf<TState>(TState state)
        {
            if (state is FailureEntry entry) return entry.Detail.Id;
            if (state is not IReadOnlyList<KeyValuePair<string, object?>> values) return null;
            foreach (var value in values)
                if (value.Key == FailureLog.Fields.Id && value.Value is string id) return id;
            return null;
        }
    }
}
