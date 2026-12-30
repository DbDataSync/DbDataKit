using System.Text.Json;
using System.Text.Json.Nodes;
using DbDataKit.Authoring;
using DbDataKit.Operations;
using DbDataKit.Web.Trust;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace DbDataKit.Authoring.Server;

/// <summary>
/// The calls of the Workspace's screens that it has operations for, answered by running those operations as the person the console's token names, through the server's pipeline: the drafts of a
/// project (list, make, abandon), a draft's files (list, read, write, delete), its commit and its check. The route only turns the request into the operation's input and the output into the answer the
/// screens read; it checks no role. A call without the role reaches the operation, which refuses it with the same sentence an agent's call gets and records the refusal.
/// Design: docs/agent-tools.md#who-may-run-an-operation
/// </summary>
public static class WorkspaceScreenRoutes
{
    /// <summary>Maps the routes; <see cref="WorkspaceApi"/> maps the other calls of a draft beside them.</summary>
    /// <param name="app">The server's routes.</param>
    /// <param name="operations">The Workspace's operations: the same ones the console offers to agents.</param>
    /// <param name="pipeline">The server's pipeline, with its audit.</param>
    public static void Map(IEndpointRouteBuilder app, WorkspaceOperations operations, OperationPipeline pipeline)
    {
        ArgumentNullException.ThrowIfNull(operations);
        ArgumentNullException.ThrowIfNull(pipeline);
        const string Draft = "/api/v1/projects/{project}/workspaces/{id}";

        Task<IResult> Run(HttpContext context, Operation operation, JsonObject input, Func<JsonObject, IResult> answer) => RunAsync(context, pipeline, operation, input, answer);

        app.MapGet("/api/v1/projects/{project}/workspaces", (string project, HttpContext context) =>
            Run(context, operations.WorkspaceList, new JsonObject { ["project"] = project }, Ok));

        app.MapPost("/api/v1/projects/{project}/workspaces", async (string project, HttpContext context) =>
        {
            var input = await BodyAsync(context) ?? new JsonObject();
            input["project"] = project;
            return await Run(context, operations.WorkspaceCreate, input, made => Results.Json(made, statusCode: StatusCodes.Status201Created));
        });

        app.MapDelete(Draft, (string project, string id, HttpContext context) =>
            Run(context, operations.WorkspaceAbandon, new JsonObject { ["project"] = project, ["workspace"] = id }, _ => Results.NoContent()));

        app.MapGet(Draft + "/files", (string project, string id, HttpContext context) =>
            Run(context, operations.FileList, new JsonObject { ["project"] = project, ["workspace"] = id }, list =>
            {
                // the editor tells the person how large a file may be before they save it
                list["max_file_bytes"] = WorkspaceFiles.MaxFileBytes;
                return Results.Json(list);
            }));

        app.MapGet(Draft + "/files/{**path}", (string project, string id, string path, HttpContext context) =>
            Run(context, operations.FileRead, new JsonObject { ["project"] = project, ["workspace"] = id, ["path"] = path }, Ok));

        app.MapPut(Draft + "/files/{**path}", async (string project, string id, string path, HttpContext context) =>
        {
            // a body past the limit is refused before it is read whole
            if (context.Request.ContentLength > WorkspaceFiles.MaxFileBytes * 4L)
                return Results.Json(new { error = $"A file is at most {WorkspaceFiles.MaxFileBytes} bytes." }, statusCode: StatusCodes.Status413PayloadTooLarge);
            var input = new JsonObject { ["project"] = project, ["workspace"] = id, ["path"] = path };
            if ((await BodyAsync(context))?["content"] is { } content) input["content"] = content.DeepClone();
            return await Run(context, operations.FileWrite, input, written =>
                Results.Json(written, statusCode: written["created"] is JsonValue created && created.GetValue<bool>() ? StatusCodes.Status201Created : StatusCodes.Status200OK));
        });

        // a recording of an outside API added to the draft's tests, as a Runner's run page offers it (Design: docs/integrations.md#recordings-of-a-run)
        app.MapPost(Draft + "/recordings", async (string project, string id, HttpContext context) =>
        {
            if (context.Request.ContentLength > WorkspaceFiles.MaxFileBytes * 4L)
                return Results.Json(new { error = $"A file is at most {WorkspaceFiles.MaxFileBytes} bytes." }, statusCode: StatusCodes.Status413PayloadTooLarge);
            var input = await BodyAsync(context) ?? new JsonObject();
            input["project"] = project;
            input["workspace"] = id;
            return await Run(context, operations.RecordingAdd, input, written =>
                Results.Json(written, statusCode: written["created"] is JsonValue created && created.GetValue<bool>() ? StatusCodes.Status201Created : StatusCodes.Status200OK));
        });

        app.MapDelete(Draft + "/files/{**path}", (string project, string id, string path, HttpContext context) =>
            Run(context, operations.FileDelete, new JsonObject { ["project"] = project, ["workspace"] = id, ["path"] = path }, _ => Results.NoContent()));

        app.MapPost(Draft + "/commit", async (string project, string id, HttpContext context) =>
        {
            var input = new JsonObject { ["project"] = project, ["workspace"] = id };
            if ((await BodyAsync(context))?["message"] is { } message) input["message"] = message.DeepClone();
            return await Run(context, operations.WorkspaceCommit, input, Ok);
        });

        app.MapGet(Draft + "/check", (string project, string id, HttpContext context) =>
            Run(context, operations.WorkspaceCheck, new JsonObject { ["project"] = project, ["workspace"] = id }, Ok));

        app.MapPost(Draft + "/tests", (string project, string id, HttpContext context) =>
            Run(context, operations.TestRun, new JsonObject { ["project"] = project, ["workspace"] = id }, Ok));

        app.MapPost(Draft + "/conversations/test", async (string project, string id, HttpContext context) =>
        {
            var input = new JsonObject { ["project"] = project, ["workspace"] = id };
            if ((await BodyAsync(context))?["path"] is { } path) input["path"] = path.DeepClone();
            return await Run(context, operations.ConversationRun, input, Ok);
        });

        app.MapPost(Draft + "/knowledge/preview", async (string project, string id, HttpContext context) =>
        {
            var input = new JsonObject { ["project"] = project, ["workspace"] = id };
            var body = await BodyAsync(context);
            foreach (var key in new[] { "path", "content" })
                if (body?[key] is { } value) input[key] = value.DeepClone();
            return await Run(context, operations.KnowledgePreview, input, Ok);
        });

        app.MapGet(Draft + "/matrix", (string project, string id, HttpContext context) =>
            Run(context, operations.MatrixShow, new JsonObject { ["project"] = project, ["workspace"] = id }, Ok));

        app.MapPost(Draft + "/model-columns", async (string project, string id, HttpContext context) =>
        {
            var input = new JsonObject { ["project"] = project, ["workspace"] = id };
            var body = await BodyAsync(context);
            foreach (var key in new[] { "connection", "columns" })
                if (body?[key] is { } value) input[key] = value.DeepClone();
            return await Run(context, operations.ModelColumns, input, Ok);
        });

        app.MapPost(Draft + "/scripts/{name}/test", async (string project, string id, string name, HttpContext context) =>
        {
            var input = new JsonObject { ["project"] = project, ["workspace"] = id, ["name"] = name };
            if ((await BodyAsync(context))?["rows"] is { } rows) input["rows"] = rows.DeepClone();
            return await Run(context, operations.ScriptTest, input, Ok);
        });
    }

    private static IResult Ok(JsonObject output) => Results.Json(output);

    private static async Task<IResult> RunAsync(HttpContext context, OperationPipeline pipeline, Operation operation, JsonObject input, Func<JsonObject, IResult> answer)
    {
        if (ServerOperations.CallerOf(context) is not { } caller)
            return Results.Json(new JsonObject { ["error"] = "Sign in first.", ["kind"] = OperationErrorKinds.Caller }, statusCode: StatusCodes.Status401Unauthorized);
        var result = await pipeline.InvokeAsync(operation, caller, input, cancellation: context.RequestAborted);
        return result.Error is { } error ? OperationEndpoints.Refused(error) : answer(result.Output!);
    }

    /// <summary>The body as a JSON object; null when there is none or it is not one, so the operation's input check names what is missing.</summary>
    private static async Task<JsonObject?> BodyAsync(HttpContext context)
    {
        try { return await JsonSerializer.DeserializeAsync<JsonObject>(context.Request.Body, cancellationToken: context.RequestAborted); }
        // a body that is not a JSON object leaves the input without it: the operation's input check names what is missing
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { return null; }
    }
}
