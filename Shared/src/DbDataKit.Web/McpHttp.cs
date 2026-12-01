using System.Text.Json;
using System.Text.Json.Nodes;

namespace DbDataKit.Web;

/// <summary>
/// The Model Context Protocol over streamable HTTP in its plain form, as a server of the suite answers it: each JSON-RPC message, or a batch of them, is the body of a <c>POST</c>, and the answer is one
/// JSON document (no stream is opened). A body that is not JSON is answered 400 with a parse error; a message or batch that needs no answer (notifications) is answered 202. A <c>GET</c> asks for a
/// stream, which is not offered, and is answered 405 (<see cref="NoStream"/>). The host signs the caller in and gives <c>handle</c>, which answers one message for that caller or gives null for a notification.
/// </summary>
public static class McpHttp
{
    /// <summary>The answer to a POST whose body is one message or a batch.</summary>
    public static async Task<IResult> AnswerAsync(HttpContext context, Func<JsonNode, CancellationToken, Task<JsonNode?>> handle)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(handle);
        JsonNode? body;
        try { body = await JsonNode.ParseAsync(context.Request.Body, cancellationToken: context.RequestAborted).ConfigureAwait(false); }
        catch (JsonException) { body = null; }
        if (body is null)
            return Results.Json(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = null, ["error"] = new JsonObject { ["code"] = -32700, ["message"] = "The body is not JSON." } }, statusCode: StatusCodes.Status400BadRequest);
        if (body is JsonArray batch)
        {
            var answers = new JsonArray();
            foreach (var message in batch)
                if (message is not null && await handle(message, context.RequestAborted).ConfigureAwait(false) is { } answer) answers.Add(answer);
            return answers.Count == 0 ? Results.StatusCode(StatusCodes.Status202Accepted) : Results.Json(answers);
        }
        return await handle(body, context.RequestAborted).ConfigureAwait(false) is { } one ? Results.Json(one) : Results.StatusCode(StatusCodes.Status202Accepted);
    }

    /// <summary>The answer to a GET, which asks for a stream the server does not open.</summary>
    public static IResult NoStream() => Results.StatusCode(StatusCodes.Status405MethodNotAllowed);
}
