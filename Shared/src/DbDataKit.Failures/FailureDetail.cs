using System.Data.Common;
using DbDataKit.Connections;
using DbDataKit.Dialect;
using DbDataKit.Secrets;

namespace DbDataKit.Failures;

/// <summary>One exception of a failure's chain: its type, its message and its stack, redacted.</summary>
public sealed record FailureException(string Type, string Message, string? StackTrace);

/// <summary>
/// What an administrator reads about one failure. <see cref="Words"/> and <see cref="Id"/> are what everyone else gets; the rest is the
/// detail: every exception of the chain, outermost first (the inner exceptions of an <see cref="AggregateException"/> each in turn), and,
/// for a database, the engine's own message and code. Every text has passed through the redactor; a value of a row (a duplicate key in a
/// constraint's message) can still be in it, which is why only an administrator reads the detail.
/// Design: docs/error-handling.md#error-handling
/// </summary>
public sealed record FailureDetail(
    string Id,
    DateTimeOffset At,
    string Where,
    string Words,
    string? Kind,
    string? Code,
    string? EngineMessage,
    string? EngineCode,
    IReadOnlyList<FailureException> Exceptions)
{
    /// <summary>The words and the id together, as an answer shows them: <c>The statement was not accepted by the server. [db 42703] (failure 7f3a...)</c>.</summary>
    public string Answer => $"{Words} (failure {Id})";

    /// <summary>The words of a failure that did not come from a driver: our own code failed, and the detail says where.</summary>
    public const string ServiceFailedWords = "The service could not complete the request.";

    /// <summary>The most exceptions of one chain kept in a detail; a longer chain keeps its first ones and says how many were left out.</summary>
    public const int MaxExceptions = 20;

    /// <summary>
    /// The detail of <paramref name="exception"/>, with a new id. A driver's failure (a <see cref="ConnectionFailureException"/>, or a
    /// <see cref="DbException"/> anywhere in the chain) gets its classified words, kind and code; any other failure gets
    /// <see cref="ServiceFailedWords"/>. <paramref name="where"/> names what failed (a request's method and path, a run's step), never a value.
    /// </summary>
    public static FailureDetail From(Exception exception, string where, IRedactor? redactor = null, FailureClassifier? classifier = null, TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(exception);
        var redact = redactor ?? Redactor.Process;
        var chain = Chain(exception).ToList();

        var failure = chain.OfType<ConnectionFailureException>().FirstOrDefault()?.Failure;
        var driver = chain.OfType<DbException>().FirstOrDefault();
        if (failure is null && driver is not null) failure = (classifier ?? new FailureClassifier()).Classify(driver, new EngineId("db"));

        var kept = chain.Take(MaxExceptions)
            .Select(e => new FailureException(e.GetType().FullName ?? e.GetType().Name, redact.Redact(e.Message), e.StackTrace is { } stack ? redact.Redact(stack) : null))
            .ToList();
        if (chain.Count > MaxExceptions) kept.Add(new FailureException("", $"{chain.Count - MaxExceptions} more inner exceptions are not kept.", null));

        return new FailureDetail(
            Id: Guid.NewGuid().ToString("N"),
            At: (time ?? TimeProvider.System).GetUtcNow(),
            Where: redact.Redact(where),
            Words: failure?.PublicMessage ?? ServiceFailedWords,
            Kind: failure?.Kind.ToString(),
            Code: failure?.Code,
            EngineMessage: driver is null ? null : redact.Redact(driver.Message),
            EngineCode: driver is null ? null : driver.SqlState ?? failure?.Code ?? driver.ErrorCode.ToString(System.Globalization.CultureInfo.InvariantCulture),
            Exceptions: kept);
    }

    /// <summary>
    /// Whether the chain of <paramref name="exception"/> holds text from outside the process: a driver's failure, the network's or a file system's, whose message can quote a value of a row or a path.
    /// The message of any other exception was written by code in this process (a refusal, a bug), and every <c>catch</c> that throws its own exception passes the caught one as the inner exception, so a message that
    /// quotes an outside system's text still has that system's exception in its chain.
    /// Design: docs/error-handling.md#who-reads-a-failures-detail
    /// </summary>
    public static bool HoldsOutsideText(Exception exception) =>
        Chain(exception).Any(e => e is DbException or ConnectionFailureException or System.Net.Http.HttpRequestException or System.Net.Sockets.SocketException or System.IO.IOException or UnauthorizedAccessException or System.Net.WebException);

    /// <summary>
    /// What a reader who is not an administrator is told of a failure, before its id: the classified words when the chain holds text from outside the process (<see cref="HoldsOutsideText"/>), otherwise the
    /// outermost exception's type and message. A service's answer to a request uses <see cref="Words"/> alone; a run's record, read by the people who run its tasks, uses this.
    /// </summary>
    public string ToldOf(Exception exception) => HoldsOutsideText(exception) || Kind is not null ? Words : $"{exception.GetType().Name}: {exception.Message}";

    /// <summary>The exception and its inner exceptions, outermost first; each inner exception of an <see cref="AggregateException"/> with its own chain.</summary>
    private static IEnumerable<Exception> Chain(Exception exception)
    {
        var seen = new HashSet<Exception>(ReferenceEqualityComparer.Instance);
        var pending = new Stack<Exception>();
        pending.Push(exception);
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            if (!seen.Add(current)) continue;
            yield return current;
            if (current is AggregateException aggregate)
                for (var i = aggregate.InnerExceptions.Count - 1; i >= 0; i--) pending.Push(aggregate.InnerExceptions[i]);
            else if (current.InnerException is { } inner) pending.Push(inner);
        }
    }
}

/// <summary>
/// A failure's detail as a JSON document: how a task sends it to the runner that keeps it with the run, and how a run's store keeps it. The names are
/// the ones the operation <c>failure show</c> answers with (snake_case), so a stored detail reads the same as an answered one.
/// </summary>
public static class FailureDetailJson
{
    private static readonly System.Text.Json.JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.Never,
    };

    /// <summary>The longest text of one exception's message or stack that is kept; a longer one is cut and says so, so one detail stays small enough to store and send.</summary>
    public const int MaxTextLength = 16 * 1024;

    public static string Write(FailureDetail detail) => System.Text.Json.JsonSerializer.Serialize(detail, Options);

    /// <summary>The detail in <paramref name="json"/>, or null when it is not one (a document of another shape, or one with no id).</summary>
    public static FailureDetail? Read(string json)
    {
        try
        {
            var detail = System.Text.Json.JsonSerializer.Deserialize<FailureDetail>(json, Options);
            return detail is { Id.Length: > 0, Words: not null, Where: not null } ? detail with { Exceptions = detail.Exceptions ?? [] } : null;
        }
        catch (System.Text.Json.JsonException)
        {
            // not a detail: the caller says so in its own words
            return null;
        }
    }

    /// <summary>
    /// The detail passed through <paramref name="redactor"/> again, each text cut at <see cref="MaxTextLength"/>: what a service does with a detail another process made, since this
    /// process may know secrets the other did not (a runner resolves the logins of hosted connections, which a task never sees).
    /// </summary>
    public static FailureDetail Redacted(FailureDetail detail, IRedactor? redactor = null)
    {
        ArgumentNullException.ThrowIfNull(detail);
        var redact = redactor ?? Redactor.Process;
        string Text(string text) => Cut(redact.Redact(text));
        string? Maybe(string? text) => text is null ? null : Text(text);
        return detail with
        {
            Where = Text(detail.Where),
            Words = Text(detail.Words),
            EngineMessage = Maybe(detail.EngineMessage),
            Exceptions = [.. (detail.Exceptions ?? []).Take(FailureDetail.MaxExceptions + 1).Select(e => new FailureException(Cut(e.Type), Text(e.Message), Maybe(e.StackTrace)))],
        };
    }

    private static string Cut(string text) => text.Length <= MaxTextLength ? text : text[..MaxTextLength] + $" ... ({text.Length - MaxTextLength} more characters are not kept)";
}
