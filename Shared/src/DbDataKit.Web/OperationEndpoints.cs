using System.Text.Json;
using System.Text.Json.Nodes;
using DbDataKit.Operations;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;

namespace DbDataKit.Web.Trust;

/// <summary>
/// Operations as web endpoints: <c>POST</c> with the input as a JSON object in the body (an empty body is an empty input), answered with the output (200) or with <c>{ error, kind }</c>: 400 for an input
/// that does not fit, 403 for a missing role or a step the person did not approve or could not be asked about, 422 for an operation that ran and failed, 401 when the request names no caller. The call goes
/// through <see cref="OperationPipeline"/>, so the sentence in <c>error</c> is the one the command line and the MCP tool give. A failure that carries a code or diagnostics answers them beside it.
/// </summary>
public static class OperationEndpoints
{
    /// <summary>Maps every operation of the catalog at <c>{prefix}/{noun}/{verb}</c> (<c>/api/operations/note/add</c>).</summary>
    public static IEndpointConventionBuilder MapOperations(this IEndpointRouteBuilder endpoints, string prefix, OperationCatalog catalog, OperationPipeline pipeline,
        Func<HttpContext, OperationCaller?> caller, Func<HttpContext, IOperationApprover?>? approver = null)
    {
        var group = endpoints.MapGroup(prefix);
        foreach (var operation in catalog.Operations) group.MapOperation($"/{operation.Noun}/{operation.Verb}", operation, pipeline, caller, approver);
        return group;
    }

    /// <summary>Maps one operation at a route of the host's choosing.</summary>
    public static IEndpointConventionBuilder MapOperation(this IEndpointRouteBuilder endpoints, string pattern, Operation operation, OperationPipeline pipeline,
        Func<HttpContext, OperationCaller?> caller, Func<HttpContext, IOperationApprover?>? approver = null) =>
        endpoints.MapPost(pattern, (Delegate)((HttpContext context) => InvokeAsync(context, operation, pipeline, caller, approver))).WithName(operation.ToolName);

    /// <summary>Runs one call from a request and writes the answer: what a controller that keeps its own route calls.</summary>
    public static async Task<IResult> InvokeAsync(HttpContext context, Operation operation, OperationPipeline pipeline, Func<HttpContext, OperationCaller?> caller, Func<HttpContext, IOperationApprover?>? approver = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (caller(context) is not { } who) return Results.Json(new JsonObject { ["error"] = "Sign in first.", ["kind"] = "caller" }, statusCode: StatusCodes.Status401Unauthorized);
        JsonNode? input = null;
        if (context.Request.ContentLength is not 0)
        {
            try { input = await JsonNode.ParseAsync(context.Request.Body, cancellationToken: context.RequestAborted); }
            catch (JsonException ex)
            {
                return Results.Json(new JsonObject { ["error"] = $"The body of '{operation.Name}' is not JSON: {ex.Message}", ["kind"] = OperationErrorKinds.Input }, statusCode: StatusCodes.Status400BadRequest);
            }
        }
        var result = await pipeline.InvokeAsync(operation, who, input, approver?.Invoke(context), null, context.RequestAborted);
        return result.Error is { } error ? Refused(error) : Results.Json(result.Output);
    }

    /// <summary>
    /// The answer to a call that gave no output: <c>{ error, kind }</c>, with a failure's <c>code</c> and <c>diagnostics</c> when it has them (<see cref="OperationError.Answer"/>); 400 for an input that does
    /// not fit, the failure's status (<see cref="StatusOf"/>), and 403 for every refusal of the decision point.
    /// </summary>
    public static IResult Refused(OperationError error)
    {
        ArgumentNullException.ThrowIfNull(error);
        var body = error.Answer();
        body["kind"] = error.Kind;
        return Results.Json(body, statusCode: HttpStatusOf(error));
    }

    /// <summary>The HTTP status of a call that gave no output: 400 for an input that does not fit, the failure's status (<see cref="StatusOf"/>), and 403 for every refusal of the decision point.</summary>
    public static int HttpStatusOf(OperationError error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return error.Kind switch
        {
            OperationErrorKinds.Input => StatusCodes.Status400BadRequest,
            OperationErrorKinds.Failed => StatusOf(error),
            _ => StatusCodes.Status403Forbidden,
        };
    }

    /// <summary>The status of a failure: 404 when what the input names is not there, 409 when it clashes with what is there, 403 when it is someone else's, 413 when it is too large, 400 when it asks for what the operation never does, 502 when another server did not answer, 422 otherwise.</summary>
    public static int StatusOf(OperationError error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return error.Reason switch
        {
            OperationFailures.NotFound => StatusCodes.Status404NotFound,
            OperationFailures.Conflict => StatusCodes.Status409Conflict,
            OperationFailures.Forbidden => StatusCodes.Status403Forbidden,
            OperationFailures.TooLarge => StatusCodes.Status413PayloadTooLarge,
            OperationFailures.BadRequest => StatusCodes.Status400BadRequest,
            OperationFailures.Upstream => StatusCodes.Status502BadGateway,
            _ => StatusCodes.Status422UnprocessableEntity,
        };
    }

    /// <summary>The role names a <see cref="ServerRole"/> stands for, with what it implies (an admin is also <c>operator</c>, <c>author</c>, <c>approver</c> and <c>viewer</c>): the roles of an <see cref="OperationCaller"/>.</summary>
    public static IReadOnlySet<string> RoleNames(ServerRole role) => new HashSet<string>(ServerRoles.Names(ServerRoles.Close(role)), StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The roles a person holds in each project, as an <see cref="OperationCaller"/>'s grants of kind <c>project</c>: the role names of each (with what they imply), limited by <paramref name="ceiling"/>
    /// when one is given (what the server lets the console grant). Null or empty: none.
    /// </summary>
    public static IReadOnlyList<OperationGrant> ProjectGrants(IReadOnlyDictionary<string, ServerRole>? projects, ServerRole? ceiling = null) =>
        projects is null ? [] : [.. projects.OrderBy(p => p.Key, StringComparer.Ordinal)
            .Select(p => new OperationGrant("project", p.Key, RoleNames(ceiling is { } limit ? ServerRoles.Lower(p.Value, limit) : p.Value)))];
}
