using System.ComponentModel;
using System.Text.Json.Nodes;
using DbDataKit.Cli;
using DbDataKit.Failures;
using DbDataKit.Logs;
using DbDataKit.Operations;
using DbDataKit.Web.Trust;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;

namespace DbDataKit.Web;

/// <summary>The input of <c>failure show</c>.</summary>
public sealed record FailureShowInput(
    [property: Description("The failure's id: the text after 'failure' in an answer, a run or a log line, such as 7f3a09c2...")] string Failure);

/// <summary>The input of <c>log search</c>.</summary>
public sealed record LogSearchInput(
    [property: Description("The earliest time, inclusive: an ISO 8601 time such as 2026-12-24T09:00:00Z, or how long ago such as 1h, 30m or 2d. The last hour when no filter is given.")] string? From = null,
    [property: Description("The latest time, exclusive, written the same way; now when left out.")] string? To = null,
    [property: Description("The lowest level: trace, debug, information, warning, error or critical.")] string? Level = null,
    [property: Description("The logger's name, matching every name under it (DbDataKit.Runner matches DbDataKit.Runner.TaskExecutor).")] string? Category = null,
    [property: Description("The id of a failure: its entry.")] string? Failure = null,
    [property: Description("A piece of the message or the exception, letter case ignored.")] string? Text = null,
    [property: Description("newest (the default), oldest, or level (the highest first).")] string? Sort = null,
    [property: Description("Count the entries found by level, category or hour; only the total when left out.")] string? CountBy = null,
    [property: Description("How many entries: 1 to 1000, 100 when left out.")] int? Limit = null,
    [property: Description("Only the entries numbered below this one: the next page of a search sorted newest first.")] long? Before = null);

/// <summary>One entry of a service's log, as <c>log search</c> answers it.</summary>
/// <param name="Id">Its number: a later entry has a higher one.</param>
/// <param name="At">When it was written.</param>
/// <param name="Level">trace, debug, information, warning, error or critical.</param>
/// <param name="Category">The logger that wrote it.</param>
/// <param name="Event">Its event's name or number, when it has one.</param>
/// <param name="Message">Its text, redacted.</param>
/// <param name="Exception">The whole exception it carries, redacted.</param>
/// <param name="Failure">The id of the failure it writes, which <c>failure show</c> reads.</param>
public sealed record LogSearchLine(long Id, DateTimeOffset At, string Level, string Category, string? Event, string Message, string? Exception, string? Failure);

/// <summary>What <c>log search</c> found: the entries, how many matched in all, and the counts asked for.</summary>
public sealed record LogSearchFound(IReadOnlyList<LogSearchLine> Entries, long Total, IReadOnlyList<LogCount> Counts);

/// <summary>
/// The operation every service serves to read one of its failures by id: <c>failure show</c>, for an administrator of the service, which answers the whole detail (the exceptions, their stacks and a
/// database's own message, redacted). Everyone else is shown the classified words and the id, which they give an administrator. A service serves it as its other operations (a route, an MCP tool,
/// an agent tool) and as the screens' route <c>GET /api/v1/failures/{id}</c> (<see cref="MapFailureRoute"/>).
/// Design: docs/error-handling.md#who-reads-a-failures-detail
/// </summary>
/// <param name="failures">Where the service keeps its failures: its log, and for a Runner the details kept with its runs as well.</param>
/// <param name="logs">The service's log, which <c>log search</c> searches; <paramref name="failures"/> when that is the log.</param>
public sealed class FailureOperations(IFailureDetails failures, LogBook? logs = null)
{
    private readonly LogBook? _logs = logs ?? failures as LogBook;

    /// <summary>The route the screens read a failure's detail on.</summary>
    public const string Route = "/api/v1/failures/{id}";

    // the detail can quote a value of a row (a duplicate key in a constraint's message), so an agent's data rules decide whether it may read it
    private const Traits Reads = Traits.ReadsDefinitions | Traits.ReadsData;

    public Operation<FailureShowInput, FailureDetail> FailureShow => new("failure", "show",
        "Shows the detail of one of this service's failures by its id: the exceptions, their stacks and a database's own message, redacted", EffectClass.OfflineOnly,
        (_, input, _) =>
        {
            var id = input.Failure.Trim();
            return Task.FromResult(failures.Find(id) ?? throw new OperationFailedException(
                $"There is no failure {id} on this service: the id is not one it gave, or the failure is older than what it keeps (a request's for the days it keeps its log, a run's for as long as the run is kept).")
            {
                Reason = OperationFailures.NotFound,
            });
        })
    {
        Needs = [Need.OnServer(OperationRoles.Admin)],
        Traits = Reads,
        TargetInput = ["failure"],
        Text = Describe,
    };

    /// <summary>
    /// <c>log search</c>: the entries of the service's log (<see cref="LogBook"/>) that match the filters, sorted, with how many matched and, when asked, their counts by level,
    /// logger or hour. For an administrator of the service, as <c>failure show</c>: an entry holds a whole exception, which can quote a value of a row.
    /// Design: docs/error-handling.md#the-log-a-service-keeps
    /// </summary>
    public Operation<LogSearchInput, LogSearchFound> LogSearch => new("log", "search",
        "Searches this service's log by time, level, logger, failure id and text; sorts the entries and counts them by level, logger or hour", EffectClass.OfflineOnly,
        (_, input, _) =>
        {
            if (_logs is not { } book) throw new OperationFailedException("This service keeps no log of its own.");
            var now = DateTimeOffset.UtcNow;
            var query = Query(input, now);
            var found = book.Search(query);
            return Task.FromResult(new LogSearchFound(
                [.. found.Entries.Select(e => new LogSearchLine(e.Id, e.At, LogSettings.NameOf(e.Level), e.Category,
                    e.EventName ?? (e.EventId == 0 ? null : e.EventId.ToString(System.Globalization.CultureInfo.InvariantCulture)), e.Message, e.Exception, e.FailureId))],
                found.Total, found.Counts));
        })
    {
        Needs = [Need.OnServer(OperationRoles.Admin)],
        Traits = Reads,
        Text = DescribeFound,
    };

    /// <summary>The operations, in the order of a service's golden list.</summary>
    public IReadOnlyList<Operation> All => [FailureShow, LogSearch];

    /// <summary>The search an input asks for. With no filter at all it is the last hour, so a bare search reads a little, not the whole log.</summary>
    public static LogQuery Query(LogSearchInput input, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(input);
        var from = Time(input.From, now, "from");
        var to = Time(input.To, now, "to");
        if (from is { } f && to is { } t && f >= t) throw new OperationFailedException("from is before to.");
        LogLevel? level = input.Level is null ? null
            : LogSettings.LevelOf(input.Level) ?? throw new OperationFailedException($"'{input.Level}' is not a level: {string.Join(", ", LogSettings.Levels)}.");
        var sort = input.Sort?.Trim().ToLowerInvariant() switch
        {
            null or "" or "newest" => LogSort.Newest,
            "oldest" => LogSort.Oldest,
            "level" => LogSort.Level,
            _ => throw new OperationFailedException($"'{input.Sort}' is not a sort: newest, oldest or level."),
        };
        var countBy = input.CountBy?.Trim().ToLowerInvariant() switch
        {
            null or "" => LogCountBy.None,
            "level" => LogCountBy.Level,
            "category" => LogCountBy.Category,
            "hour" => LogCountBy.Hour,
            _ => throw new OperationFailedException($"'{input.CountBy}' is not what a search counts by: level, category or hour."),
        };
        if (input.Limit is < 1 or > LogQuery.MaxLimit) throw new OperationFailedException($"limit is a whole number from 1 to {LogQuery.MaxLimit}.");
        var none = from is null && to is null && level is null && string.IsNullOrWhiteSpace(input.Category) && string.IsNullOrWhiteSpace(input.Failure)
            && string.IsNullOrEmpty(input.Text) && input.Before is null;
        return new LogQuery(none ? now - TimeSpan.FromHours(1) : from, to, level, input.Category, input.Failure, input.Text, sort,
            input.Limit ?? LogQuery.DefaultLimit, countBy, input.Before);
    }

    // a time as ISO 8601 or as how long ago (30m, 1h, 2d)
    private static DateTimeOffset? Time(string? text, DateTimeOffset now, string name)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var value = text.Trim();
        if (value.Length > 1 && long.TryParse(value[..^1], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var count))
        {
            TimeSpan? ago = value[^1] switch
            {
                'm' => TimeSpan.FromMinutes(count),
                'h' => TimeSpan.FromHours(count),
                'd' => TimeSpan.FromDays(count),
                _ => null,
            };
            if (ago is { } span && count <= 36500) return now - span;
        }
        return DateTimeOffset.TryParse(value, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var at) ? at
            : throw new OperationFailedException($"{name} is a time such as 2026-12-24T09:00:00Z, or how long ago such as 30m, 1h or 2d, and it is '{text}'.");
    }

    /// <summary>What a search found as the command line and an agent's text read it: the counts, then one line per entry, its exception below it.</summary>
    public static string DescribeFound(LogSearchFound found)
    {
        ArgumentNullException.ThrowIfNull(found);
        var text = new System.Text.StringBuilder();
        text.Append(found.Total).Append(found.Total == 1 ? " entry" : " entries").Append(found.Entries.Count < found.Total ? $", the first {found.Entries.Count} below" : "").AppendLine(".");
        foreach (var count in found.Counts) text.Append("  ").Append(count.Key).Append(": ").Append(count.Count).AppendLine();
        foreach (var entry in found.Entries)
        {
            text.Append(entry.At.ToString("u", System.Globalization.CultureInfo.InvariantCulture)).Append(' ').Append(entry.Level).Append(' ').Append(entry.Category).Append(": ").AppendLine(entry.Message);
            if (entry.Exception is { } exception) text.AppendLine(exception);
        }
        return text.ToString().TrimEnd();
    }

    /// <summary>
    /// Maps <see cref="Route"/>, which runs <see cref="FailureShow"/> as the person the request names (<paramref name="callerOf"/>), through the service's pipeline: the route checks no role, and a
    /// person who is not an administrator is refused by the operation with the sentence an agent gets.
    /// </summary>
    public IEndpointConventionBuilder MapFailureRoute(IEndpointRouteBuilder endpoints, OperationPipeline pipeline, Func<HttpContext, OperationCaller?> callerOf)
    {
        ArgumentNullException.ThrowIfNull(pipeline);
        ArgumentNullException.ThrowIfNull(callerOf);
        return endpoints.MapGet(Route, async Task<IResult> (string id, HttpContext context) =>
        {
            if (callerOf(context) is not { } caller)
                return Results.Json(new JsonObject { ["error"] = "Sign in first.", ["kind"] = OperationErrorKinds.Caller }, statusCode: StatusCodes.Status401Unauthorized);
            var result = await pipeline.InvokeAsync(FailureShow, caller, new JsonObject { ["failure"] = id }, cancellation: context.RequestAborted);
            return result.Error is { } error ? OperationEndpoints.Refused(error) : Results.Json(result.Output!);
        });
    }

    /// <summary>The detail as the command line and an agent's text read it: the words, where, the database's own message, then each exception with its stack.</summary>
    public static string Describe(FailureDetail detail)
    {
        ArgumentNullException.ThrowIfNull(detail);
        var text = new System.Text.StringBuilder();
        text.Append("Failure ").Append(detail.Id).Append(" at ").Append(detail.At.ToString("u", System.Globalization.CultureInfo.InvariantCulture)).Append(", in ").Append(detail.Where).Append(": ").AppendLine(detail.Words);
        if (detail.EngineMessage is { } engine) text.Append("The database said (").Append(detail.EngineCode).Append("): ").AppendLine(engine);
        foreach (var exception in detail.Exceptions)
        {
            text.Append(exception.Type.Length == 0 ? "" : exception.Type + ": ").AppendLine(exception.Message);
            if (exception.StackTrace is { } stack) text.AppendLine(stack);
        }
        return text.ToString().TrimEnd();
    }
}
