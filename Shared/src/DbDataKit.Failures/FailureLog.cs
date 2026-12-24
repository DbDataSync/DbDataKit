using System.Collections;
using DbDataKit.Connections;
using DbDataKit.Secrets;
using Microsoft.Extensions.Logging;

namespace DbDataKit.Failures;

/// <summary>
/// The one path an exception takes at an edge of a service: the point just before it would end a request, a run, a step or a background loop, or reach a
/// person. <see cref="Fail"/> gives the failure its id and the words a person is shown (<see cref="FailureDetail"/>), keeps the detail where the service keeps
/// them, and writes one log entry: the whole exception, at <see cref="LogLevel.Error"/> unless the edge says otherwise, with the failure's fields as
/// structured values (<see cref="Fields"/>). Every service writes the same entry for the same failure, so a log sink can search and count failures by
/// their fields, and the service's log settings decide which entries are written.
/// Design: docs/error-handling.md#one-path-for-every-failure
/// </summary>
public static class FailureLog
{
    /// <summary>The event every failure's entry carries, whichever service and category wrote it.</summary>
    public static readonly EventId Event = new(5000, "Failure");

    /// <summary>The entry's text: what failed and the id. The exception follows it in every sink; the words a person was shown are the field <see cref="Fields.Words"/>.</summary>
    public const string Template = "{" + Fields.Where + "} failed (failure {" + Fields.Id + "})";

    /// <summary>The names of the entry's structured values.</summary>
    public static class Fields
    {
        public const string Id = "FailureId";
        public const string Where = "FailureWhere";
        public const string Words = "FailureWords";
        public const string Kind = "FailureKind";
        public const string Code = "FailureCode";
        public const string EngineCode = "FailureEngineCode";
    }

    /// <summary>
    /// The failure of <paramref name="exception"/> in <paramref name="where"/> (what failed: a request's method and path, a run's step, a loop's work; never a
    /// value): its detail with a new id is kept in <paramref name="keep"/> when the service keeps details there, and one entry with the whole exception is
    /// written to <paramref name="log"/>. The caller answers with the detail's words and id (<see cref="FailureDetail.Answer"/>, <see cref="FailureDetail.ToldOf"/>).
    /// </summary>
    public static FailureDetail Fail(this ILogger log, Exception exception, string where, IFailureDetails? keep = null, LogLevel level = LogLevel.Error,
        IRedactor? redactor = null, FailureClassifier? classifier = null, TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(log);
        var detail = FailureDetail.From(exception, where, redactor, classifier, time);
        keep?.Keep(detail);
        Write(log, detail, exception, level);
        return detail;
    }

    /// <summary>
    /// A failure another process met and sent here as its detail (a task's process sends its own to the runner that keeps it with the run): kept in
    /// <paramref name="keep"/> when given, and written as the same entry, with an exception that stands in for the one the other process held (<see cref="KeptFailureException"/>).
    /// </summary>
    public static void Received(this ILogger log, FailureDetail detail, IFailureDetails? keep = null, LogLevel level = LogLevel.Error)
    {
        ArgumentNullException.ThrowIfNull(log);
        ArgumentNullException.ThrowIfNull(detail);
        keep?.Keep(detail);
        Write(log, detail, new KeptFailureException(detail), level);
    }

    /// <summary>
    /// The detail of a failure in a process that has no log of its own to write (a task's process): it sends the detail to the service that keeps it, which
    /// writes the entry with <see cref="Received"/>.
    /// </summary>
    public static FailureDetail Detail(Exception exception, string where, IRedactor? redactor = null, TimeProvider? time = null) =>
        FailureDetail.From(exception, where, redactor, time: time);

    /// <summary>The one place a failure's entry is written.</summary>
    private static void Write(ILogger log, FailureDetail detail, Exception exception, LogLevel level)
    {
        if (!log.IsEnabled(level)) return;
        var entry = new FailureEntry(detail);
        log.Log(level, Event, entry, exception, static (state, _) => state.ToString());
    }
}

/// <summary>
/// The structured values of a failure's entry, in the shape every logging provider reads (<c>{OriginalFormat}</c> last). <see cref="Detail"/> is the whole
/// detail, for a sink that keeps it; the values hold only the detail's id, where, words, kind and codes.
/// </summary>
public sealed class FailureEntry(FailureDetail detail) : IReadOnlyList<KeyValuePair<string, object?>>
{
    public FailureDetail Detail { get; } = detail;

    private KeyValuePair<string, object?>[] Values => _values ??=
    [
        new(FailureLog.Fields.Where, Detail.Where),
        new(FailureLog.Fields.Id, Detail.Id),
        new(FailureLog.Fields.Words, Detail.Words),
        new(FailureLog.Fields.Kind, Detail.Kind),
        new(FailureLog.Fields.Code, Detail.Code),
        new(FailureLog.Fields.EngineCode, Detail.EngineCode),
        new("{OriginalFormat}", FailureLog.Template),
    ];

    private KeyValuePair<string, object?>[]? _values;

    public int Count => Values.Length;

    public KeyValuePair<string, object?> this[int index] => Values[index];

    public IEnumerator<KeyValuePair<string, object?>> GetEnumerator() => ((IEnumerable<KeyValuePair<string, object?>>)Values).GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    public override string ToString() => $"{Detail.Where} failed (failure {Detail.Id})";
}

/// <summary>
/// Stands in, in a log entry, for an exception another process held: its text is the chain the detail kept (each exception's type, message and stack,
/// outermost first), already redacted by the process that made it and again by the one that received it.
/// </summary>
public sealed class KeptFailureException(FailureDetail detail)
    : Exception(detail.Exceptions.Count > 0 ? detail.Exceptions[0].Message : detail.Words)
{
    public FailureDetail Detail { get; } = detail;

    public override string ToString() => string.Join(Environment.NewLine + " ---> ",
        Detail.Exceptions.Select(e => (e.Type.Length == 0 ? e.Message : $"{e.Type}: {e.Message}") + (e.StackTrace is { Length: > 0 } stack ? Environment.NewLine + stack : "")));
}
