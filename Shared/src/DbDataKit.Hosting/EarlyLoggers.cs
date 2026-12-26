using Microsoft.Extensions.Logging;

namespace DbDataKit.Hosting;

/// <summary>
/// Loggers for the parts a service makes before its host is built (its outbound gate, the checks of its connections), so that what they write goes
/// through the host's logger factory like every other entry: to the service's log (<c>logs.db</c>), to its error stream, at its levels. Give it to the
/// host as <see cref="DbDataHostOptions.EarlyLoggers"/>; once the host's factory is made, the entries written before are written through it in their
/// order, and every later entry goes straight to it. At most <see cref="MaxHeld"/> entries are held before that; the host's log says how many more
/// were left out.
/// Design: docs/error-handling.md#the-log-a-service-keeps
/// </summary>
public sealed class EarlyLoggers
{
    /// <summary>The most entries held until the host's logger factory is made.</summary>
    public const int MaxHeld = 1000;

    private readonly object _gate = new();
    private readonly List<(string Category, Action<ILogger> Write)> _held = [];
    private int _left;
    private ILoggerFactory? _factory;

    /// <summary>A logger of this name, which writes through the host's logger factory once it is made.</summary>
    public ILogger CreateLogger(string categoryName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(categoryName);
        return new EarlyLogger(this, categoryName);
    }

    /// <summary>
    /// A function that writes each line it is given as an entry of the logger <paramref name="categoryName"/> at <paramref name="level"/>, for a part
    /// that reports through a callback of lines.
    /// </summary>
    public Action<string> Lines(string categoryName, LogLevel level = LogLevel.Information)
    {
        var logger = CreateLogger(categoryName);
        return line => logger.Log(level, "{Line}", line);
    }

    /// <summary>Writes the entries held so far through <paramref name="factory"/>, and every later entry; returns the factory. A later factory replaces an earlier one.</summary>
    internal ILoggerFactory Attach(ILoggerFactory factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        lock (_gate)
        {
            _factory = factory;
            foreach (var (category, write) in _held) write(factory.CreateLogger(category));
            _held.Clear();
            if (_left > 0)
                factory.CreateLogger(typeof(EarlyLoggers).FullName!).LogWarning("{Count} entries written before the host started were left out: only the first {Held} are kept.", _left, MaxHeld);
            _left = 0;
        }
        return factory;
    }

    private sealed class EarlyLogger(EarlyLoggers owner, string category) : ILogger
    {
        private Bound? _inner;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => Inner()?.BeginScope(state);

        public bool IsEnabled(LogLevel logLevel) => Inner() is { } inner ? inner.IsEnabled(logLevel) : logLevel != LogLevel.None;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (Inner() is { } inner)
            {
                inner.Log(logLevel, eventId, state, exception, formatter);
                return;
            }
            lock (owner._gate)
            {
                // the factory may have been made while this entry waited for the lock
                if (owner._factory is not null)
                {
                    owner._factory.CreateLogger(category).Log(logLevel, eventId, state, exception, formatter);
                    return;
                }
                if (owner._held.Count >= MaxHeld)
                {
                    owner._left++;
                    return;
                }
                owner._held.Add((category, logger => logger.Log(logLevel, eventId, state, exception, formatter)));
            }
        }

        private ILogger? Inner()
        {
            var factory = Volatile.Read(ref owner._factory);
            if (factory is null) return null;
            var known = Volatile.Read(ref _inner);
            if (known is not null && ReferenceEquals(known.Factory, factory)) return known.Logger;
            var logger = factory.CreateLogger(category);
            Volatile.Write(ref _inner, new Bound(factory, logger));
            return logger;
        }

        private sealed record Bound(ILoggerFactory Factory, ILogger Logger);
    }
}
