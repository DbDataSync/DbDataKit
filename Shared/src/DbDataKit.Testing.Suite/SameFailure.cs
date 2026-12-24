using DbDataKit.Failures;
using DbDataKit.Secrets;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace DbDataKit.Testing.Suite;

/// <summary>
/// One failure, written through a running service's own logging (its logger factory, with the redactor every service puts in front of it) and its
/// store of details, and the entry every service must write for it. The suites of the console, the Gateway, the Runner and the Workspace each run it
/// on their own service and compare what they captured with <see cref="Expected"/>, so the four write the same entry for the same failure.
/// </summary>
public static class SameFailure
{
    /// <summary>What failed, as the entry names it.</summary>
    public const string Where = "the read of orders";

    /// <summary>
    /// The entry every service writes for the failure, with the id as <c>{id}</c>: the level, the event, the structured fields in order, the text, and the
    /// exception's whole text with the secret redacted.
    /// </summary>
    public static string Expected { get; } = $$"""
        Error {{FailureLog.Event.Id}} {{FailureLog.Event.Name}}
        {{FailureLog.Fields.Where}}={{Where}}
        {{FailureLog.Fields.Id}}={id}
        {{FailureLog.Fields.Words}}={{FailureDetail.ServiceFailedWords}}
        {{FailureLog.Fields.Kind}}=
        {{FailureLog.Fields.Code}}=
        {{FailureLog.Fields.EngineCode}}=
        {OriginalFormat}={{FailureLog.Template}}
        text: {{Where}} failed (failure {id})
        exception: System.InvalidOperationException: The orders could not be read with the key {{Redactor.Replacement}} ---> System.IO.IOException: The disk said no.
        """;

    /// <summary>Writes the failure through <paramref name="services"/>' logger factory with a capture added to it; returns the detail and what was captured.</summary>
    [FailureEdge("the failure a test writes")]
    public static (FailureDetail Detail, string Entry) Write(IServiceProvider services)
    {
        // a value no other test registers, resolved as the process resolves any secret
        var secret = "same-failure-" + Guid.NewGuid().ToString("N");
        Redactor.Process.Register(secret);
        var capture = new Capture();
        var loggers = services.GetRequiredService<ILoggerFactory>();
        loggers.AddProvider(capture);
        var failure = new InvalidOperationException($"The orders could not be read with the key {secret}", new IOException("The disk said no."));

        var detail = FailureLog.Fail(loggers.CreateLogger("DbDataKit.Failures.SameFailure"), failure, Where, services.GetService<IFailureDetails>());
        var entries = capture.Entries.Where(e => e.Contains($"{FailureLog.Fields.Id}={detail.Id}", StringComparison.Ordinal)).ToList();
        if (entries.Count != 1) throw new InvalidOperationException($"The failure {detail.Id} wrote {entries.Count} entries, not one:\n{string.Join("\n\n", capture.Entries)}");
        var entry = entries[0];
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
