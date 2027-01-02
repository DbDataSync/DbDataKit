using System.Text.Json;
using System.Text.Json.Nodes;
using DbDataKit.Operations;
using DbDataKit.Web.Auth;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.Timeouts;
using Microsoft.AspNetCore.Mvc;

namespace DbDataKit.Server;

/// <summary>The body of <c>POST api/deploys</c>: the build (Workspace server, workspace, project, draft, build), the target, and what the deploy of its kind takes (<see cref="DeployBuildRequest"/>); <c>previews</c> sends an app build as a preview of that instance, named <c>previewName</c> (by default <c>&lt;app&gt;-&lt;draft&gt;</c>), in <c>channel</c> (by default <c>dev</c>).</summary>
public sealed record DeployBody(string? WorkspaceServer, string? Workspace, string? Project, string? Draft, string? Build, string? Target, string? Channel = null, bool Serve = false, int? ExpectedVersion = null,
    Dictionary<string, string>? Bind = null, string? DataSource = null, List<string>? Adopt = null, string? Model = null, string? Note = null, bool ConfirmPreflight = false, string? Previews = null, string? PreviewName = null,
    string? PreviewInstance = null, bool ConfirmCompatibility = false)
{
    /// <summary>What a body that still names <c>previewInstance</c> is told: read as a deploy of a version, it would publish a preview to production.</summary>
    public const string PreviewInstanceGone = "\"previewInstance\" is not read: a preview is an instance of its own. Name the instance it previews as \"previews\", and optionally the preview's \"previewName\" and \"channel\".";
}

/// <summary>The body of <c>POST api/deploys/handover</c>: the Gateway, and the clients whose definitions the console takes over (by default the Workspace servers' publisher keys the Gateway lists).</summary>
public sealed record DeployHandoverBody(string? Gateway, List<string>? Clients = null);

/// <summary>The body of <c>POST api/deploys/{id}/activate</c>: whether the person confirms the errors the preflight found (the Runner keeps the confirmation with the activation).</summary>
public sealed record DeployActivateBody(bool Confirm = false, bool ConfirmCompatibility = false);

/// <summary>
/// The body of <c>POST api/deploys/{id}/runs</c>: the task, its inputs (names and text values), whether the version the channel serves runs it (<c>served</c>) rather than the version the deploy staged, and whether the call waits for
/// the run's answer (<c>answer</c>: the rows of a preview, a strategy's candidates, passed on and kept nowhere). <c>dryRun</c> asks for a dry run of the staged version (a task that declares one); <c>statements</c> are the exact
/// statements the person read and approved for a task that creates, alters or drops tables, which the console signs with the run. <c>checkedRun</c> is the dry run of Build's <c>apply_plan</c> that read the same plan: the console
/// reads from it the columns the plan takes away and asks the linked Gateways who reads them before it starts the run.
/// </summary>
public sealed record DeployRunBody(string? Task, Dictionary<string, string>? Inputs = null, bool Served = false, bool Answer = false, bool DryRun = false, string? Statements = null, string? CheckedRun = null);

/// <summary>The body of <c>POST api/deploys/{id}/binding-test</c>: the slot of the package and the role of its login (default, read or write).</summary>
public sealed record DeployBindingTestBody(string? Slot, string? Role = null);

/// <summary>
/// The body of <c>POST api/deploys/{id}/contract</c>: the run of <c>contract</c> that read the plan, the plan's hash the person approves, the plan's statements as that run reported them (what the person read), and the consumers the
/// person allows (<c>&lt;name&gt;@&lt;channel&gt;</c>, <c>gateway:&lt;name&gt;</c>).
/// </summary>
public sealed record DeployContractBody(string? PlanRun, string? Approve, List<string>? AllowConsumer = null, string? Statements = null);

/// <summary>
/// The deploy of a build from a Workspace server to a Runner or a Gateway, by the console as the signed-in person: <c>POST api/deploys</c> deploys, <c>GET api/deploys?workspace_server=&amp;workspace=&amp;project=&amp;draft=&amp;build=</c>
/// lists what was deployed from a Workspace server, newest first (each parameter named after the server narrows the list), the record the Builds and Runs tabs read. The runs of a deploy to a Runner go through the console too:
/// <c>POST api/deploys/{id}/runs</c> starts a task (with <c>answer</c>, waits for its answer), <c>GET api/deploys/{id}/runs/{run}/answer</c> takes the answer of a run started earlier, <c>GET api/deploys/{id}/runs/{run}?step=</c>
/// reads a run and its steps, <c>GET api/deploys/{id}/runs?task=&amp;step=</c> reads the newest run of a task in the deploy's channel, <c>GET api/deploys/{id}/production-read-warning?task=&amp;served=</c> says what a run of a task
/// would warn of when a read slot reads production's connection, <c>POST api/deploys/{id}/binding-test</c> tests a slot's login on the Runner, <c>POST api/deploys/{id}/contract</c> runs a Store model's approved contract, and
/// <c>POST api/deploys/{id}/activate</c> activates a version a deploy staged in production for its preflight. <c>POST api/deploys/handover</c> makes the console the owner, on a Gateway, of what the Workspace servers' publisher
/// keys published there.
/// <para>
/// Each route runs one of <see cref="DeployOperations"/> as the signed-in person and answers in the shape the Workspace's screens read: the operation's output, with the Runner's records laid out as the screens have them, and a
/// refusal's details beside its words. A deploy to a Gateway and a preview of an app are not operations yet: the route runs them through <see cref="ConsoleDeploys"/> as before.
/// </para>
/// </summary>
[ApiController]
[Route("api/deploys")]
[Authorize(Policies.Viewer)]
public sealed class DeploysController(DeployOperations operations, ConsoleDeploys deploys, OperationPipeline pipeline, CurrentUser currentUser) : ControllerBase
{
    private RelayPerson Person => new(User.FindFirst(ConsoleHost.Auth.UserIdClaim)?.Value ?? User.Identity?.Name ?? "unknown", User.Identity?.Name);

    private async Task<IActionResult> RunAsync<TOutput>(Operation operation, JsonObject input, Func<TOutput, IActionResult> answer, CancellationToken cancellation)
    {
        var result = await OperationActions.RunAsync(pipeline, operation, currentUser, input, cancellation);
        return result.Error is { } error ? Refused(error) : answer((TOutput)result.Value!);
    }

    /// <summary>A refusal as the screens read it: the operation's answer, with what its details carry (the steps, the deploy kept, an adoption asked for) beside the words as well.</summary>
    private static IActionResult Refused(OperationError error)
    {
        var refused = (ObjectResult)OperationActions.Refused(error);
        var body = error.Answer();
        foreach (var (name, value) in error.Details ?? [])
            if (!body.ContainsKey(name)) body[name] = value?.DeepClone();
        return new ObjectResult(body) { StatusCode = refused.StatusCode };
    }

    private static JsonNode? Json<T>(T value) => JsonSerializer.SerializeToNode(value, OperationJson.Options);

    private static JsonObject Object<T>(T value) => (JsonObject)Json(value)!;

    // a deploy reads the build, sends its files and, in prod, waits for the preflight (ConsoleDeploys.PreflightWait, two minutes): longer than the host's default request timeout,
    // which would cancel it midway and answer 504 with no body; the deploy bounds its own waits
    [HttpPost]
    [DisableRequestTimeout]
    public async Task<IActionResult> Deploy([FromBody] DeployBody body, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(body.WorkspaceServer) || string.IsNullOrWhiteSpace(body.Workspace) || string.IsNullOrWhiteSpace(body.Project) || string.IsNullOrWhiteSpace(body.Draft) || string.IsNullOrWhiteSpace(body.Build)
            || string.IsNullOrWhiteSpace(body.Target))
            return BadRequest(new { error = "Name the build (\"workspaceServer\", \"workspace\", \"project\", \"draft\", \"build\") and the Runner or Gateway it goes to (\"target\")." });
        if (body.PreviewInstance is not null) return BadRequest(new { error = DeployBody.PreviewInstanceGone });
        if (body.Previews is not null || await deploys.TargetProductAsync(body.Target, ct) == DbDataKit.Deploy.DeployProducts.Gateway)
        {
            var done = await deploys.DeployAsync(new DeployBuildRequest(body.WorkspaceServer, body.Workspace, body.Project, body.Draft, body.Build, body.Target, body.Channel, body.Serve, body.ExpectedVersion, body.Bind, body.DataSource, body.Adopt,
                body.Model, body.Note, body.ConfirmPreflight, body.Previews, body.PreviewName), Person, ct);
            return StatusCode(done.Status, done.Body);
        }

        var input = OperationActions.Input(("workspace_server", body.WorkspaceServer), ("workspace", body.Workspace), ("project", body.Project), ("draft", body.Draft), ("build", body.Build), ("target", body.Target), ("channel", body.Channel),
            ("serve", body.Serve), ("expected_version", body.ExpectedVersion), ("bind", body.Bind is null ? null : JsonSerializer.SerializeToNode(body.Bind)), ("model", body.Model), ("note", body.Note),
            ("confirm_preflight", body.ConfirmPreflight), ("confirm_compatibility", body.ConfirmCompatibility));
        return await RunAsync<DeployCreated>(operations.Create, input, done =>
        {
            // a preflight still running is not a refusal: the version is staged and waits, and the person activates it once the run has ended
            var status = done.Deployed.Preflight is { State: "running" } ? 202 : 200;
            return StatusCode(status, new JsonObject { ["steps"] = Json(done.Steps), ["deployed"] = Deployed(done.Deployed), ["deploy"] = Json(done.Deploy) });
        }, ct);
    }

    /// <summary><c>POST api/deploys/handover</c>: the console takes over, on one Gateway, what the Workspace servers' publisher keys published there, as the person (an administrator of that Gateway).</summary>
    [HttpPost("handover")]
    public Task<IActionResult> HandOver([FromBody] DeployHandoverBody body, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(body.Gateway))
            return Task.FromResult<IActionResult>(BadRequest(new { error = "Name the Gateway (\"gateway\") on which the console takes over what the Workspace servers' publisher keys published." }));
        return RunAsync<DeployHandedOver>(operations.Handover, OperationActions.Input(("gateway", body.Gateway.Trim()), ("clients", body.Clients is null ? null : JsonSerializer.SerializeToNode(body.Clients))), done => Ok(Json(done)), ct);
    }

    [HttpGet]
    public Task<IActionResult> List([FromQuery(Name = "workspace_server")] string? workspaceServer, [FromQuery] string? workspace, [FromQuery] string? project, [FromQuery] string? draft, [FromQuery] string? build,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(workspaceServer))
            return Task.FromResult<IActionResult>(BadRequest(new { error = "Name the Workspace server (workspace_server) whose builds' deploys to list." }));
        return RunAsync<DeployList>(operations.List, OperationActions.Input(("workspace_server", workspaceServer), ("workspace", workspace), ("project", project), ("draft", draft), ("build", build)), list => Ok(Json(list)), ct);
    }

    [HttpPost("{id}/runs")]
    public Task<IActionResult> Run(string id, [FromBody] DeployRunBody body, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(body.Task))
            return Task.FromResult<IActionResult>(BadRequest(new { error = "The body is a JSON object with the \"task\" to run (a manual-only task of the version the deploy staged, or any task with \"served\": true) and optionally its \"inputs\", an object of names and text values." }));
        var input = OperationActions.Input(("deploy", id), ("task", body.Task.Trim()), ("inputs", body.Inputs is null ? null : JsonSerializer.SerializeToNode(body.Inputs)), ("served", body.Served), ("answer", body.Answer),
            ("dry_run", body.DryRun), ("statements", body.Statements), ("checked_run", body.CheckedRun));
        return RunAsync<DeployRunStarted>(operations.RunStart, input, started =>
        {
            if (started.Answered is { } answered)
            {
                var screen = Answer(answered);
                screen["warning"] = started.Run.Warning;
                return StatusCode(AnswerStatus(answered), screen);
            }

            return StatusCode(202, new JsonObject { ["steps"] = Json(started.Steps), ["run"] = Run(started.Run, started.Place), ["deploy"] = Json(started.Deploy) });
        }, ct);
    }

    [HttpGet("{id}/runs/{run}/answer")]
    public Task<IActionResult> AnswerOf(string id, string run, CancellationToken ct) =>
        RunAsync<DeployRunAnswered>(operations.RunAnswer, OperationActions.Input(("deploy", id), ("run", run)), answered => StatusCode(AnswerStatus(answered), Answer(answered)), ct);

    [HttpGet("{id}/runs")]
    public Task<IActionResult> Newest(string id, [FromQuery] string? task, [FromQuery] string? step, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(task) || task.Length > 64)
            return Task.FromResult<IActionResult>(BadRequest(new { error = "Name the task whose newest run in the deploy's channel to read: ?task=, and optionally ?step= for the steps it recorded." }));
        return RunAsync<DeployRunNewest>(operations.RunNewest, OperationActions.Input(("deploy", id), ("task", task.Trim()), ("step", step)), newest => Ok(new JsonObject
        {
            ["package"] = newest.Package, ["channel"] = newest.Channel, ["task"] = newest.Task, ["runner"] = newest.Runner, ["runner_name"] = newest.RunnerName, ["link"] = newest.Link,
            ["run"] = newest.Run is { } shown ? StagedRun(shown, !string.IsNullOrWhiteSpace(step)) : null,
        }), ct);
    }

    [HttpGet("{id}/runs/{run}")]
    public Task<IActionResult> RunOf(string id, string run, [FromQuery] string? step, CancellationToken ct) =>
        RunAsync<DeployRunShown>(operations.RunShow, OperationActions.Input(("deploy", id), ("run", run), ("step", step)), shown => Ok(new JsonObject { ["run"] = StagedRun(shown, !string.IsNullOrWhiteSpace(step)) }), ct);

    [HttpGet("{id}/production-read-warning")]
    public Task<IActionResult> ProductionReadWarning(string id, [FromQuery] string? task, [FromQuery] bool served, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(task) || task.Length > 64)
            return Task.FromResult<IActionResult>(BadRequest(new { error = "Name the task whose run to warn about: ?task=." }));
        return RunAsync<DeployRunWarning>(operations.RunWarning, OperationActions.Input(("deploy", id), ("task", task.Trim()), ("served", served)), warning => Ok(Json(warning)), ct);
    }

    [HttpPost("{id}/binding-test")]
    public Task<IActionResult> TestBinding(string id, [FromBody] DeployBindingTestBody body, CancellationToken ct)
    {
        var slot = body.Slot?.Trim();
        var role = string.IsNullOrWhiteSpace(body.Role) ? "default" : body.Role.Trim();
        if (string.IsNullOrWhiteSpace(slot) || slot.Length > 64 || role is not ("default" or "read" or "write"))
            return Task.FromResult<IActionResult>(BadRequest(new { error = "The body is a JSON object with the \"slot\" to try (the connection's slot in the deployed package) and optionally the \"role\" of its login (default, read or write)." }));
        return RunAsync<DeployBindingTested>(operations.BindingTest, OperationActions.Input(("deploy", id), ("slot", slot), ("role", role)), tested => Ok(Json(tested)), ct);
    }

    [HttpPost("{id}/activate")]
    [DisableRequestTimeout]   // waits for the Runner's instances to have the staged version ready
    public Task<IActionResult> Activate(string id, [FromBody] DeployActivateBody? body, CancellationToken ct) =>
        RunAsync<DeployActivated>(operations.Activate, OperationActions.Input(("deploy", id), ("confirm", body?.Confirm ?? false), ("confirm_compatibility", body?.ConfirmCompatibility ?? false)),
            activated => StatusCode(activated.Activation == "waiting" ? 202 : 200, Json(activated)), ct);

    [HttpPost("{id}/contract")]
    public Task<IActionResult> Contract(string id, [FromBody] DeployContractBody body, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(body.Approve) || !Guid.TryParse(body.PlanRun, out _))
            return Task.FromResult<IActionResult>(BadRequest(new { error = "The body is a JSON object with \"planRun\" (the run of contract that read the plan), \"approve\" (that plan's hash) and optionally \"allowConsumer\", the confirmations of the compatibility check: a reader's node id, <name>@<channel>, its name, or server:<name>." }));
        var input = OperationActions.Input(("deploy", id), ("plan_run", body.PlanRun), ("approve", body.Approve.Trim()), ("statements", body.Statements),
            ("allow_consumer", body.AllowConsumer is null ? null : JsonSerializer.SerializeToNode(body.AllowConsumer)));
        return RunAsync<DeployContracted>(operations.Contract, input, contracted => StatusCode(202, new JsonObject
        {
            ["steps"] = Json(contracted.Steps), ["run"] = Run(contracted.Run, contracted.Place), ["checked"] = contracted.Checked, ["gateways"] = contracted.Gateways,
        }), ct);
    }

    /// <summary>What a Runner answered a deploy with, as the Builds tab reads it: the Runner's answer to <c>package publish</c> beside what the console added.</summary>
    private static JsonObject Deployed(DeployedPackage deployed)
    {
        var screen = Object(deployed.Published);
        screen["tasks"] = Json(deployed.Tasks);
        screen["skipped"] = deployed.Skipped;
        screen["target"] = deployed.Target;
        screen["runner"] = deployed.Runner;
        screen["fetched"] = deployed.Fetched;
        if (deployed.Preflight is { } preflight) screen["preflight"] = Json(preflight);
        if (deployed.Operations is { } operations)
        {
            var package = operations.Published is { } published ? Object(published) : [];
            package["tasks"] = Json(operations.Tasks);
            package["fetched"] = operations.Fetched;
            if (operations.Error is { } error) package["error"] = error;
            package["deploy"] = Json(operations.Deploy);
            screen["operations"] = package;
        }

        return screen;
    }

    /// <summary>A run started, as the screens read it: the run's id and the Runner's warning beside where it runs.</summary>
    private static JsonObject Run(DbDataKit.Runner.Api.RunnerTaskStarted run, DeployRunPlace place)
    {
        var screen = Object(place);
        screen["run_id"] = run.Run;
        screen["warning"] = run.Warning;
        return screen;
    }

    /// <summary>A run, as the screens read it: its outcome, its failure in words and the steps of the name asked for, with their results.</summary>
    private static JsonObject StagedRun(DeployRunShown shown, bool withSteps)
    {
        var run = shown.Run.Run;
        var screen = new JsonObject
        {
            ["id"] = run.Id, ["task"] = run.Task, ["outcome"] = run.Outcome, ["started"] = run.Started, ["finished"] = run.Finished, ["version"] = run.PackageVersion,
            ["failure"] = run.Failure is { } message ? new JsonObject { ["kind"] = null, ["message"] = message } : null,
        };
        if (withSteps)
            screen["steps"] = new JsonArray([.. shown.Steps.Select(s => (JsonNode?)new JsonObject
            {
                ["key"] = s.Key, ["started"] = s.Started, ["completed"] = s.Completed, ["result"] = s.Result is null ? null : JsonNode.Parse(s.Result),
            })]);
        return screen;
    }

    /// <summary>Where a run's answer stands, as the screens read it: the answer itself as JSON, not as text.</summary>
    private static JsonObject Answer(DeployRunAnswered answered)
    {
        var screen = Object(answered);
        screen.Remove("answer");
        screen.Remove("error");
        if (answered.Answer is { } answer) screen["answer"] = JsonNode.Parse(answer);
        if (answered.Error is { } error) screen["error"] = error;
        return screen;
    }

    // the statuses the screens tell an answer's states by: taken (200), still going (202), the run or its answer failed (422), gone (410)
    private static int AnswerStatus(DeployRunAnswered answered) => answered.State switch
    {
        "done" => 200,
        "running" => 202,
        "failed" => 422,
        _ => 410,
    };
}
