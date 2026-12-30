using System.Text.Json;
using System.Text.Json.Nodes;
using DbDataKit.Agents;
using DbDataKit.State;
using DbDataKit.Web.Trust;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace DbDataKit.Runner.Api;

/// <summary>
/// The evaluations of the agents a runner holds, over the group's <c>agents</c> module:
/// <list type="bullet">
/// <item><c>POST {prefix}/agents/{name}/evaluate</c> with <c>{"channel": "test", "on_behalf_of": "Ada"}</c> (operator, as starting any task is): starts the task <c>evaluate</c> of the built-in package <see cref="AgentsPackage.Name"/> in the channel,
/// with the agent as its input. The agent must be active in the channel and its model slot bound there (409 otherwise, naming what is missing). The built-in package is installed in the channel from the files beside the program the first time, and
/// again when this runner's files differ. The answer is 202 with the run's id; the result is kept under that id.</item>
/// <item><c>GET {prefix}/agents/{name}/evaluations?channel=&amp;version=</c> (viewer): the agent's evaluation runs, newest first, on one channel and of one version when they are given; <c>?run=</c> answers one run with its cases. A promotion
/// of the agent reads the latest run of the version it promotes from here.</item>
/// </list>
/// A refusal of a start for the role or the agent is audited as <c>runner.agent.evaluate</c>; a start is audited as any run is (<c>runner.task.run</c>).
/// Design: docs/agent-tools.md#evaluation-on-a-runner
/// </summary>
public static class RunnerAgentsApi
{
    public const string Verb = "runner.agent.evaluate";

    /// <summary>The most runs one read answers.</summary>
    public const int MostRuns = 200;

    /// <param name="builtinDirectory">The folder that holds the built-in packages' files (<c>builtin/</c> beside the program).</param>
    public static void Map(IEndpointRouteBuilder app, StateDatabase state, Func<RunnerHost> engine, string prefix, RunnerCallerResolver callerOf, string builtinDirectory, string serviceId = RunnerNames.ServiceId)
    {
        var root = prefix.TrimEnd('/');
        var audit = new AuditLog(state, serviceId);
        var installs = new BuiltInInstaller(state, Path.Combine(builtinDirectory, AgentsPackage.Name), AgentsPackage.Name, AgentsPackage.Assembly, BuiltInPackages.Agents());

        app.MapGet($"{root}/agents/{{name}}/evaluations", (string name, HttpContext context) =>
        {
            if (!callerOf(context).Authorize(ServerRole.Viewer).Allowed) return Error(403, "This needs the viewer role.");
            var store = new EvaluationStore(state);
            var run = context.Request.Query["run"].ToString();
            if (run.Length > 0)
                return store.Run(run) is { } one && one.Agent == name ? Results.Json(Json(one, withCases: true)) : Error(404, $"No evaluation run '{Cut(run)}' of {Cut(name)} is kept here.");
            var channel = context.Request.Query["channel"].ToString();
            var version = context.Request.Query["version"].ToString();
            var runs = store.Runs(name, channel.Length == 0 ? null : channel, MostRuns).Where(r => version.Length == 0 || r.AgentVersion == version);
            return Results.Json(new JsonObject { ["agent"] = name, ["runs"] = new JsonArray([.. runs.Select(r => (JsonNode)Json(r, withCases: false))]) });
        });

        app.MapPost($"{root}/agents/{{name}}/evaluate", async (string name, HttpContext context) =>
        {
            var caller = callerOf(context);
            JsonObject? body;
            try { body = await JsonNode.ParseAsync(context.Request.Body, cancellationToken: context.RequestAborted) as JsonObject; }
            // recovery: a body that is not JSON is answered like an empty one, with the refusal that names the channel
            catch (JsonException) { body = null; }
            var channel = body?["channel"] is JsonValue c && c.TryGetValue<string>(out var given) ? given : "";
            var person = body?["on_behalf_of"] is JsonValue p && p.TryGetValue<string>(out var who) ? who.Trim() : "";
            IResult Refuse(int status, string message)
            {
                audit.Record(new AuditEvent("person", caller.Actor.Id, Verb, AuditEvent.Refused, ViaKind: caller.Actor.ViaKind, ViaId: caller.Actor.ViaId, TargetKind: AgentDefinitions.Agent,
                    TargetId: $"{Cut(name)}/{Cut(channel)}", Detail: JsonSerializer.Serialize(new { status, reason = message })));
                return Error(status, message);
            }

            if (!caller.Authorize(ServerRole.Operator).Allowed) return Refuse(403, "An evaluation starts a task and calls the agent's model, so it needs the operator role.");
            if (!PackageManifestValidator.NameRule.IsMatch(channel) || !engine().Channels.Contains(channel)) return Refuse(404, $"This runner does not serve the channel '{channel}'. Name it: `channel`.");
            if (person.Length > RunnerControl.MaxOnBehalfOf) return Refuse(400, $"on_behalf_of is the name of a person, text of at most {RunnerControl.MaxOnBehalfOf} characters.");

            // the same resolution the run is given when it starts, so a refusal here names what the channel lacks before anything is queued
            var publishing = new RunnerPublishing(state);
            try { Scheduler.RunDefinitions.Resolve(new DefinitionStore(state), publishing.Publisher, channel, [$"{AgentDefinitions.Agent}:{name}"]); }
            // recovery: the caller is told what the channel lacks, and nothing is queued
            catch (Scheduler.RunDefinitionsException ex) { return Refuse(409, ex.Message); }

            if (engine().Control is not { } control) return Error(503, "The runner is starting; try again in a moment.");
            try { installs.Ensure(channel, publishing); }
            // recovery: the caller is told why the built-in package is not there, and nothing is queued
            catch (BuiltInMissingException ex) { return Refuse(503, ex.Message); }
            // recovery: as above, with the publish refusal's words
            catch (RunnerPublishException ex) { return Refuse(ex.Status == 403 ? 409 : ex.Status, $"The built-in package could not be put in channel '{channel}': {ex.Message}"); }

            var reference = new TaskRef(AgentsPackage.Name, channel, AgentsPackage.Evaluate);
            RunNowResult queued;
            try { queued = control.RunNow(reference, new Dictionary<string, string> { [AgentsPackage.AgentInput] = name }, caller.Actor, onBehalfOf: person.Length == 0 ? null : person); }
            // recovery: the install has not reached the scheduler yet; the caller asks again
            catch (UnknownTaskException ex) { return Refuse(503, $"The built-in package is not served in channel '{channel}' yet: {ex.Message}"); }
            return queued.Queued
                ? Results.Json(new JsonObject { ["run_id"] = queued.RunId!.Value.ToString("D"), ["task"] = reference.ToString(), ["agent"] = name, ["channel"] = channel }, statusCode: StatusCodes.Status202Accepted)
                : Error(409, $"{reference} is queued or running already; its result shows here when it ends.");
        });
    }

    private static JsonObject Json(EvaluationRunRow run, bool withCases)
    {
        var json = new JsonObject
        {
            ["id"] = run.Id, ["agent"] = run.Agent, ["version"] = run.AgentVersion, ["channel"] = run.Channel, ["model"] = run.Model, ["trigger"] = run.Trigger,
            ["score"] = run.Score, ["passed"] = run.Passed, ["total"] = run.Total, ["cost"] = run.Cost, ["started_at"] = run.StartedAt, ["finished_at"] = run.FinishedAt,
        };
        if (withCases)
            json["cases"] = new JsonArray([.. run.Cases.Select(c => (JsonNode)new JsonObject
            {
                ["name"] = c.Name, ["task"] = c.Task, ["score"] = c.Score, ["passed"] = c.Passed, ["answer"] = c.Answer, ["checks"] = JsonNode.Parse(c.Checks),
                ["input_tokens"] = c.InputTokens, ["output_tokens"] = c.OutputTokens, ["cost"] = c.Cost, ["problem"] = c.Problem,
            })]);
        return json;
    }

    private static IResult Error(int status, string message) => Results.Json(new { error = message }, statusCode: status);

    private static string Cut(string text) => text.Length > 64 ? text[..64] : text;
}
