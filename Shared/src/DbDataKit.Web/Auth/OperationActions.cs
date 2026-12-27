using System.Text.Json.Nodes;
using DbDataKit.Operations;
using DbDataKit.Web.Trust;
using Microsoft.AspNetCore.Mvc;

namespace DbDataKit.Web.Auth;

/// <summary>
/// How a controller that keeps its own routes runs an operation as the signed-in person: the caller from the session, the call through <see cref="OperationPipeline"/>, and a refusal or failure as the
/// status and <c>{ error }</c> body the controller answered before it called operations: 400 for an input or a refusal of the handler, 403 for the role, 404 when what the input names is not there, 409 when it
/// clashes with what is there, 413 when the input is too large, 502 when another server did not answer, 422 for a failure that found problems in what the input gave. A failure's data is in the body beside the sentence
/// (<see cref="OperationError.Answer"/>): its <c>code</c> (<see cref="OperationFailedException.Code"/>), its <c>diagnostics</c>, each with its line (<see cref="OperationFailedException.Diagnostics"/>), and its
/// <c>details</c> (<see cref="OperationFailedException.Details"/>).
/// </summary>
public static class OperationActions
{
    /// <summary>The signed-in person as an operation's caller on the web, with the role names they hold here and what each implies; null when nobody is signed in.</summary>
    public static OperationCaller? CallerOf(CurrentUser user)
    {
        ArgumentNullException.ThrowIfNull(user);
        if (user.Id is not { } id) return null;
        return CallerOf(id, user.Roles, OperationConnection.Web);
    }

    /// <summary>A person of this server as an operation's caller, with the role names they hold here and what each implies, as they connected.</summary>
    public static OperationCaller CallerOf(string id, ServerRole roles, OperationConnection connection)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        return new OperationCaller(id, OperationEndpoints.RoleNames(roles), connection);
    }

    /// <summary>Runs one call for the signed-in person; the result's <see cref="OperationResult.Value"/> is the typed output the controller answers with.</summary>
    public static async Task<OperationResult> RunAsync(OperationPipeline pipeline, Operation operation, CurrentUser user, JsonObject input, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(pipeline);
        if (CallerOf(user) is not { } caller) return OperationResult.Refused(OperationErrorKinds.Role, "Sign in first.");
        return await pipeline.InvokeAsync(operation, caller, input, cancellation: cancellation).ConfigureAwait(false);
    }

    /// <summary>The answer to a call that gave no output.</summary>
    public static IActionResult Refused(OperationError error)
    {
        ArgumentNullException.ThrowIfNull(error);
        var body = error.Answer();
        return error.Kind switch
        {
            OperationErrorKinds.Input => new BadRequestObjectResult(body),
            OperationErrorKinds.Failed => error.Reason switch
            {
                OperationFailures.NotFound => new NotFoundObjectResult(body),
                OperationFailures.Conflict => new ConflictObjectResult(body),
                OperationFailures.Forbidden => new ObjectResult(body) { StatusCode = StatusCodes.Status403Forbidden },
                OperationFailures.TooLarge => new ObjectResult(body) { StatusCode = StatusCodes.Status413PayloadTooLarge },
                OperationFailures.BadRequest => new BadRequestObjectResult(body),
                OperationFailures.Upstream => new ObjectResult(body) { StatusCode = StatusCodes.Status502BadGateway },
                _ when error.Diagnostics.Count > 0 => new UnprocessableEntityObjectResult(body),
                _ => new BadRequestObjectResult(body),
            },
            _ => new ObjectResult(body) { StatusCode = StatusCodes.Status403Forbidden },
        };
    }

    /// <summary>An input object with the properties that have a value; a null is left out, as an input property not given.</summary>
    public static JsonObject Input(params (string Name, JsonNode? Value)[] properties)
    {
        var input = new JsonObject();
        foreach (var (name, value) in properties)
            if (value is not null) input[name] = value;
        return input;
    }
}
