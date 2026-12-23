using System.ComponentModel;
using System.Text.Json.Nodes;
using DbDataKit.Cli;
using DbDataKit.Failures;
using DbDataKit.Operations;
using DbDataKit.Web.Trust;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;

namespace DbDataKit.Web;

/// <summary>The input of <c>failure show</c>.</summary>
public sealed record FailureShowInput(
    [property: Description("The failure's id: the text after 'failure' in an answer, a run or a log line, such as 7f3a09c2...")] string Failure);

/// <summary>
/// The operation every service serves to read one of its failures by id: <c>failure show</c>, for an administrator of the service, which answers the whole detail (the exceptions, their stacks and a
/// database's own message, redacted). Everyone else is shown the classified words and the id, which they give an administrator. A service serves it as its other operations (a route, an MCP tool,
/// an agent tool) and as the screens' route <c>GET /api/v1/failures/{id}</c> (<see cref="MapFailureRoute"/>).
/// Design: docs/error-handling.md#who-reads-a-failures-detail
/// </summary>
/// <param name="failures">Where the service keeps its failures: the in-memory store of its requests, and for a Runner the details kept with its runs as well.</param>
public sealed class FailureOperations(IFailureDetails failures)
{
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
                $"There is no failure {id} on this service: the id is not one it gave, or the failure is older than what it keeps (a request's for as long as the service runs, a run's for as long as the run is kept).")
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

    /// <summary>The operations, in the order of a service's golden list.</summary>
    public IReadOnlyList<Operation> All => [FailureShow];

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
