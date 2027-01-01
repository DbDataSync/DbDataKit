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
/// workspace (list, make, abandon), a draft's files (list, read, write, delete; on the whole draft or inside one project's folder), its commit, and a project's check, tests and its kind's calls. The route only turns the request into the operation's input and the output into the answer the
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
        const string Draft = WorkspaceApi.DraftRoute;
        const string InProject = WorkspaceApi.ProjectRoute;

        // the input of a call on a draft, with the project when the route names one
        static JsonObject On(HttpContext context, string workspace, string draft)
        {
            var input = new JsonObject { ["workspace"] = workspace, ["draft"] = draft };
            if (WorkspaceApi.ProjectOf(context) is { } project) input["project"] = project;
            return input;
        }

        Task<IResult> Run(HttpContext context, Operation operation, JsonObject input, Func<JsonObject, IResult> answer) => RunAsync(context, pipeline, operation, input, answer);

        app.MapGet("/api/v1/workspaces/{workspace}/drafts", (string workspace, HttpContext context) =>
            Run(context, operations.DraftList, new JsonObject { ["workspace"] = workspace }, Ok));

        app.MapPost("/api/v1/workspaces/{workspace}/drafts", async (string workspace, HttpContext context) =>
        {
            var input = await BodyAsync(context) ?? new JsonObject();
            input["workspace"] = workspace;
            return await Run(context, operations.DraftCreate, input, made => Results.Json(made, statusCode: StatusCodes.Status201Created));
        });

        app.MapDelete(Draft, (string workspace, string draft, HttpContext context) =>
            Run(context, operations.DraftAbandon, new JsonObject { ["workspace"] = workspace, ["draft"] = draft }, _ => Results.NoContent()));

        // a draft's files: on the whole draft (paths of the repository) and on one project of it (paths inside the project's folder)
        foreach (var prefix in new[] { Draft, InProject })
        {
            app.MapGet(prefix + "/files", (string workspace, string draft, HttpContext context) =>
                Run(context, operations.FileList, On(context, workspace, draft), list =>
                {
                    // the editor tells the person how large a file may be before they save it
                    list["max_file_bytes"] = WorkspaceFiles.MaxFileBytes;
                    return Results.Json(list);
                }));

            app.MapGet(prefix + "/files/{**path}", (string workspace, string draft, string path, HttpContext context) =>
                Run(context, operations.FileRead, WithPath(On(context, workspace, draft), path), Ok));

            app.MapPut(prefix + "/files/{**path}", async (string workspace, string draft, string path, HttpContext context) =>
            {
                // a body past the limit is refused before it is read whole
                if (context.Request.ContentLength > WorkspaceFiles.MaxFileBytes * 4L)
                    return Results.Json(new { error = $"A file is at most {WorkspaceFiles.MaxFileBytes} bytes." }, statusCode: StatusCodes.Status413PayloadTooLarge);
                var input = WithPath(On(context, workspace, draft), path);
                if ((await BodyAsync(context))?["content"] is { } content) input["content"] = content.DeepClone();
                return await Run(context, operations.FileWrite, input, written =>
                    Results.Json(written, statusCode: written["created"] is JsonValue created && created.GetValue<bool>() ? StatusCodes.Status201Created : StatusCodes.Status200OK));
            });

            app.MapDelete(prefix + "/files/{**path}", (string workspace, string draft, string path, HttpContext context) =>
                Run(context, operations.FileDelete, WithPath(On(context, workspace, draft), path), _ => Results.NoContent()));
        }

        app.MapPost(Draft + "/commit", async (string workspace, string draft, HttpContext context) =>
        {
            var input = On(context, workspace, draft);
            if ((await BodyAsync(context))?["message"] is { } message) input["message"] = message.DeepClone();
            return await Run(context, operations.DraftCommit, input, Ok);
        });

        // a recording of an outside API added to the draft's tests, as a Runner's run page offers it (Design: docs/integrations.md#recordings-of-a-run)
        app.MapPost(InProject + "/recordings", async (string workspace, string draft, HttpContext context) =>
        {
            if (context.Request.ContentLength > WorkspaceFiles.MaxFileBytes * 4L)
                return Results.Json(new { error = $"A file is at most {WorkspaceFiles.MaxFileBytes} bytes." }, statusCode: StatusCodes.Status413PayloadTooLarge);
            var input = await BodyAsync(context) ?? new JsonObject();
            foreach (var (key, value) in On(context, workspace, draft)) input[key] = value!.DeepClone();
            return await Run(context, operations.RecordingAdd, input, written =>
                Results.Json(written, statusCode: written["created"] is JsonValue created && created.GetValue<bool>() ? StatusCodes.Status201Created : StatusCodes.Status200OK));
        });

        app.MapGet(InProject + "/check", (string workspace, string draft, HttpContext context) =>
            Run(context, operations.DraftCheck, On(context, workspace, draft), Ok));

        app.MapPost(InProject + "/tests", (string workspace, string draft, HttpContext context) =>
            Run(context, operations.TestRun, On(context, workspace, draft), Ok));

        app.MapPost(InProject + "/conversations/test", async (string workspace, string draft, HttpContext context) =>
        {
            var input = On(context, workspace, draft);
            if ((await BodyAsync(context))?["path"] is { } path) input["path"] = path.DeepClone();
            return await Run(context, operations.ConversationRun, input, Ok);
        });

        app.MapPost(InProject + "/knowledge/preview", async (string workspace, string draft, HttpContext context) =>
        {
            var input = On(context, workspace, draft);
            var body = await BodyAsync(context);
            foreach (var key in new[] { "path", "content" })
                if (body?[key] is { } value) input[key] = value.DeepClone();
            return await Run(context, operations.KnowledgePreview, input, Ok);
        });

        app.MapGet(InProject + "/matrix", (string workspace, string draft, HttpContext context) =>
            Run(context, operations.MatrixShow, On(context, workspace, draft), Ok));

        app.MapPost(InProject + "/model-columns", async (string workspace, string draft, HttpContext context) =>
        {
            var input = On(context, workspace, draft);
            var body = await BodyAsync(context);
            foreach (var key in new[] { "connection", "columns" })
                if (body?[key] is { } value) input[key] = value.DeepClone();
            return await Run(context, operations.ModelColumns, input, Ok);
        });

        app.MapPost(InProject + "/scripts/{name}/test", async (string workspace, string draft, string name, HttpContext context) =>
        {
            var input = On(context, workspace, draft);
            input["name"] = name;
            if ((await BodyAsync(context))?["rows"] is { } rows) input["rows"] = rows.DeepClone();
            return await Run(context, operations.ScriptTest, input, Ok);
        });
    }

    private static IResult Ok(JsonObject output) => Results.Json(output);

    private static JsonObject WithPath(JsonObject input, string path)
    {
        input["path"] = path;
        return input;
    }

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
