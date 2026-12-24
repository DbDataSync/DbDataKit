using Microsoft.Extensions.Logging;

namespace DbDataKit.Failures.Tests;

/// <summary>
/// The one path of a failure: it gets its id and its words, is kept where the service keeps details, and is written to the log as one entry with the
/// whole exception, its id and its fields, at the level the service's settings allow.
/// </summary>
public sealed class FailureLogTests
{
    private sealed record Entry(LogLevel Level, EventId Event, IReadOnlyList<KeyValuePair<string, object?>> Fields, string Text, Exception? Exception);

    private sealed class Capture(LogLevel minimum = LogLevel.Trace) : ILogger
    {
        public List<Entry> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= minimum;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Entries.Add(new Entry(logLevel, eventId, state as IReadOnlyList<KeyValuePair<string, object?>> ?? [], formatter(state, exception), exception));
    }

    [Fact]
    public void A_failure_is_kept_and_written_once_with_its_id_fields_and_whole_exception()
    {
        var log = new Capture();
        var store = new Kept();
        var thrown = new InvalidOperationException("the orders could not be read", new IOException("the disk said no"));

        var detail = log.Fail(thrown, "the read of orders", store);

        Assert.Same(detail, store.Find(detail.Id));
        var entry = Assert.Single(log.Entries);
        Assert.Equal(LogLevel.Error, entry.Level);
        Assert.Equal(FailureLog.Event, entry.Event);
        Assert.Same(thrown, entry.Exception);
        Assert.Equal($"the read of orders failed (failure {detail.Id})", entry.Text);
        Assert.Equal(
            [FailureLog.Fields.Where, FailureLog.Fields.Id, FailureLog.Fields.Words, FailureLog.Fields.Kind, FailureLog.Fields.Code, FailureLog.Fields.EngineCode, "{OriginalFormat}"],
            entry.Fields.Select(f => f.Key));
        Assert.Equal(detail.Id, entry.Fields.Single(f => f.Key == FailureLog.Fields.Id).Value);
        Assert.Equal(FailureLog.Template, entry.Fields.Single(f => f.Key == "{OriginalFormat}").Value);
    }

    [Fact]
    public void A_level_the_log_leaves_out_writes_nothing_and_the_detail_is_still_kept()
    {
        var log = new Capture(LogLevel.Error);
        var store = new Kept();

        var detail = log.Fail(new TimeoutException("no answer"), "a look at the peers", store, LogLevel.Warning);

        Assert.Empty(log.Entries);
        Assert.Same(detail, store.Find(detail.Id));
    }

    [Fact]
    public void A_detail_another_process_made_is_written_with_its_exceptions_text()
    {
        var log = new Capture();
        var made = FailureLog.Detail(new InvalidOperationException("the step broke", new IOException("the disk said no")), "the step load");

        log.Received(made);

        var entry = Assert.Single(log.Entries);
        Assert.Equal(made.Id, entry.Fields.Single(f => f.Key == FailureLog.Fields.Id).Value);
        var text = entry.Exception!.ToString();
        Assert.Contains("the step broke", text, StringComparison.Ordinal);
        Assert.Contains("the disk said no", text, StringComparison.Ordinal);
    }

    // where a test keeps the details it is given; a service keeps them in its log (DbDataKit.Logs)
    private sealed class Kept : IFailureDetails
    {
        private readonly List<FailureDetail> _details = [];

        public void Keep(FailureDetail detail) => _details.Add(detail);

        public FailureDetail? Find(string id) => _details.LastOrDefault(d => d.Id == id);

        public IReadOnlyList<FailureDetail> Recent(int count) => [.. Enumerable.Reverse(_details).Take(count)];
    }
}
