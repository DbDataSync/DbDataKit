using System.Globalization;
using System.Text.Json.Nodes;
using DbDataKit.Monitoring;
using DbDataKit.Runner;
using DbDataKit.Runner.Protocol.Server;
using DbDataKit.Runner.Scheduler;
using DbDataKit.State;
using DbDataKit.Web.Trust;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace DbDataKit.Runner.Api;

/// <summary>
/// The management API of a runner (plan 28a R10). Every call needs a token a paired console issued, within the roles the pairing allowed. A viewer reads; an operator (or an administrator, who is one) starts, pauses and resumes
/// tasks, and each of those is written to the audit (<see cref="RunnerControl"/>), refused attempts included.
/// <list type="bullet">
/// <item><c>GET /api/v1/status</c>: the engine of the state, the channels served, what this machine reports (<c>LimitCapabilities</c>), this instance's id and every task's status: next due, last run, what is running or waiting, whether it is paused.</item>
/// <item><c>POST /api/v1/runs/{id}/cancel</c> (operator, plan 28c E12g): stops one run, audited as <c>runner.run.cancel</c>; it is not retried.</item>
/// <item><c>GET /api/v1/runs[?package=&amp;channel=&amp;task=&amp;outcome=&amp;limit=&amp;before=]</c>: the run history, newest first; <c>task</c> needs the package and the channel.</item>
/// <item><c>GET /api/v1/runs/{id}</c> and <c>.../runs/{id}/logs[?after=&amp;limit=]</c>: one run and its log in order, a page at a time by line id (plan 28c E13); <c>.../tasks/{package}/{channel}/{task}/steps/{name}[?limit=&amp;before=&amp;key=]</c>: the completed steps of that name across the task's runs, newest first. A viewer reads all three.</item>
/// <item><c>.../tasks/{package}/{channel}/{task}/steps/{name}/payloads/{id}</c>: the file a completed step of that name kept as its streamed result (plan 28c E06e); 404 when it is not one of that task's or the retention removed it. A viewer reads it.</item>
/// <item><c>GET .../tasks/{package}/{channel}/{task}/schedule</c>: where a task's schedule stands (position, pause, items in flight, the version served). A viewer reads it.</item>
/// <item><c>.../tasks/{package}/{channel}/{task}/checkpoints</c> (every checkpoint with its items), <c>.../checkpoints/{name}</c> (one, as a product reads it), <c>.../checkpoints/{name}/history[?key=&amp;limit=]</c> (its changes, newest first) and <c>POST .../checkpoints/{name}/rewind</c> with <c>{"history_id": n, "key": ""}</c>: back to what it was before that change, as a new version under the operator's name, audited as <c>runner.checkpoint.rewind</c> (409 when a run moved it meanwhile). An operator, for the reads too.</item>
/// <item>The operator's answers (plan 28a R25): in-doubt steps and their resolution, dead letters (list, replay, discard), the units and steps of a run; see <see cref="RunnerOperatorApi"/>.</item>
/// <item><c>POST /api/v1/tasks/{package}/{channel}/{task}/run</c> with an optional <c>{"inputs": {"name": "value"}}</c>: queues a run now (202 with its run id; 409 when one is queued or running already). A task with the capability <c>ddl</c> is refused here (403; a dry run needs no approval): it starts only through the operation <c>task run</c>, with the console's signed approval of its statements. <c>.../pause</c> and <c>.../resume</c>.</item>
/// </list>
/// </summary>
public static class RunnerApi
{
    public static void Map(IEndpointRouteBuilder app, StateDatabase state, Func<RunnerHost> engine, string instanceId, RunnerApiOptions options)
    {
        var root = options.Prefix.TrimEnd('/');
        var caller = options.Caller;
        IResult? Deny(HttpContext context, ServerRole needed, string? verb = null, RunnerHost? host = null, TaskRef? task = null) => DenyCall(caller(context), needed, verb, host, task);
        RunnerActor ActorOf(HttpContext context) => caller(context).Actor;

        app.MapGet($"{root}/status", (HttpContext context) =>
        {
            if (Deny(context, ServerRole.Viewer) is { } denied) return denied;
            return Results.Json(Status(state, engine(), instanceId, options));
        });

        // a task's checkpoint as it stands (plan 28c E12c): what a product reads to take the position back when it schedules the task again (rollback). Operator, as the owner's move is.
        app.MapGet($"{root}/tasks/{{package}}/{{channel}}/{{task}}/checkpoints/{{name}}", (string package, string channel, string task, string name, HttpContext context) =>
        {
            if (!ParseTask(package, channel, task, out var reference, out var bad)) return bad!;
            if (Deny(context, ServerRole.Operator) is { } denied) return denied;
            if (!PackageManifestValidator.NameRule.IsMatch(name)) return Results.BadRequest(new { error = $"'{name}' is not a checkpoint name." });
            var store = new ProgressStore(state, TaskDeployments.FindProgressKeyOf(state, reference!));
            var items = new JsonArray();
            foreach (var key in store.ItemKeys(name))
            {
                if (store.GetCheckpoint(name, key) is not { } checkpoint) continue;
                var parts = new JsonObject();
                foreach (var (part, value) in checkpoint.Parts)
                    parts[part] = value.Value switch { DateTimeOffset at => at.UtcDateTime.ToString("O"), IFormattable f => f.ToString(null, CultureInfo.InvariantCulture), var other => other.ToString() };
                items.Add(new JsonObject { ["key"] = key, ["version"] = checkpoint.Version, ["parts"] = parts });
            }

            return Results.Json(new JsonObject { ["task"] = reference!.ToString(), ["name"] = name, ["items"] = items });
        });

        // every checkpoint of a task with its items, and the history of one (plan 29a Q20, plan 28a R25): what the console's checkpoint screen reads. Operator, as the single read above is.
        app.MapGet($"{root}/tasks/{{package}}/{{channel}}/{{task}}/checkpoints", (string package, string channel, string task, HttpContext context) =>
        {
            if (!ParseTask(package, channel, task, out var reference, out var bad)) return bad!;
            if (Deny(context, ServerRole.Operator) is { } denied) return denied;
            var store = new ProgressStore(state, TaskDeployments.FindProgressKeyOf(state, reference!));
            var checkpoints = new JsonArray();
            foreach (var name in store.CheckpointNames())
            {
                var items = new JsonArray();
                foreach (var key in store.ItemKeys(name))
                {
                    if (store.GetCheckpoint(name, key) is not { } checkpoint) continue;
                    var parts = new JsonObject();
                    foreach (var (part, value) in checkpoint.Parts) parts[part] = new JsonObject { ["type"] = value.Type.ToString().ToLowerInvariant(), ["value"] = PartText(value) };
                    items.Add(new JsonObject { ["key"] = key, ["version"] = checkpoint.Version, ["updated"] = checkpoint.UpdatedAt.UtcDateTime.ToString("O"), ["updated_by"] = checkpoint.UpdatedBy, ["parts"] = parts });
                }

                checkpoints.Add(new JsonObject { ["name"] = name, ["items"] = items });
            }

            return Results.Json(new JsonObject { ["task"] = reference!.ToString(), ["checkpoints"] = checkpoints });
        });

        app.MapGet($"{root}/tasks/{{package}}/{{channel}}/{{task}}/checkpoints/{{name}}/history", (string package, string channel, string task, string name, HttpContext context) =>
        {
            if (!ParseTask(package, channel, task, out var reference, out var bad)) return bad!;
            if (Deny(context, ServerRole.Operator) is { } denied) return denied;
            if (!PackageManifestValidator.NameRule.IsMatch(name)) return Results.BadRequest(new { error = $"'{name}' is not a checkpoint name." });
            var limit = 100;
            if (Text(context.Request.Query["limit"]) is { } limitText && (!int.TryParse(limitText, NumberStyles.None, CultureInfo.InvariantCulture, out limit) || limit is < 1 or > 1000))
                return Results.BadRequest(new { error = "limit is a whole number from 1 to 1000." });
            var key = Text(context.Request.Query["key"]) ?? "";
            var changes = new ProgressStore(state, TaskDeployments.FindProgressKeyOf(state, reference!)).History(name, key, limit);
            return Results.Json(new JsonObject
            {
                ["task"] = reference!.ToString(), ["name"] = name, ["key"] = key,
                ["changes"] = new JsonArray(changes.Select(c => (JsonNode)new JsonObject
                {
                    ["id"] = c.Id, ["part"] = c.Part, ["type"] = c.Type.ToString().ToLowerInvariant(), ["old"] = c.Old, ["new"] = c.New, ["version"] = c.HeadVersion,
                    ["run_id"] = c.RunId, ["actor"] = c.Actor, ["at"] = c.At.UtcDateTime.ToString("O"),
                }).ToArray()),
            });
        });

        // the rewind: back to what the checkpoint was before one change of its history, as a new version under the operator's name, audited. 409 when a run moved the checkpoint meanwhile.
        app.MapPost($"{root}/tasks/{{package}}/{{channel}}/{{task}}/checkpoints/{{name}}/rewind", async (string package, string channel, string task, string name, HttpContext context) =>
        {
            if (!ParseTask(package, channel, task, out var reference, out var bad)) return bad!;
            if (Deny(context, ServerRole.Operator, RunnerControl.RewindVerb, engine(), reference!) is { } denied) return denied;
            if (!PackageManifestValidator.NameRule.IsMatch(name)) return Results.BadRequest(new { error = $"'{name}' is not a checkpoint name." });
            using var reader = new StreamReader(context.Request.Body);
            var text = await reader.ReadToEndAsync(context.RequestAborted);
            JsonObject? body;
            try { body = JsonNode.Parse(text) as JsonObject; }
            catch (System.Text.Json.JsonException) { return Results.BadRequest(new { error = "The body is not JSON." }); }
            if (body?["history_id"] is not JsonValue idValue || !idValue.TryGetValue<long>(out var historyId))
                return Results.BadRequest(new { error = "The body is {\"history_id\": <id of the change to go back before>, \"key\": \"\"}." });
            var key = body["key"] is JsonValue keyValue && keyValue.TryGetValue<string>(out var keyText) ? keyText : "";
            return Control(engine(), control =>
            {
                try
                {
                    if (!control.RewindCheckpoint(reference!, name, key, historyId, ActorOf(context)))
                        return Results.Json(new { error = $"The checkpoint '{name}' of {reference} moved while it was being rewound, or that change is not one of its own. Read its history again." }, statusCode: StatusCodes.Status409Conflict);
                }
                catch (InvalidOperationException ex) { return Results.BadRequest(new { error = ex.Message }); }
                var now = new ProgressStore(state, TaskDeployments.FindProgressKeyOf(state, reference!)).GetCheckpoint(name, key);
                return Results.Json(new JsonObject { ["task"] = reference!.ToString(), ["name"] = name, ["key"] = key, ["version"] = now?.Version });
            });
        });

        // a hand change of some parts of one checkpoint item (plan 28c E12g): the product's recovery actions (a mapping's read intent, hold and captured position). Operator, audited with before and after. 409 when a run moved the item meanwhile.
        app.MapPost($"{root}/tasks/{{package}}/{{channel}}/{{task}}/checkpoints/{{name}}/set", async (string package, string channel, string task, string name, HttpContext context) =>
        {
            if (!ParseTask(package, channel, task, out var reference, out var bad)) return bad!;
            if (Deny(context, ServerRole.Operator, RunnerControl.SetCheckpointVerb, engine(), reference!) is { } denied) return denied;
            if (!PackageManifestValidator.NameRule.IsMatch(name)) return Results.BadRequest(new { error = $"'{name}' is not a checkpoint name." });
            using var reader = new StreamReader(context.Request.Body);
            var text = await reader.ReadToEndAsync(context.RequestAborted);
            if (text.Length > 1_000_000) return Results.BadRequest(new { error = "The body is larger than 1 MB." });
            JsonObject? body;
            try { body = JsonNode.Parse(text) as JsonObject; }
            catch (System.Text.Json.JsonException) { return Results.BadRequest(new { error = "The body is not JSON." }); }
            const string shape = "The body is {\"key\": \"\", \"version\": <the version read, 0 for none>, \"set\": {\"part\": {\"type\": \"text\", \"value\": \"...\"}}, \"remove\": [\"part\"]}.";
            if (body?["version"] is not JsonValue versionValue || !versionValue.TryGetValue<long>(out var version) || version < 0) return Results.BadRequest(new { error = shape });
            var key = body["key"] is JsonValue keyValue && keyValue.TryGetValue<string>(out var keyText) ? keyText : "";
            var set = new Dictionary<string, ProgressValue>(StringComparer.Ordinal);
            if (body["set"] is { } setNode)
            {
                if (setNode is not JsonObject setObject) return Results.BadRequest(new { error = shape });
                foreach (var (part, node) in setObject)
                {
                    if (!PackageManifestValidator.NameRule.IsMatch(part)) return Results.BadRequest(new { error = $"'{part}' is not a part name." });
                    if (node is not JsonObject spec || spec["type"] is not JsonValue typeValue || !typeValue.TryGetValue<string>(out var typeText) || spec["value"] is not JsonValue valueNode || !valueNode.TryGetValue<string>(out var valueText))
                        return Results.BadRequest(new { error = $"The part '{part}' is {{\"type\": \"text|time|int|bool\", \"value\": \"...\"}}." });
                    switch (typeText)
                    {
                        case "text": set[part] = ProgressValue.OfText(valueText); break;
                        case "time" when DateTimeOffset.TryParse(valueText, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at): set[part] = ProgressValue.OfTime(at); break;
                        case "int" when long.TryParse(valueText, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number): set[part] = ProgressValue.OfInt(number); break;
                        case "bool" when bool.TryParse(valueText, out var flag): set[part] = ProgressValue.OfBool(flag); break;
                        default: return Results.BadRequest(new { error = $"The part '{part}' is not a text, a time, a whole number or a bool as its type says." });
                    }
                }
            }

            var remove = new List<string>();
            if (body["remove"] is { } removeNode)
            {
                if (removeNode is not JsonArray removeArray) return Results.BadRequest(new { error = shape });
                foreach (var node in removeArray)
                {
                    if (node is JsonValue v && v.TryGetValue<string>(out var partName) && PackageManifestValidator.NameRule.IsMatch(partName)) remove.Add(partName);
                    else return Results.BadRequest(new { error = "remove is a list of part names." });
                }
            }

            return Control(engine(), control =>
            {
                try
                {
                    if (!control.SetCheckpointParts(reference!, name, key, version, set, remove, ActorOf(context)))
                        return Results.Json(new { error = $"The checkpoint '{name}' of {reference} moved while it was being changed (a run advanced it). Read it again." }, statusCode: StatusCodes.Status409Conflict);
                }
                catch (InvalidOperationException ex) { return Results.BadRequest(new { error = ex.Message }); }
                var now = new ProgressStore(state, TaskDeployments.FindProgressKeyOf(state, reference!)).GetCheckpoint(name, key);
                return Results.Json(new JsonObject { ["task"] = reference!.ToString(), ["name"] = name, ["key"] = key, ["version"] = now?.Version });
            });
        });

        // an item for the task's own queue, the one a run of the task claims from (plan 28c E12c): how a product hands work to a run that is up already, since a task runs one at a time and a second start is refused. Operator.
        app.MapPost($"{root}/tasks/{{package}}/{{channel}}/{{task}}/work", async (string package, string channel, string task, HttpContext context) =>
        {
            if (!ParseTask(package, channel, task, out var reference, out var bad)) return bad!;
            if (Deny(context, ServerRole.Operator) is { } denied) return denied;
            using var reader = new StreamReader(context.Request.Body);
            var text = await reader.ReadToEndAsync(context.RequestAborted);
            if (text.Length > 1_000_000) return Results.BadRequest(new { error = "The body is larger than 1 MB." });
            JsonObject? body;
            try { body = JsonNode.Parse(text) as JsonObject; }
            catch (System.Text.Json.JsonException) { return Results.BadRequest(new { error = "The body is not JSON." }); }
            if (body is null) return Results.BadRequest(new { error = "The body is a JSON object with kind, subject and, optionally, part, resource, lane and payload." });
            string? Field(string name) => body[name] is JsonValue v && v.TryGetValue<string>(out var t) ? t : null;
            if (string.IsNullOrWhiteSpace(Field("kind")) || string.IsNullOrWhiteSpace(Field("subject"))) return Results.BadRequest(new { error = "A work item has a kind and a subject." });
            var queue = new DbDataKit.Scheduling.ModuleWorkQueueStore(state, "runner.work");
            var runId = queue.Enqueue(TaskDeployments.WorkOwner(state, reference!), Field("kind")!, Field("subject")!, Field("part") ?? "", Field("resource") ?? "", Field("lane") ?? "", Field("payload"));
            return Results.Json(new JsonObject { ["task"] = reference!.ToString(), ["run_id"] = runId.ToString() }, statusCode: StatusCodes.Status202Accepted);
        });

        app.MapGet($"{root}/runs", (HttpContext context) =>
        {
            if (Deny(context, ServerRole.Viewer) is { } denied) return denied;
            var query = context.Request.Query;
            string? package = Text(query["package"]), channel = Text(query["channel"]), task = Text(query["task"]);
            foreach (var (what, value) in new[] { ("package", package), ("channel", channel), ("task", task) })
                if (value is not null && !PackageManifestValidator.NameRule.IsMatch(value))
                    return Results.BadRequest(new { error = $"'{value}' is not a {what} name." });
            if (task is not null && (package is null || channel is null)) return Results.BadRequest(new { error = "A task filter needs the package and the channel." });
            RunOutcome? outcome = null;
            if (Text(query["outcome"]) is { } outcomeText)
            {
                if (!RunOutcomeNames.TryParse(outcomeText, out var parsed))
                    return Results.BadRequest(new { error = RunOutcomeNames.NotAnOutcome(outcomeText) });
                outcome = parsed;
            }

            var limit = 100;
            if (Text(query["limit"]) is { } limitText && (!int.TryParse(limitText, NumberStyles.None, CultureInfo.InvariantCulture, out limit) || limit is < 1 or > 500))
                return Results.BadRequest(new { error = "limit is a whole number from 1 to 500." });
            DateTimeOffset? before = null;
            if (Text(query["before"]) is { } beforeText)
            {
                if (!DateTimeOffset.TryParse(beforeText, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at)) return Results.BadRequest(new { error = "before is a time, such as 2026-11-07T12:00:00Z." });
                before = at;
            }

            // a task's history is by its deployment, whatever its channel was called when each run ran; without a task, by the channel's name at the time
            var filter = task is null
                ? new RunQuery(RunnerNames.EngineService, Package: package, Channel: channel)
                : TaskDeployments.RunsOf(state, new TaskRef(package!, channel!, task), RunnerNames.EngineService);
            var runs = new RunStore(state, RunnerNames.EngineService).Read(filter with { Outcome = outcome, StartedBefore = before, Limit = limit });
            return Results.Json(new JsonObject { ["runs"] = new JsonArray(runs.Select(r => (JsonNode)Run(r)).ToArray()) });
        });

        // one run and its log, by id (plan 28c E13): what a product's screen reads for a run of its own task, for the lines of a run that is still going and for the ones after it ended. Viewer, as the list is.
        app.MapGet($"{root}/runs/{{id:guid}}", (Guid id, HttpContext context) =>
        {
            if (Deny(context, ServerRole.Viewer) is { } denied) return denied;
            return new RunStore(state, RunnerNames.EngineService).Get(id) is { } run && run.Service == RunnerNames.EngineService ? Results.Json(Run(run)) : Results.NotFound(new { error = $"There is no run {id}." });
        });

        app.MapGet($"{root}/runs/{{id:guid}}/logs", (Guid id, HttpContext context) =>
        {
            if (Deny(context, ServerRole.Viewer) is { } denied) return denied;
            var query = context.Request.Query;
            long? after = null;
            if (Text(query["after"]) is { } afterText)
            {
                if (!long.TryParse(afterText, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed)) return Results.BadRequest(new { error = "after is the id of the last line seen." });
                after = parsed;
            }

            var limit = 200;
            if (Text(query["limit"]) is { } limitText && (!int.TryParse(limitText, NumberStyles.None, CultureInfo.InvariantCulture, out limit) || limit is < 1 or > 1000))
                return Results.BadRequest(new { error = "limit is a whole number from 1 to 1000." });
            var runs = new RunStore(state, RunnerNames.EngineService);
            if (runs.Get(id) is not { } found || found.Service != RunnerNames.EngineService) return Results.NotFound(new { error = $"There is no run {id}." });
            var lines = runs.Logs(id, after, limit);
            return Results.Json(new JsonObject
            {
                ["run"] = id.ToString(),
                ["lines"] = new JsonArray(lines.Select(l => (JsonNode)new JsonObject
                {
                    ["id"] = l.Id, ["at"] = l.At.UtcDateTime.ToString("O"), ["level"] = l.Level, ["item"] = l.Item, ["message"] = l.Message,
                }).ToArray()),
            });
        });

        // the answer of a run a person waits for (rows of a preview, a strategy's candidates): handed once to the console that started the run, for the same person, from this process's memory; never kept
        // in the state, a step, the log or the audit. Operator, as starting the run is. Design: docs/authoring-metadata.md#rows-and-trials-are-answered-never-kept
        app.MapGet($"{root}/runs/{{id:guid}}/answer", (Guid id, HttpContext context) =>
        {
            if (Deny(context, ServerRole.Operator) is { } denied) return denied;
            var held = caller(context);
            if (held.Token is not { Client.Kind: ClientKind.Console, IsConsole: false })
                return Results.Json(new { error = "The answer of a run is taken by the console that started it, for the person it signed in." }, statusCode: StatusCodes.Status403Forbidden);
            var person = Text(context.Request.Query["on_behalf_of"])?.Trim();
            if (person is null) return Results.BadRequest(new { error = "Name the person the run was started for: ?on_behalf_of=." });
            if (person.Length > RunnerControl.MaxOnBehalfOf) return Results.BadRequest(new { error = $"on_behalf_of is the name of a person, text of at most {RunnerControl.MaxOnBehalfOf} characters." });
            // a run that is queued has its work item and no record yet
            var run = new RunStore(state, RunnerNames.EngineService).Get(id) is { } stored && stored.Service == RunnerNames.EngineService ? stored : null;
            var item = new DbDataKit.Scheduling.ModuleWorkQueueStore(state, RunnerNames.EngineService).FindByRun(id);
            if (run is null && item is null) return Results.NotFound(new { error = $"There is no run {id}." });

            // only the person the run was started for, through the same console, takes its answer: it can hold rows of a table
            var asked = item is null ? null : WorkPayload.TryParse(item.PayloadJson, out _)?.RequestedBy;
            if (asked != RunnerControl.RequestedBy(held.Actor, person))
                return Results.Json(new { error = $"The run {id} was not started by this console for {person}; its answer goes only to the person who asked." }, statusCode: StatusCodes.Status403Forbidden);

            JsonNode? Described() => run is null ? new JsonObject { ["id"] = id.ToString(), ["outcome"] = "queued" } : Run(run);
            if (engine().Answers is { } answers && answers.TryTake(id, out var json))
                return Results.Json(new JsonObject { ["state"] = "done", ["run"] = Described(), ["answer"] = JsonNode.Parse(json) });
            if (run?.Run.Finished is null) return Results.Json(new JsonObject { ["state"] = "running", ["run"] = Described() }, statusCode: StatusCodes.Status202Accepted);
            if (run.Run.Outcome is not (RunOutcome.Succeeded or RunOutcome.CompletedWithFailures))
                return Results.Json(new JsonObject { ["state"] = "failed", ["run"] = Run(run), ["error"] = run.Run.Failure?.Message ?? $"The run ended {RunOutcomeNames.Of(run.Run.Outcome)} without an answer." }, statusCode: StatusCodes.Status422UnprocessableEntity);
            return Results.Json(new JsonObject
            {
                ["state"] = "gone", ["run"] = Run(run),
                ["error"] = $"This runner holds no answer of the run {id}: it was taken already, it was not taken within {RunAnswers.Keep.TotalMinutes:0} minutes, or another instance of the group ran it. Ask again.",
            }, statusCode: StatusCodes.Status410Gone);
        });

        // what the runs of a task recorded as steps, newest first (plan 28c E13): the outputs a product keeps with its runs (Sync's pass records and polling checks). Viewer.
        app.MapGet($"{root}/tasks/{{package}}/{{channel}}/{{task}}/steps/{{name}}", (string package, string channel, string task, string name, HttpContext context) =>
        {
            if (!ParseTask(package, channel, task, out var reference, out var bad)) return bad!;
            if (Deny(context, ServerRole.Viewer) is { } denied) return denied;
            if (!PackageManifestValidator.NameRule.IsMatch(name)) return Results.BadRequest(new { error = $"'{name}' is not a step name." });
            var query = context.Request.Query;
            var limit = 100;
            if (Text(query["limit"]) is { } limitText && (!int.TryParse(limitText, NumberStyles.None, CultureInfo.InvariantCulture, out limit) || limit is < 1 or > 500))
                return Results.BadRequest(new { error = "limit is a whole number from 1 to 500." });
            DateTimeOffset? before = null;
            if (Text(query["before"]) is { } beforeText)
            {
                if (!DateTimeOffset.TryParse(beforeText, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at)) return Results.BadRequest(new { error = "before is a time, such as 2026-11-07T12:00:00Z." });
                before = at;
            }

            var steps = new StepStore(state, TaskDeployments.FindProgressKeyOf(state, reference!)).Recent(name, limit, before, Text(query["key"]));
            return Results.Json(new JsonObject
            {
                ["task"] = reference!.ToString(),
                ["step"] = name,
                ["steps"] = new JsonArray(steps.Select(step => (JsonNode)new JsonObject
                {
                    ["key"] = step.Key, ["started"] = step.StartedAt.UtcDateTime.ToString("O"), ["completed"] = step.CompletedAt?.UtcDateTime.ToString("O"),
                    ["result"] = step.ResultJson is { } json ? JsonNode.Parse(json) : null,
                    ["payload"] = step.ResultPayload?.ToString("D"),
                }).ToArray()),
            });
        });

        // the streamed result of a step (plan 28c E06e): the file a step kept as a payload of its run (Sync's verification result). Viewer, as the steps are. Only a payload that is the result of a completed step of that name of that task is served.
        app.MapGet($"{root}/tasks/{{package}}/{{channel}}/{{task}}/steps/{{name}}/payloads/{{id:guid}}", (string package, string channel, string task, string name, Guid id, HttpContext context) =>
        {
            if (!ParseTask(package, channel, task, out _, out var bad)) return bad!;
            if (Deny(context, ServerRole.Viewer) is { } denied) return denied;
            if (!PackageManifestValidator.NameRule.IsMatch(name)) return Results.BadRequest(new { error = $"'{name}' is not a step name." });
            var gone = Results.NotFound(new { error = $"There is no result {id} of the step {name} of {package}/{channel}/{task} (the retention may have removed it)." });
            if (!new StepStore(state, TaskDeployments.FindProgressKeyOf(state, new TaskRef(package, channel, task))).IsResultPayload(name, id)) return gone;
            PayloadReader reader;
            try { reader = new PayloadStore(state).OpenRead(id); }
            catch (FileNotFoundException) { return gone; }
            return Results.Stream(reader, reader.Info.MediaType ?? "application/octet-stream");
        });

        app.MapPost($"{root}/tasks/{{package}}/{{channel}}/{{task}}/run", async (string package, string channel, string task, HttpContext context) =>
        {
            if (!ParseTask(package, channel, task, out var reference, out var bad)) return bad!;
            // a viewer may start a package's own read of a database's shape in a version an administrator approved; every other run needs the operator role, checked once the body names the version
            var mayOperate = caller(context).Authorize(ServerRole.Operator).Allowed;
            if (!mayOperate && !(MetadataPackage.IsTask(task) && caller(context).Authorize(ServerRole.Viewer).Allowed))
                return Deny(context, ServerRole.Operator, RunnerControl.RunVerb, engine(), reference!)!;
            // the built-in package reads through another package's slot, which only its own route checks (the slot is declared, the person is named)
            if (package == MetadataPackage.Name)
                return Results.Json(new { error = $"The built-in package {MetadataPackage.Name} is started with POST {root}/metadata/{{channel}}/{{task}}, which names the package and the slot it reads through." }, statusCode: StatusCodes.Status409Conflict);
            var inputs = new Dictionary<string, string>(StringComparer.Ordinal);
            var dryRun = false;
            var recordHttp = false;
            string? onBehalfOf = null;
            string? version = null;
            if (context.Request.ContentLength is null or > 0)
            {
                // a body is optional; a client may send it without a length (chunked), so it is read, not asked about
                using var reader = new StreamReader(context.Request.Body);
                var text = await reader.ReadToEndAsync(context.RequestAborted);
                if (text.Length > 1_000_000) return Results.BadRequest(new { error = "The body is larger than 1 MB." });
                if (!string.IsNullOrWhiteSpace(text))
                {
                    JsonNode? parsed;
                    try { parsed = JsonNode.Parse(text); }
                    catch (System.Text.Json.JsonException) { return Results.BadRequest(new { error = "The body is not JSON." }); }
                    if (parsed is not JsonObject body) return Results.BadRequest(new { error = "The body is a JSON object, such as {\"inputs\": {\"name\": \"value\"}}." });
                    if (body["dry_run"] is { } dry)
                    {
                        if (dry is not JsonValue dryValue || !dryValue.TryGetValue<bool>(out dryRun)) return Results.BadRequest(new { error = "dry_run is true or false." });
                    }

                    // a recorded run keeps what each HTTP slot sent and got, for its page; in production the answer carries a warning (Design: docs/integrations.md#recordings-of-a-run)
                    if (body["record_http"] is { } record)
                    {
                        if (record is not JsonValue recordValue || !recordValue.TryGetValue<bool>(out recordHttp)) return Results.BadRequest(new { error = "record_http is true or false." });
                    }

                    // a paired server that starts a run for a person it signed in names them (plan 28c E21); the run's record shows the person with the caller beside them
                    if (body["on_behalf_of"] is { } person)
                    {
                        if (person is not JsonValue personValue || !personValue.TryGetValue<string>(out onBehalfOf) || onBehalfOf.Length > RunnerControl.MaxOnBehalfOf)
                            return Results.BadRequest(new { error = $"on_behalf_of is the name of a person, text of at most {RunnerControl.MaxOnBehalfOf} characters." });
                    }

                    // a version the channel holds but does not serve, such as a staged one (plan 28c E21, step e): its manual-only task is run before it is served
                    if (body["version"] is { } named)
                    {
                        if (named is not JsonValue versionValue || !versionValue.TryGetValue<string>(out version) || version.Length is 0 or > 64)
                            return Results.BadRequest(new { error = "version is the text of a version of the package, at most 64 characters." });
                    }

                    if (body["inputs"] is { } given)
                    {
                        if (given is not JsonObject map) return Results.BadRequest(new { error = "inputs is an object of names and text values." });
                        foreach (var (name, value) in map)
                            inputs[name] = value is JsonValue v && v.TryGetValue<string>(out var valueText) ? valueText : value?.ToJsonString() ?? "";
                    }
                }
            }

            if (!mayOperate && !ViewerMayRead(new RunnerPublishing(state), reference!, version, dryRun, recordHttp))
            {
                engine().Control?.Refused(RunnerControl.RunVerb, reference!, caller(context).Actor, "a viewer starts only a read of a database's shape, in a version approved for it");
                return Results.Json(new { error = ViewerReadRefusal(reference!) }, statusCode: StatusCodes.Status403Forbidden);
            }

            // a dry run is only for a task that declares it honours one: any other would ignore the word and run for real
            // Design: docs/integrations.md#8-dry-run-and-trial-runs
            if (dryRun && engine().Control is { } dryGuard && await dryGuard.SupportsDryRunAsync(reference!, version, context.RequestAborted) == false)
            {
                dryGuard.Refused(RunnerControl.RunVerb, reference!, caller(context).Actor, "a dry run of a task that does not declare one would run for real");
                return Results.BadRequest(new { error = RunnerScheduler.DryRunRefusal(reference!) });
            }

            // a task that creates, alters or drops tables starts only through the operation task run, with the console's signature of the statements a person approved; a dry run of a task that declares one
            // writes nothing, so it needs none
            if (engine().Control is { } guard && await guard.IsDdlAsync(reference!, version, context.RequestAborted) == true
                && !(dryRun && await guard.SupportsDryRunAsync(reference!, version, context.RequestAborted) == true))
            {
                guard.Refused(RunnerControl.RunVerb, reference!, caller(context).Actor, "a DDL task starts only on the control service's signed request through task run");
                return Results.Json(new { error = $"{reference} creates, alters or drops tables, so it starts only from the console after a person approves its statements. It cannot be started from here." }, statusCode: StatusCodes.Status403Forbidden);
            }

            if (version is not null)
            {
                if (engine().Control is not { } staged) return Results.Json(new { error = "The runner is starting; try again in a moment." }, statusCode: StatusCodes.Status503ServiceUnavailable);
                RunNowResult ran;
                try { ran = await staged.RunVersionAsync(reference!, version, inputs, ActorOf(context), dryRun, onBehalfOf, context.RequestAborted, recordHttp: recordHttp); }
                catch (UnknownTaskException ex) { return Results.NotFound(new { error = ex.Message }); }
                catch (RunRequestRefusedException ex) { return Results.BadRequest(new { error = ex.Message }); }
                return ran.Queued
                    ? Results.Json(new JsonObject { ["task"] = reference!.ToString(), ["version"] = version, ["run_id"] = ran.RunId!.Value.ToString(), ["warning"] = await staged.RunWarningAsync(reference!, version, recordHttp, context.RequestAborted) }, statusCode: StatusCodes.Status202Accepted)
                    : Results.Json(new JsonObject { ["task"] = reference!.ToString(), ["queued"] = false, ["error"] = $"{reference} is queued or running already." }, statusCode: StatusCodes.Status409Conflict);
            }

            var warning = engine().Control is { } warns ? await warns.RunWarningAsync(reference!, null, recordHttp, context.RequestAborted) : null;
            return Control(engine(), control =>
            {
                var result = control.RunNow(reference!, inputs, ActorOf(context), dryRun, onBehalfOf, recordHttp: recordHttp);
                return result.Queued
                    ? Results.Json(new JsonObject { ["task"] = reference!.ToString(), ["run_id"] = result.RunId!.Value.ToString(), ["warning"] = warning }, statusCode: StatusCodes.Status202Accepted)
                    : Results.Json(new JsonObject { ["task"] = reference!.ToString(), ["queued"] = false, ["error"] = $"{reference} is queued or running already." }, statusCode: StatusCodes.Status409Conflict);
            });
        });

        // stops one run by its id (plan 28c E12g): a run not started is cancelled, one that runs is asked to stop (its loop cancels the task, a stopped run is not retried). Operator; audited as runner.run.cancel with the task.
        app.MapPost($"{root}/runs/{{id:guid}}/cancel", (Guid id, HttpContext context) =>
        {
            if (Deny(context, ServerRole.Operator) is { } denied) return denied;
            return Control(engine(), control =>
            {
                var (outcome, task) = control.CancelRun(id, ActorOf(context));
                return outcome switch
                {
                    RunCancelOutcome.Unknown => Results.NotFound(new { error = RunCancelText.Unknown(id) }),
                    RunCancelOutcome.AlreadyEnded => Results.Json(new JsonObject { ["run_id"] = id.ToString(), ["task"] = task?.ToString(), ["cancelled"] = false, ["error"] = RunCancelText.AlreadyEnded(id) }, statusCode: StatusCodes.Status409Conflict),
                    _ => Results.Json(new JsonObject { ["run_id"] = id.ToString(), ["task"] = task?.ToString(), ["cancelled"] = true, ["state"] = RunCancelText.State(outcome) }, statusCode: StatusCodes.Status202Accepted),
                };
            });
        });

        app.MapPost($"{root}/tasks/{{package}}/{{channel}}/{{task}}/pause", (string package, string channel, string task, HttpContext context) =>
        {
            if (!ParseTask(package, channel, task, out var reference, out var bad)) return bad!;
            if (Deny(context, ServerRole.Operator, RunnerControl.PauseVerb, engine(), reference!) is { } denied) return denied;
            return Control(engine(), control =>
            {
                control.Pause(reference!, ActorOf(context));
                return Results.Json(new JsonObject { ["task"] = reference!.ToString(), ["paused"] = true });
            });
        });

        app.MapPost($"{root}/tasks/{{package}}/{{channel}}/{{task}}/resume", (string package, string channel, string task, HttpContext context) =>
        {
            if (!ParseTask(package, channel, task, out var reference, out var bad)) return bad!;
            if (Deny(context, ServerRole.Operator, RunnerControl.ResumeVerb, engine(), reference!) is { } denied) return denied;
            return Control(engine(), control =>
            {
                control.Resume(reference!, ActorOf(context));
                return Results.Json(new JsonObject { ["task"] = reference!.ToString(), ["paused"] = false });
            });
        });

        RunnerOperatorApi.Map(app, root, state, engine, (context, needed, verb, reference) => Deny(context, needed, verb, engine(), reference), ActorOf);

        MapSchedule(app, root, engine, context => Deny(context, ServerRole.Viewer));
    }

    /// <summary>Where a task's schedule stands: <c>GET .../tasks/{package}/{channel}/{task}/schedule?version=</c> (position, pause, items in flight, the version served; <c>version</c> names a version the Runner holds whose production-read warning is wanted instead of the served one's), the warning a recorded run of the task would carry (null outside production), which the task's panel shows when recording is ticked, and the warning a run carries when a read slot its channel leaves unbound reads production's connection (null when none does), which the panel shows above its run button.</summary>
    private static void MapSchedule(IEndpointRouteBuilder app, string root, Func<RunnerHost> engine, Func<HttpContext, IResult?> viewer)
    {
        static string? Time(DateTimeOffset? at) => at?.UtcDateTime.ToString("O");

        app.MapGet($"{root}/tasks/{{package}}/{{channel}}/{{task}}/schedule", async (string package, string channel, string task, HttpContext context) =>
        {
            if (!ParseTask(package, channel, task, out var reference, out var bad)) return bad!;
            if (viewer(context) is { } denied) return denied;
            var readsProduction = engine().Control is { } warns ? await warns.ProductionReadWarningAsync(reference!, context.Request.Query["version"] is [{ Length: > 0 } version] ? version : null, context.RequestAborted) : null;
            return Control(engine(), control =>
            {
                var state = control.ScheduleState(reference!);
                return Results.Json(new JsonObject
                {
                    ["task"] = reference!.ToString(), ["handled_up_to"] = Time(state.HandledUpTo), ["paused"] = state.PausedBy is not null, ["paused_by"] = state.PausedBy, ["paused_at"] = Time(state.PausedAt),
                    ["running"] = state.Running, ["queued"] = state.Queued, ["version"] = state.Version,
                    ["recording_warning"] = control.RecordingWarning(reference!, recordHttp: true),
                    ["production_read_warning"] = readsProduction,
                });
            });
        });
    }

    public static JsonObject Status(StateDatabase state, RunnerHost engine, string instanceId, RunnerApiOptions options)
    {
        var status = new JsonObject
        {
            ["product"] = options.Product,
            ["version"] = options.Version,
            ["instance_id"] = instanceId,
            ["runner_instance"] = engine.InstanceId?.ToString(),
            ["running"] = engine.Control is not null,
            ["state_engine"] = state.Dialect.Engine,
            ["group"] = engine.Group,
            ["capabilities"] = new JsonObject(engine.Capabilities.OrderBy(c => c.Key, StringComparer.Ordinal).Select(c => KeyValuePair.Create(c.Key, (JsonNode?)JsonValue.Create(c.Value)))),
        };
        if (engine.Control is not { } control)
        {
            status["channels"] = new JsonArray();
            status["tasks"] = new JsonArray();
            status["problems"] = new JsonArray([.. StrayProblems(engine)]);
            status["instances"] = new JsonArray();
            options.DecorateStatus?.Invoke(status);
            return status;
        }

        var scheduler = control.Status();
        status["channels"] = new JsonArray(engine.Channels.Select(c => (JsonNode)JsonValue.Create(c)!).ToArray());
        status["worker_id"] = scheduler.WorkerId;
        status["running_here"] = scheduler.RunningHere;
        status["max_concurrent_runs"] = scheduler.MaxConcurrentRuns;
        status["tasks"] = new JsonArray(scheduler.Tasks.Select(t => (JsonNode)new JsonObject
        {
            ["package"] = t.Task.Package,
            ["channel"] = t.Task.Channel,
            ["task"] = t.Task.Task,
            ["version"] = t.Version,
            ["next_due"] = t.NextDue?.UtcDateTime.ToString("O"),
            ["last_run"] = t.LastRun is null ? null : Run(t.LastRun),
            ["running"] = t.Running,
            ["queued"] = t.Queued,
            ["next_attempt_at"] = t.NextAttemptAt?.UtcDateTime.ToString("O"),
            ["paused"] = t.Paused,
            ["paused_by"] = t.PausedBy,
            ["problem"] = t.Problem,
            ["required_labels"] = new JsonArray((t.RequiredLabels ?? []).Select(l => (JsonNode)JsonValue.Create(l)!).ToArray()),
            ["waiting_reason"] = t.WaitingReason,
            ["ddl"] = t.Ddl,
        }).ToArray());
        status["instances"] = RunnerGroupApi.Instances(state, engine);
        status["triggers"] = new JsonArray(control.Triggers.Statuses().Select(t => (JsonNode)new JsonObject
        {
            ["package"] = t.Task.Package, ["channel"] = t.Task.Channel, ["task"] = t.Task.Task, ["kind"] = t.Kind, ["id"] = t.Id, ["state"] = t.State,
            ["last_fired"] = t.LastFiredAt?.UtcDateTime.ToString("O"), ["problem"] = t.Problem,
        }).ToArray());
        status["problems"] = new JsonArray([.. StrayProblems(engine), .. scheduler.Problems.Select(p => (JsonNode)new JsonObject { ["subject"] = p.Subject, ["message"] = p.Message, ["at"] = p.At.UtcDateTime.ToString("O") })]);
        options.DecorateStatus?.Invoke(status);
        return status;
    }

    // a channel the group's runner.yaml names and the channels list does not hold: not served, and shown with the other problems until the corrected settings arrive
    private static IEnumerable<JsonNode> StrayProblems(RunnerHost engine) =>
        engine.StrayChannels.Select(p => (JsonNode)new JsonObject { ["subject"] = RunnerGroupConfig.FileName, ["message"] = p, ["at"] = null });

    public static JsonObject Run(StoredRun run)
    {
        var task = run.Task ?? (TaskRef.TryParse(run.Run.JobId, out var parsed) ? parsed.Task : run.Run.JobId);
        return new JsonObject
        {
            ["id"] = run.Id.ToString(),
            ["package"] = run.Package,
            ["package_version"] = run.PackageVersion,
            ["channel"] = run.Channel,
            // the named deployment of the channel it ran in; null in the channel's own deployment
            ["deployment"] = run.NamedDeployment,
            ["task"] = task,
            ["attempt"] = run.Attempt,
            ["outcome"] = RunOutcomeNames.Of(run.Run.Outcome),
            ["started"] = run.Run.Started.UtcDateTime.ToString("O"),
            ["finished"] = run.Run.Finished?.UtcDateTime.ToString("O"),
            ["rows"] = run.Run.Rows,
            ["failed_item"] = run.Run.FailedItem,
            ["failure"] = run.Run.Failure is null ? null : new JsonObject { ["kind"] = run.Run.Failure.Kind, ["message"] = run.Run.Failure.Message, ["id"] = run.Run.Failure.Id },
            // how the run ran (suite, sandboxed, unsandboxed) with the label people read and who allowed it or why; null for a run recorded before runs were labelled
            ["isolation"] = run.Isolation,
            ["isolation_label"] = run.Isolation is null ? null : RunIsolation.Label(run.Isolation),
            ["isolation_note"] = run.IsolationNote,
            // the run that started this one and waited for it; null for a run a schedule, a trigger or a person started
            ["parent_run"] = run.ParentRunId?.ToString(),
        };
    }

    private static string PartText(ProgressValue value) => value.Value switch { DateTimeOffset at => at.UtcDateTime.ToString("O"), IFormattable f => f.ToString(null, CultureInfo.InvariantCulture), var other => other.ToString() ?? "" };

    private static string? Text(Microsoft.Extensions.Primitives.StringValues values) => values.Count == 0 || string.IsNullOrWhiteSpace(values[0]) ? null : values[0];

    internal static bool ParseTask(string package, string channel, string task, out TaskRef? reference, out IResult? bad)
    {
        reference = null;
        bad = null;
        if (TaskRef.Problem(package, channel, task) is { } problem)
        {
            bad = Results.BadRequest(new { error = problem });
            return false;
        }

        reference = new TaskRef(package, channel, task);
        return true;
    }

    private static IResult Control(RunnerHost engine, Func<RunnerControl, IResult> act)
    {
        if (engine.Control is not { } control) return Results.Json(new { error = "The runner is starting; try again in a moment." }, statusCode: StatusCodes.Status503ServiceUnavailable);
        try { return act(control); }
        catch (UnknownTaskException ex) { return Results.NotFound(new { error = ex.Message }); }
        catch (RunRequestRefusedException ex) { return Results.BadRequest(new { error = ex.Message }); }
    }

    /// <summary>
    /// Whether a viewer may start <paramref name="task"/>: a package's own <c>discover</c> or <c>describe</c> (the names of the built-in package's reads), in the <paramref name="version"/> the call names, when an administrator approved that
    /// version in the channel (the approval to run it outside the sandbox: the author's code was reviewed). A dry run or a recorded run is the operator's. The read changes nothing, and the console asking for it has checked that the person may
    /// read the project.
    /// Design: docs/authoring-metadata.md#who-may-read-a-databases-shape
    /// </summary>
    internal static bool ViewerMayRead(RunnerPublishing publishing, TaskRef task, string? version, bool dryRun, bool recordHttp) =>
        MetadataPackage.IsTask(task.Task) && version is not null && !dryRun && !recordHttp && publishing.UnsandboxedGrant(task.Package, task.Channel, version) is not null;

    /// <summary>What a viewer is told when a package's own read is not theirs to start.</summary>
    internal static string ViewerReadRefusal(TaskRef task) =>
        $"{task} is the package's own code: a viewer starts it only in a version an administrator approved in '{task.Channel}' (Run outside the sandbox on the Runner's Packages page). Until then it needs the operator role.";

    private static IResult? DenyCall(RunnerCaller caller, ServerRole needed, string? verb, RunnerHost? engine, TaskRef? task)
    {
        var decision = caller.Authorize(needed);
        if (decision.Allowed) return null;
        // a refused act is on record too, so an operator reading the audit sees who tried
        if (verb is not null && task is not null && engine?.Control is { } control) control.Refused(verb, task, caller.Actor, decision.Reason ?? "the role is not enough");
        return Results.Json(new { error = $"This needs the {decision.Needed.ToString().ToLowerInvariant()} role." }, statusCode: StatusCodes.Status403Forbidden);
    }
}
