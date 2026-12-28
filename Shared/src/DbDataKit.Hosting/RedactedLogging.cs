using DbDataKit.Secrets;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace DbDataKit.Hosting;

/// <summary>
/// Every logger of a host passes its message and its exception's whole text (<c>ex.ToString()</c>, inner exceptions included) through the
/// redactor, so a secret the process resolved never reaches a log line. <see cref="DbDataHostExtensions.UseDbDataHost"/> adds it with the
/// process's redactor (<see cref="Redactor.Process"/>).
/// Design: docs/error-handling.md#error-handling
/// </summary>
public static class RedactedLogging
{
    /// <summary>Replaces the logger factory registered so far with one whose loggers redact; a second call changes nothing.</summary>
    public static void Add(IServiceCollection services, IRedactor redactor)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(redactor);
        if (services.Any(d => d.ServiceType == typeof(Marker))) return;
        var original = services.LastOrDefault(d => d.ServiceType == typeof(ILoggerFactory))
            ?? throw new InvalidOperationException("Logging is not configured: the host has no logger factory to redact.");
        services.Remove(original);
        services.AddSingleton<Marker>();
        services.AddSingleton<ILoggerFactory>(sp => new RedactingLoggerFactory(Create(sp, original), redactor));
    }

    internal static ILoggerFactory Create(IServiceProvider services, ServiceDescriptor original) =>
        original.ImplementationInstance as ILoggerFactory
        ?? original.ImplementationFactory?.Invoke(services) as ILoggerFactory
        ?? (original.ImplementationType is { } type
            ? (ILoggerFactory)ActivatorUtilities.CreateInstance(services, type)
            : throw new InvalidOperationException("The host's logger factory is registered in a way that cannot be wrapped."));

    private sealed class Marker;
}

/// <summary>Wraps every logger so message text and exception text pass through the redactor.</summary>
internal sealed class RedactingLoggerFactory(ILoggerFactory inner, IRedactor redactor) : ILoggerFactory
{
    public ILogger CreateLogger(string categoryName) => new RedactingLogger(inner.CreateLogger(categoryName), redactor);
    public void AddProvider(ILoggerProvider provider) => inner.AddProvider(provider);
    public void Dispose() => inner.Dispose();
}

internal sealed class RedactingLogger(ILogger inner, IRedactor redactor) : ILogger
{
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => inner.BeginScope(state);

    public bool IsEnabled(LogLevel logLevel) => inner.IsEnabled(logLevel);

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        if (!inner.IsEnabled(logLevel)) return;

        string message = formatter(state, exception);
        string redacted = redactor.Redact(message);

        Exception? safeException = exception;
        if (exception is not null)
        {
            string text = exception.ToString();
            string redactedText = redactor.Redact(text);
            if (!string.Equals(text, redactedText, StringComparison.Ordinal))
                safeException = new RedactedException(exception.GetType().FullName ?? exception.GetType().Name, redactor.Redact(exception.Message), redactedText);
        }

        if (string.Equals(message, redacted, StringComparison.Ordinal))
            inner.Log(logLevel, eventId, state, safeException, formatter); // unchanged: keep the structured state
        else if (state is IReadOnlyList<KeyValuePair<string, object?>> values)
            inner.Log(logLevel, eventId, new RedactedState(values, redactor, redacted), safeException, static (text, _) => text.ToString()); // the fields stay searchable
        else
            inner.Log(logLevel, eventId, redacted, safeException, static (text, _) => text);
    }
}

/// <summary>A log entry's structured values with each text value redacted, and the redacted message as its text.</summary>
internal sealed class RedactedState(IReadOnlyList<KeyValuePair<string, object?>> values, IRedactor redactor, string message) : IReadOnlyList<KeyValuePair<string, object?>>
{
    private readonly KeyValuePair<string, object?>[] _values = [.. values.Select(v => v.Key == "{OriginalFormat}" || v.Value is not string text ? v : new KeyValuePair<string, object?>(v.Key, redactor.Redact(text)))];

    public int Count => _values.Length;

    public KeyValuePair<string, object?> this[int index] => _values[index];

    public IEnumerator<KeyValuePair<string, object?>> GetEnumerator() => ((IEnumerable<KeyValuePair<string, object?>>)_values).GetEnumerator();

    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();

    public override string ToString() => message;
}

/// <summary>
/// Stands in, in a log line, for an exception whose text carried a secret: its whole text redacted (the type, the message, the inner exceptions
/// and the stacks), so the log keeps everything but the secret. The exception itself goes on unchanged to whoever handles it.
/// </summary>
public sealed class RedactedException(string originalType, string message, string fullText) : Exception(message)
{
    /// <summary>The full name of the exception's type, as it was thrown.</summary>
    public string OriginalType { get; } = originalType;

    public override string ToString() => fullText;
}
