using DbDataKit.Secrets;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace DbDataKit.Failures.Testing;

/// <summary>
/// One failure, written through a running service's own logging (its logger factory, with the redactor every service puts in front of it) and its
/// store of details, and the entry every service must write for it. The suites of the console, the Gateway, the Runner and the Workspace each run it
/// on their own service and compare what they captured with <see cref="Expected"/>, so the four write the same entry for the same failure.
/// This file is compiled into each of those suites.
/// </summary>
public static class SameFailure
{
    /// <summary>What failed, as the entry names it.</summary>
    public const string Where = "the read of orders";

    /// <summary>
    /// The entry every service writes for the failure, with the id as <c>{id}</c>: the level, the event, the structured fields in order, the text, and the
    /// exception's whole text with the secret redacted.
    /// </summary>
    public const string Expected = """
        Error 5000 Failure
        FailureWhere=the read of orders
        FailureId={id}
        FailureWords=The service could not complete the request.
        FailureKind=
        FailureCode=
        FailureEngineCode=
        {OriginalFormat}={FailureWhere} failed (failure {FailureId})
        text: the read of orders failed (failure {id})
        exception: System.InvalidOperationException: The orders could not be read with the key *** ---> System.IO.IOException: The disk said no.
        """;

    /// <summary>Writes the failure through <paramref name="services"/>' logger factory with a capture added to it; returns the detail and what was captured.</summary>
    public static (FailureDetail Detail, string Entry) Write(IServiceProvider services)
    {
        // a value no other test registers, resolved as the process resolves any secret
        var secret = "same-failure-" + Guid.NewGuid().ToString("N");
        Redactor.Process.Register(secret);
        var capture = new Capture();
        var loggers = services.GetRequiredService<ILoggerFactory>();
        loggers.AddProvider(capture);
        Exception failure;
        try
        {
            try { throw new IOException("The disk said no."); }
            catch (IOException ex) { throw new InvalidOperationException($"The orders could not be read with the key {secret}", ex); }
        }
        catch (InvalidOperationException ex) { failure = ex; }

        var detail = FailureLog.Fail(loggers.CreateLogger("DbDataKit.Failures.SameFailure"), failure, Where, services.GetService<IFailureDetails>());
        var entry = Assert.Single(capture.Entries, e => e.Contains($"FailureId={detail.Id}", StringComparison.Ordinal));
        return (detail, entry.Replace(detail.Id, "{id}", StringComparison.Ordinal));
    }

    /// <summary>The entry as <see cref="Expected"/> shows it: the exception's text without its stacks.</summary>
    private sealed class Capture : ILoggerProvider
    {
        public List<string> Entries { get; } = [];

        public ILogger CreateLogger(string categoryName) => new Logger(this, categoryName);

        public void Dispose()
        {
        }

        private sealed class Logger(Capture capture, string category) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                if (category != "DbDataKit.Failures.SameFailure") return;
                var fields = state as IReadOnlyList<KeyValuePair<string, object?>> ?? [];
                var exceptionText = string.Join(" ---> ", (exception?.ToString() ?? "").Split('\n')
                    .Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith("at ", StringComparison.Ordinal) && !l.StartsWith("--- ", StringComparison.Ordinal))
                    .Select(l => l.StartsWith("--->", StringComparison.Ordinal) ? l[4..].Trim() : l));
                var lines = new List<string> { $"{logLevel} {eventId.Id} {eventId.Name}" };
                lines.AddRange(fields.Select(f => $"{f.Key}={f.Value}"));
                lines.Add($"text: {formatter(state, exception)}");
                lines.Add($"exception: {exceptionText}");
                lock (capture.Entries) capture.Entries.Add(string.Join("\n", lines));
            }
        }
    }
}
