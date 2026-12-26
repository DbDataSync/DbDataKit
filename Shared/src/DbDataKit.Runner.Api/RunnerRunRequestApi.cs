using System.Text.Json.Nodes;
using DbDataKit.Monitoring;
using DbDataKit.RunRequests;
using DbDataKit.Runner.Scheduler;
using DbDataKit.Scheduling;
using DbDataKit.State;
using DbDataKit.Trust;
using DbDataKit.Web.Trust;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace DbDataKit.Runner.Api;

/// <summary>
/// The runs a linked Gateway group asks this Runner group for (<see cref="RunRequestProtocol"/>), in the area <see cref="RunnerPeerAreas.Runs"/>: only a
/// Gateway calls these routes, with its suite certificate and no token, when the trust policy has a rule that lets its group call this group's area
/// <c>runs</c>. A request is queued ahead of the scheduled runs under the id the Gateway chose, so a request sent twice runs once; the person it names is
/// recorded on the run and in the audit beside the Gateway, and is given no role here. A task that changes table structure is never started this way.
/// Design: docs/suite-trust.md#a-gateway-group-asks-its-runner-group-to-run-a-task
/// </summary>
public static class RunnerRunRequestApi
{
    public static void Map(IEndpointRouteBuilder app, StateDatabase state, Func<RunnerHost> engine, string prefix, RunnerCallerResolver caller)
    {
        var route = RunRequestProtocol.Route(prefix);

        app.MapPost(route, async (HttpContext context) =>
        {
            if (Gateway(context, caller) is not { } from) return Refused();
            JsonObject? body;
            try { body = await JsonNode.ParseAsync(context.Request.Body, cancellationToken: context.RequestAborted) as JsonObject; }
            // recovery: a body that is not JSON is answered 400 below, as one that is not an object is
            catch (System.Text.Json.JsonException) { body = null; }
            if (body is null) return Results.BadRequest(new { error = "The body is a JSON object: {\"id\", \"task\", \"inputs\", \"on_behalf_of\"}." });
            if (!Guid.TryParse((string?)(body["id"] as JsonValue), out var id)) return Results.BadRequest(new { error = "id is the request's id, a UUID." });
            if (body["task"] is not JsonValue taskValue || !taskValue.TryGetValue<string>(out var taskText) || !TaskRef.TryParse(taskText, out var task))
                return Results.BadRequest(new { error = "task is package/channel/task." });
            var inputs = new Dictionary<string, string>(StringComparer.Ordinal);
            if (body["inputs"] is JsonObject given)
            {
                if (given.Count > RunRequestProtocol.MaxInputs) return Results.BadRequest(new { error = $"A request has at most {RunRequestProtocol.MaxInputs} inputs." });
                foreach (var (name, value) in given)
                {
                    if (value is not JsonValue v || !v.TryGetValue<string>(out var text) || text.Length > RunRequestProtocol.MaxInputLength)
                        return Results.BadRequest(new { error = $"The input {name} is text of at most {RunRequestProtocol.MaxInputLength} characters." });
                    inputs[name] = text;
                }
            }
            else if (body["inputs"] is not null) return Results.BadRequest(new { error = "inputs is an object of names and text values." });
            string? person = null;
            if (body["on_behalf_of"] is { } named && (named is not JsonValue nv || !nv.TryGetValue(out person) || person.Length > RunRequestProtocol.MaxOnBehalfOf))
                return Results.BadRequest(new { error = $"on_behalf_of is the name of a person, text of at most {RunRequestProtocol.MaxOnBehalfOf} characters." });

            // the same request again is the same run: the answer is the one it had
            if (Held(state, id) is { } held)
                return held.Source == from
                    ? Queued(id)
                    : Results.Json(new { error = $"The request id {id} is taken by another caller's request." }, statusCode: StatusCodes.Status409Conflict);

            var host = engine();
            if (host.Control is not { } control) return Results.Json(new { error = "The runner is starting; try again in a moment." }, statusCode: StatusCodes.Status503ServiceUnavailable);
            var actor = caller(context).Actor;
            // a task that creates, alters or drops tables starts only from the console after a person approved its statements
            if (await control.IsDdlAsync(task, null, context.RequestAborted) == true)
            {
                control.Refused(RunnerControl.RunVerb, task, actor, $"a DDL task is not started at the request of {from}");
                return Results.Json(new { code = RunRequestProtocol.Codes.NotRequestable, error = $"{task} creates, alters or drops tables, so it starts only from the console after a person approves its statements." },
                    statusCode: StatusCodes.Status422UnprocessableEntity);
            }

            RunNowResult result;
            try { result = control.RunRequested(task, inputs, actor, person, id, from); }
            // recovery: a task this group does not serve is answered 404, which ends the request on the Gateway
            catch (UnknownTaskException ex) { return Results.Json(new { code = RunRequestProtocol.Codes.UnknownTask, error = ex.Message }, statusCode: StatusCodes.Status404NotFound); }
            // recovery: an input named as the runner's own (a dry run's or a recording's) is the caller's mistake, answered 400 as the run route answers it
            catch (RunRequestRefusedException ex) { return Results.BadRequest(new { error = ex.Message }); }
            if (result.Queued) return Queued(id);
            // two deliveries of one request at once: the other one queued it
            if (Held(state, id) is { } raced && raced.Source == from) return Queued(id);
            return Results.Json(new { code = RunRequestProtocol.Codes.Busy, error = $"A run of {task} is queued or running, and the task takes one at a time." }, statusCode: StatusCodes.Status409Conflict);
        });

        app.MapGet(route + "/{id:guid}", (Guid id, HttpContext context) =>
        {
            if (Gateway(context, caller) is not { } from) return Refused();
            if (Held(state, id) is not { } held || held.Source != from) return Results.NotFound(new { error = $"There is no request {id} of {from}." });
            var answer = new JsonObject { ["id"] = id.ToString("D"), ["task"] = held.Task };
            var run = new RunStore(state, RunnerNames.EngineService).Get(held.Item.RunId);
            if (held.Item.Status is WorkItemStatus.Pending) answer["state"] = RunRequestProtocol.States.Queued;
            else if (held.Item.Status is WorkItemStatus.Claimed or WorkItemStatus.Running || run?.Run.Finished is null) answer["state"] = run is null ? RunRequestProtocol.States.Queued : RunRequestProtocol.States.Running;
            else
            {
                answer["state"] = RunRequestProtocol.States.Finished;
                answer["outcome"] = run.Run.Outcome.ToString().ToLowerInvariant();
                answer["succeeded"] = run.Run.Outcome is RunOutcome.Succeeded;
                answer["message"] = run.Run.Failure?.Message;
                answer["finished_at"] = run.Run.Finished.Value.UtcDateTime.ToString("O");
            }

            return Results.Json(answer);
        });
    }

    /// <summary>The Gateway group that calls, as the policy let it in (<c>gateway group edge</c>); null for any other caller.</summary>
    private static string? Gateway(HttpContext context, RunnerCallerResolver caller) =>
        caller(context).Token is { Client.Kind: ClientKind.Server } token && SuiteName.Parse(token.Client.Id) is { Kind: SuiteKinds.Gateway, Group: { } group } ? Source(group) : null;

    /// <summary>How a run and the audit name the Gateway group a request came from.</summary>
    public static string Source(string group) => $"gateway group {group}";

    private static IResult Refused() => Results.Json(new { error = "Only a linked Gateway group asks for runs here, with its suite certificate." }, statusCode: StatusCodes.Status403Forbidden);

    private static IResult Queued(Guid id) => Results.Json(new JsonObject { ["id"] = id.ToString("D"), ["state"] = RunRequestProtocol.States.Queued }, statusCode: StatusCodes.Status202Accepted);

    /// <summary>The queue's item of the request <paramref name="id"/> and who asked for it; null when this group holds none.</summary>
    private static (WorkItem Item, string? Source, string? Task)? Held(StateDatabase state, Guid id) =>
        new ModuleWorkQueueStore(state, RunnerNames.EngineService).FindByRun(id) is { } item && WorkPayload.TryParse(item.PayloadJson, out _) is var payload
            ? (item, payload?.TriggerSource, payload?.Task) : null;
}
