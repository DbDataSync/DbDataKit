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
