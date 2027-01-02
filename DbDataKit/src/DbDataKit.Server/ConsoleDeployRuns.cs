using System.Text.Json;
using System.Text.Json.Nodes;
using DbDataKit.Deploy;
using DbDataKit.Lineage;
using DbDataKit.State;
using DbDataKit.Web.Auth;
using DbDataKit.Web.Trust;

namespace DbDataKit.Server;

/// <summary>What a run call of <see cref="ConsoleDeployRuns"/> answered: the HTTP status and the body (the run, the test or the refusal in words).</summary>
public sealed record DeployRunOutcome(int Status, JsonObject Body)
{
    public static DeployRunOutcome Error(int status, string message) => new(status, new JsonObject { ["error"] = message });
}

/// <summary>
/// The runs of what the console deployed from a build (Design: docs/publishing.md#runs-of-a-deployed-build): a run of a manual task of the version a deploy staged, or of any task of the version the channel serves; a run and the steps it
/// recorded; the Runner's test of a slot's binding; and a Store model's approved contract, after the compatibility check was asked which nodes read what it drops. Each call names a deploy the console keeps (<see cref="DeployStore"/>):
/// the deploy says the Runner, the package, the channel and the version, so the screens of a Workspace project never ask the Workspace server where a build went, and the Workspace server never calls the Runner. The calls go to the
/// Runner as the signed-in person (<see cref="ConsolePromotions.LinkFor"/>), who must hold the role the Runner asks for there (operator to run, administrator to test a login or activate); of the Workspace server the console asks only
/// that the person may read the project the deploy came from (<see cref="ConsoleDeploys.ProjectRefusalAsync"/>).
/// </summary>
/// A task that creates, alters or drops tables starts through the Runner's operation <c>task run</c> with the statements the person approved (<see cref="DdlApproval"/>), which the console signs; its dry run, which needs no approval, goes as
/// any other run.
/// An approved run of Build's <c>apply_plan</c> is asked of the compatibility check first (<see cref="ApplyPlanConsumersAsync"/>), so a plan that drops a column another node reads is held with a warning before it is queued, until the person confirms it.
public sealed class ConsoleDeployRuns(ConsoleDeploys deploys, ConsoleInstances instances, ConsoleRelay relay, ConsolePromotions promotions, AuditLog audit, ConsoleServerOperations operations, DbDataKit.Operations.OperationPipeline pipeline,
    ConsoleGroupLinks links)
{
    /// <summary>The audit verbs (the words of the Workspace server's own run routes, in the form an audit verb takes).</summary>
    public const string RunVerb = "build.run";
    public const string BindingTestVerb = "build.binding_test";
    public const string ContractVerb = "build.contract";
    public const string AllowConsumerVerb = "build.contract.allow_consumer";

    private sealed class Refusal(int status, string message) : Exception(message)
    {
        public int Status { get; } = status;
    }

    /// <summary>A deploy the calls run against: the record, the Runner it went to and the Workspace server it came from.</summary>
    private sealed record Deployed(DeployRecord Record, string Package, string Channel, int Version, RegisteredInstance Runner, DeployTarget Target, RegisteredInstance WorkspaceServer)
    {
        public string What(string task, string version) => $"{Record.WorkspaceServer}/{Record.Workspace}/{Record.Project}/{Record.Draft}/{Record.Build}: {Package}/{Channel}/{task} {version} on {Runner.Name}";
    }

    /// <summary>
    /// The deploy <paramref name="deployId"/>, when it put a version of a package on a channel of a Runner the console still manages, and the Workspace server it came from lets the person read its project; a refusal in words
    /// otherwise.
    /// </summary>
    private async Task<Deployed> FindAsync(string deployId, RelayPerson person, CancellationToken ct)
    {
        var record = deploys.Store.Get(deployId) ?? throw new Refusal(404, $"The console has no deploy '{deployId}'.");
        var workspaceServer = instances.Registry.Find(record.WorkspaceServer) ?? throw new Refusal(404, $"The Workspace server {record.WorkspaceServer} of this deploy is not registered any more.");
        if (await deploys.ProjectRefusalAsync(workspaceServer, record.Workspace, record.Project, person, ct) is { } unreadable) throw new Refusal(unreadable.Status, unreadable.Error);
        if (record.Outcome != AuditEvent.Ok)
            throw new Refusal(409, $"This deploy was refused ({record.Error}), so nothing of it is on {record.TargetName}. Publish the build again.");
        if (record.Product != DeployProducts.Runner || record.DefinitionName is not { Length: > 0 } package || record.Channel is not { Length: > 0 } channel || record.Version is not { } version)
            throw new Refusal(409, $"This deploy sent {record.Item} to {record.TargetName}, which is not a package on a channel of a Runner; only a Runner runs a task.");
        var runner = instances.Registry.Find(record.Target) ?? throw new Refusal(404, $"The Runner {record.TargetName} of this deploy is not registered any more.");
        var target = new DeployTarget(runner.Name, runner.Url.ToString().TrimEnd('/'), runner.InstanceId, DeployProducts.Runner);
        return new Deployed(record, package, channel, version, runner, target, workspaceServer);
    }

    private RunnerCalls CallsOf(Deployed deployed, RelayPerson person) =>
        new(promotions.LinkFor(deployed.Runner.InstanceId, person) ?? throw new Refusal(404, $"The Runner {deployed.Runner.Name} of this deploy is not registered any more."), deployed.Target);

    private static string Actor(RelayPerson person) => person.Name ?? person.Id;

    /// <summary>
    /// Starts <paramref name="task"/> with <paramref name="inputs"/>: of the version the deploy staged (a manual-only task, such as a Sync set's <c>provision</c> or a Store model's <c>deploy</c>), or with <paramref name="served"/> of the
    /// version the deploy's channel serves now (a replication's drain, a refresh). An approved <c>contract</c> goes through <see cref="ContractAsync"/>, which asks the Gateways first. With <paramref name="dryRun"/> it is a dry run of the staged
    /// version (a task that declares one); with <paramref name="statements"/> the person approved those statements, and the run goes through the Runner's <c>task run</c> as <paramref name="caller"/>, signed by the console.
    /// </summary>
    /// <param name="checkedRun">For an approved <c>apply_plan</c>: its dry run of the same plan, which says what columns the plan takes away (<see cref="ApplyPlanConsumersAsync"/>).</param>
    public async Task<DeployRunOutcome> StartAsync(string deployId, string task, IReadOnlyDictionary<string, string> inputs, bool served, RelayPerson person, CancellationToken ct, bool answer = false, bool dryRun = false,
        string? statements = null, DbDataKit.Operations.OperationCaller? caller = null, Guid? checkedRun = null)
    {
        if (served && dryRun) return DeployRunOutcome.Error(400, "A dry run is of the version the deploy staged; leave out \"served\".");
        if (dryRun && statements is not null) return DeployRunOutcome.Error(400, "A dry run changes nothing, so it has no statements to approve; leave out \"statements\".");
        if (task == ContractPlans.Task && inputs.TryGetValue("approve", out var approval) && approval.Trim().Length > 0)
            return DeployRunOutcome.Error(409, "An approved contract is run through .../contract, which asks the compatibility check which nodes read what it drops. Run contract here without \"approve\" to read its plan.");
        Deployed? deployed = null;
        var steps = new List<string>();
        try
        {
            deployed = await FindAsync(deployId, person, ct);
            var calls = CallsOf(deployed, person);
            if (statements is not null && task == ApplyPlanContract.Task && await ApplyPlanConsumersAsync(deployed, calls, checkedRun, statements, inputs, person, steps, ct) is { } refused)
                return refused;
            var run = statements is not null
                ? await StartApprovedAsync(deployed, task, inputs, served, statements, caller, person, steps.Add, ct)
                : served
                ? await calls.RunServedTaskAsync(deployed.Package, deployed.Channel, task, inputs, Actor(person), steps.Add, ct)
                : await calls.RunStagedTaskAsync(deployed.Package, deployed.Channel, deployed.Version.ToString(System.Globalization.CultureInfo.InvariantCulture), task, inputs, Actor(person), steps.Add, ct, dryRun);
            Audit(person, RunVerb, deployed, task, served, AuditEvent.Ok, new { run = (string?)run["run_id"] });
            if (answer && Guid.TryParse((string?)run["run_id"], out var started))
            {
                var answered = await WaitForAnswerAsync(deployed, calls, started, person, AnswerWait, ct);
                answered.Body["warning"] = (string?)run["warning"];
                return answered;
            }
            return new(202, new JsonObject { ["steps"] = Steps(steps), ["run"] = run, ["deploy"] = ConsoleDeploys.Describe(deployed.Record) });
        }
        catch (Exception ex) when (ex is Refusal or DeployException)
        {
            if (deployed is not null) Audit(person, RunVerb, deployed, task, served, AuditEvent.Refused, new { error = ex.Message });
            return new(StatusOf(ex), new JsonObject { ["error"] = ex.Message, ["steps"] = Steps(steps) });
        }
    }

    /// <summary>
    /// Starts <paramref name="task"/> of the deploy through the Runner's <c>task run</c> with the <paramref name="statements"/> the person approved, as <paramref name="caller"/>: the console signs them with the run, and the Runner starts
    /// a task that creates, alters or drops tables only so. The answer has the shape of the Runner's run route's.
    /// </summary>
    private async Task<JsonObject> StartApprovedAsync(Deployed deployed, string task, IReadOnlyDictionary<string, string> inputs, bool served, string statements, DbDataKit.Operations.OperationCaller? caller, RelayPerson person,
        Action<string> step, CancellationToken ct)
    {
        if (caller is null) throw new Refusal(401, "Sign in first.");
        var version = served ? null : deployed.Version.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var result = await DdlApproval.StartAsync(operations, pipeline, deployed.Runner, caller, new DdlApproval.Run(new DbDataKit.Runner.TaskRef(deployed.Package, deployed.Channel, task), version, inputs, statements), ct,
                new DdlApproval.Approved(task == ContractPlans.Task ? "deploy contract" : "deploy-run start"))
            ?? throw new Refusal(502, $"{deployed.Runner.Name} did not list its operation task run, so the run was not started.");
        if (result.Error is { } error) throw new Refusal(OperationEndpoints.HttpStatusOf(error), error.Message);
        var runId = (string?)result.Output?["run"] ?? throw new Refusal(502, $"{deployed.Runner.Name} started {task} and did not say which run.");
        step($"Started {task} of {deployed.Package} {(version is null ? "as served" : "version " + version)} on {deployed.Channel} with the statements you approved: run {runId}.");
        return new JsonObject
        {
            ["run_id"] = runId, ["task"] = task, ["package"] = deployed.Package, ["channel"] = deployed.Channel, ["version"] = version ?? "served", ["target"] = deployed.Target.Name, ["runner"] = deployed.Target.Url,
            ["instance"] = deployed.Target.InstanceId, ["on_behalf_of"] = Actor(person), ["warning"] = (string?)result.Output?["warning"],
        };
    }

    /// <summary>
    /// The check before an approved run of Build's <c>apply_plan</c> is queued. <paramref name="checkedRun"/> must be a dry run of <c>apply_plan</c> of the deploy's package and channel that read the plan whose text is
    /// <paramref name="statements"/>; it recorded the columns the plan drops, renames away or retypes, named as the lineage graph names them. Those are asked of the compatibility check with the nodes every channel of the Runner's group
    /// serves and those of each Gateway group linked with it, read as the person (<see cref="CheckReadersAsync"/>): a node that reads one holds the run with a warning naming it, until the task input <c>allow_consumers</c> confirms it
    /// (its node id, <c>&lt;name&gt;@&lt;channel&gt;</c> or its name; recorded in the audit); a server that does not answer is a line of the warning, confirmed by <c>server:&lt;name&gt;</c>. Null when the run may start; the held answer otherwise.
    /// Design: docs/publishing.md#a-build-plan-that-drops-a-column-a-gateway-serves
    /// </summary>
    private async Task<DeployRunOutcome?> ApplyPlanConsumersAsync(Deployed deployed, RunnerCalls calls, Guid? checkedRun, string statements, IReadOnlyDictionary<string, string> inputs, RelayPerson person, List<string> steps,
        CancellationToken ct)
    {
        if (checkedRun is not { } runId)
            throw new Refusal(409, $"Run a dry run of this plan first and send its run as \"checkedRun\": it says which columns the plan takes away, and the console asks which nodes read them before {ApplyPlanContract.Task} runs.");
        var read = await calls.RunOfAsync(deployed.Package, deployed.Channel, runId, ApplyPlanContract.ResultStep, ct);
        if (read is null || (string?)read["task"] != ApplyPlanContract.Task)
            throw new Refusal(409, $"{deployed.Runner.Name} has no run {runId} of {ApplyPlanContract.Task} of {deployed.Package}. Run the dry run of the plan again.");
        var report = (read["steps"] as JsonArray ?? []).Select(s => ApplyPlanContract.Read(s?["result"]?[ApplyPlanContract.Property])).LastOrDefault(r => r is not null);
        if (report is null || !report.DryRun || !string.Equals(report.PlanDigest, DbDataKit.Runner.RunnerProtocol.StatementsDigest(statements), StringComparison.Ordinal))
            throw new Refusal(409, $"The run {runId} is not a dry run that read the plan you approved. Run the dry run of this plan again, then apply it.");
        if (report.Dropped.Count == 0)
        {
            steps.Add("The plan takes no column away, so no reader was asked about one.");
            return null;
        }

        var confirmed = (inputs.GetValueOrDefault(ApplyPlanContract.AllowInput) ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var (hold, consumers) = await CheckReadersAsync(deployed, report.Dropped, LinkedGateways(deployed.Runner, person), false, confirmed, ApplyPlanContract.AllowInput, person, steps, ct);
        if (hold.Held)
        {
            Audit(person, RunVerb, deployed, ApplyPlanContract.Task, false, AuditEvent.Refused, new { held = hold.Warning });
            var answer = Held(hold);
            answer["consumers"] = consumers;
            answer["steps"] = Steps(steps);
            return new(409, answer);
        }
        Confirmed(person, deployed, ApplyPlanContract.Task, hold);
        return null;
    }

    /// <summary>
    /// The compatibility check of a step that takes <paramref name="dropped"/> away on the deploy's Runner (Design: docs/lineage.md#the-compatibility-check): the readers are the nodes every channel of the Runner's group serves (its
    /// <c>GET /api/v1/lineage</c>, <c>definitions</c>) and those of <paramref name="gateways"/>, read as the person; the nodes of the package being changed in the deploy's channel are left out, since the step replaces them. With
    /// <paramref name="entityModel"/> the tables are a Store model's, and a node that reads that model (by its node in the deploy's channel, or in production on a Gateway when the channel is a production one) is a reader of its attributes.
    /// </summary>
    private async Task<(CompatibilityHold Hold, JsonArray Consumers)> CheckReadersAsync(Deployed deployed, IReadOnlyList<ContractedColumn> dropped, IReadOnlyList<GatewayLineageSource> gateways, bool entityModel, IReadOnlyCollection<string> confirmed,
        string confirmWith, RelayPerson person, List<string> steps, CancellationToken ct)
    {
        var runner = new GatewayLineageSource(deployed.Runner.Name, deployed.Runner.Url.ToString().TrimEnd('/'), _ => Task.FromResult(promotions.LinkFor(deployed.Runner.InstanceId, person)
            ?? throw new DeployException($"{deployed.Runner.Name} is not registered any more.", 404)));
        var (definitions, unreachable) = await GatewayCalls.DefinitionsAsync([runner, .. gateways], ct);
        steps.Add($"Asked {string.Join(", ", new[] { runner }.Concat(gateways).Select(g => g.Server))} which nodes read the {dropped.Count} column(s) the step takes away.");
        var own = deployed.Runner.Group is { Length: > 0 } group ? LineageIdentity.ImplicitDeployment(group, deployed.Channel) : null;
        bool Replaced(DependencyNode node) =>
            own is not null && node.Node.Key.Project == deployed.Package && LineageIdentity.TrySuiteObject(node.Id, out var deployment, out _, out _) && deployment == own;
        var readers = definitions.SelectMany(d => d.Nodes.Select(n => (d.Server, Node: n))).ToList();
        var models = new SortedSet<string>(StringComparer.Ordinal);
        if (entityModel)
        {
            var production = DbDataKit.Dialect.ReleaseChannelNames.IsProduction(deploys.ReleaseChannels, deployed.Channel);
            foreach (var (server, node) in readers)
                foreach (var read in node.Node.EntityModelReads)
                    if (LineageIdentity.TrySuiteObject(read.Model, out var deployment, out var kind, out var name) && kind == DefinitionKindNames.EntityModel && name.StartsWith(deployed.Package + "/", StringComparison.Ordinal)
                        && (deployment == own || production && server != runner.Server && deployment.EndsWith(LineageIdentity.ChannelSeparator + DbDataKit.Dialect.ReleaseChannelNames.Production, StringComparison.Ordinal)))
                        models.Add(read.Model);
        }
        var findings = CompatibilityCheck.Check([.. dropped.Select(c => c.AsChange())], readers.Select(r => r.Node), models, Replaced);
        var step = dropped.Count == 1 ? $"Taking away the column of the step ({dropped[0].Description})" : $"Taking away the {dropped.Count} columns of the step ({string.Join("; ", dropped.Select(c => c.Description))})";
        var hold = CompatibilityCheck.Hold(step, findings, unreachable, confirmed, confirmWith);
        // one entry for each confirmation the step waits for, with the server that serves the reader, as the screens offer it
        var serverOf = readers.GroupBy(r => r.Node.Id, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Select(r => r.Server).Distinct(StringComparer.Ordinal).ToList(), StringComparer.Ordinal);
        var consumers = new JsonArray();
        foreach (var reader in hold.Findings.GroupBy(f => f.Reader, StringComparer.Ordinal))
        {
            var f = reader.First();
            consumers.Add(new JsonObject
            {
                ["allow"] = f.Reader, ["change"] = string.Join("; ", reader.Select(x => x.Text)), ["gateways"] = new JsonArray([.. (serverOf.GetValueOrDefault(f.Reader) ?? []).Select(g => (JsonNode?)g)]),
                ["name"] = f.Name, ["kind"] = f.Kind, ["channel"] = f.Channel, ["project"] = f.Project,
            });
        }
        foreach (var (server, why) in hold.NotChecked)
            consumers.Add(new JsonObject { ["allow"] = CompatibilityCheck.ServerConfirmation(server), ["change"] = why, ["gateways"] = new JsonArray(server) });
        return (hold, consumers);
    }

    /// <summary>
    /// The answer of a step the compatibility check holds: 409, code <c>compatibility</c>, the warning, the <c>findings</c>, the servers <c>not_checked</c> and the confirmation each needs (<c>confirm</c>); the caller adds <c>consumers</c>,
    /// one entry for each confirmation with the reader and the server that serves it.
    /// </summary>
    private static JsonObject Held(CompatibilityHold hold) => new()
    {
        ["error"] = hold.Warning, ["message"] = hold.Warning, ["code"] = ConsoleCompatibility.Code, ["findings"] = CompatibilityJson.Write(hold.Findings),
        ["not_checked"] = new JsonArray([.. hold.NotChecked.Select(n => (JsonNode?)new JsonObject { ["server"] = n.Server, ["why"] = n.Why })]),
        ["confirm"] = new JsonArray([.. hold.Confirm.Select(c => (JsonNode?)c)]),
    };

    // each confirmation the person gave that let the step go ahead, with what it confirmed
    private void Confirmed(RelayPerson person, Deployed deployed, string task, CompatibilityHold hold)
    {
        foreach (var used in hold.ConfirmationsUsed) Audit(person, AllowConsumerVerb, deployed, task, false, AuditEvent.Ok, new { allowed = used });
    }

    /// <summary>The Gateway groups linked with <paramref name="runner"/>'s group, each read through a link as the person (one registered instance of each group).</summary>
    private IReadOnlyList<GatewayLineageSource> LinkedGateways(RegisteredInstance runner, RelayPerson person) =>
        [.. links.Read().Links.Where(l => runner.Group is { Length: > 0 } group && l.RunnerGroup == group && l.Gateway is not null).Select(l => l.Gateway!).DistinctBy(g => g.InstanceId)
            .Select(g => new GatewayLineageSource(g.Name, g.Url.ToString().TrimEnd('/'), _ => Task.FromResult(promotions.LinkFor(g.InstanceId, person)
                ?? throw new DeployException($"{g.Name} is not registered any more.", 404))))];

    /// <summary>How long a run started for its answer is waited for before the call answers that it is still going.</summary>
    public static readonly TimeSpan AnswerWait = TimeSpan.FromSeconds(10);

    /// <summary>
    /// The answer of the run <paramref name="runId"/> the person started on the deploy's Runner (the rows of a preview, a strategy's candidates), taken once from the Runner's memory and passed on, never kept by the console: not in its
    /// audit, its log or the deploy's record (Design: docs/authoring-metadata.md#rows-and-trials-are-answered-never-kept).
    /// </summary>
    public async Task<DeployRunOutcome> AnswerAsync(string deployId, Guid runId, RelayPerson person, CancellationToken ct, TimeSpan? wait = null)
    {
        try
        {
            var deployed = await FindAsync(deployId, person, ct);
            return await WaitForAnswerAsync(deployed, CallsOf(deployed, person), runId, person, wait ?? TimeSpan.Zero, ct);
        }
        catch (Exception ex) when (ex is Refusal or DeployException) { return DeployRunOutcome.Error(StatusOf(ex), ex.Message); }
    }

    /// <summary>
    /// Asks the Runner for the run's answer until it is there or <paramref name="wait"/> is over: 200 <c>done</c> with <c>answer</c>; 202 <c>running</c>; 422 <c>failed</c> with <c>error</c> (the run failed, or its answer is an
    /// error, which says why in words only the person sees); 410 <c>gone</c> (taken already, or not taken in time).
    /// </summary>
    private async Task<DeployRunOutcome> WaitForAnswerAsync(Deployed deployed, RunnerCalls calls, Guid runId, RelayPerson person, TimeSpan wait, CancellationToken ct)
    {
        var until = DateTimeOffset.UtcNow + wait;
        while (true)
        {
            var (status, body) = await calls.AnswerOfAsync(runId, Actor(person), ct);
            var state = (string?)body["state"];
            if (state != "running" || DateTimeOffset.UtcNow >= until)
            {
                var given = body["answer"]?.DeepClone();
                var error = given is JsonObject failed && failed["error"] is JsonValue reason ? (string?)reason : (string?)body["error"];
                var failedAnswer = given is JsonObject o && o["error"] is JsonValue;
                var outcome = new JsonObject
                {
                    ["state"] = failedAnswer ? "failed" : state, ["run_id"] = runId.ToString("D"), ["runner"] = deployed.Runner.InstanceId, ["runner_name"] = deployed.Runner.Name, ["channel"] = deployed.Channel,
                    ["production"] = DbDataKit.Dialect.ReleaseChannelNames.IsProduction(deploys.ReleaseChannels, deployed.Channel), ["link"] = $"/servers/{Uri.EscapeDataString(deployed.Runner.InstanceId)}/runs?run={runId:D}",
                };
                if (state == "done" && !failedAnswer) outcome["answer"] = given;
                else if (error is not null) outcome["error"] = error;
                return new(failedAnswer ? 422 : status, outcome);
            }

            await Task.Delay(TimeSpan.FromMilliseconds(400), ct);
        }
    }

    /// <summary>
    /// The run <paramref name="runId"/> on the deploy's Runner, with the steps named <paramref name="step"/> its task recorded while it ran, and with <paramref name="log"/> the lines it wrote to its log (<c>log</c>, at most 200);
    /// 404 when the Runner has no such run.
    /// </summary>
    public async Task<DeployRunOutcome> RunAsync(string deployId, Guid runId, string? step, RelayPerson person, CancellationToken ct, bool log = false)
    {
        try
        {
            var deployed = await FindAsync(deployId, person, ct);
            var calls = CallsOf(deployed, person);
            if (await calls.RunOfAsync(deployed.Package, deployed.Channel, runId, string.IsNullOrWhiteSpace(step) ? null : step, ct) is not { } found)
                return DeployRunOutcome.Error(404, $"{deployed.Runner.Name} has no run {runId}.");
            var body = new JsonObject { ["run"] = found, ["package"] = deployed.Package, ["channel"] = deployed.Channel };
            if (log) body["log"] = LogLines(await calls.LogOfAsync(runId, ct: ct));
            return new(200, body);
        }
        catch (Exception ex) when (ex is Refusal or DeployException) { return DeployRunOutcome.Error(StatusOf(ex), ex.Message); }
    }

    /// <summary>
    /// The newest run of <paramref name="task"/> in the deploy's channel (of any version: a preflight before activation, or a Re-check of the version served later), with the steps named <paramref name="step"/> it recorded; <c>run</c> is
    /// null when the task never ran there. What a screen shows as the newest check of a channel.
    /// </summary>
    public async Task<DeployRunOutcome> NewestAsync(string deployId, string task, string? step, RelayPerson person, CancellationToken ct, bool log = false)
    {
        try
        {
            var deployed = await FindAsync(deployId, person, ct);
            var calls = CallsOf(deployed, person);
            var found = await calls.NewestRunAsync(deployed.Package, deployed.Channel, task, string.IsNullOrWhiteSpace(step) ? null : step, ct);
            var body = new JsonObject
            {
                ["package"] = deployed.Package, ["channel"] = deployed.Channel, ["task"] = task, ["runner"] = deployed.Runner.InstanceId, ["runner_name"] = deployed.Runner.Name,
                ["link"] = found is null ? null : $"/servers/{Uri.EscapeDataString(deployed.Runner.InstanceId)}/runs?run={found["id"]?.ToJsonString().Trim('"')}",
                ["run"] = found,
            };
            if (log && found is not null && Guid.TryParse(found["id"]?.ToJsonString().Trim('"'), out var newest)) body["log"] = LogLines(await calls.LogOfAsync(newest, ct: ct));
            return new(200, body);
        }
        catch (Exception ex) when (ex is Refusal or DeployException) { return DeployRunOutcome.Error(StatusOf(ex), ex.Message); }
    }

    /// <summary>
    /// What a run of <paramref name="task"/> in the deploy's channel would warn of because a read slot the channel leaves unbound reads production's connection; the Runner's words, null when it reads none. Of the version the
    /// deploy staged, or with <paramref name="served"/> of the version the channel serves now, as <see cref="StartAsync"/> runs it.
    /// </summary>
    public async Task<DeployRunOutcome> ProductionReadWarningAsync(string deployId, string task, bool served, RelayPerson person, CancellationToken ct)
    {
        try
        {
            var deployed = await FindAsync(deployId, person, ct);
            var version = served ? null : deployed.Version.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var warning = await CallsOf(deployed, person).ProductionReadWarningAsync(deployed.Package, deployed.Channel, task, version, ct);
            return new(200, new JsonObject { ["warning"] = warning });
        }
        catch (Exception ex) when (ex is Refusal or DeployException)
        {
            // recovery: the refusal's own words are the answer of the call
            return DeployRunOutcome.Error(StatusOf(ex), ex.Message);
        }
    }

    /// <summary>The Runner's test of the login the deploy's channel binds to <paramref name="slot"/> (<paramref name="role"/>: default, read or write), tried on the Runner; no value comes back.</summary>
    public async Task<DeployRunOutcome> TestBindingAsync(string deployId, string slot, string role, RelayPerson person, CancellationToken ct)
    {
        Deployed? deployed = null;
        try
        {
            deployed = await FindAsync(deployId, person, ct);
            var answer = await CallsOf(deployed, person).TestBindingAsync(deployed.Package, deployed.Channel, slot, role, ct);
            Audit(person, BindingTestVerb, deployed, slot, false, (bool)answer["ok"]! ? AuditEvent.Ok : AuditEvent.Failed, new { step = (string?)answer["step"] });
            return new(200, new JsonObject { ["test"] = answer });
        }
        catch (Exception ex) when (ex is Refusal or DeployException)
        {
            if (deployed is not null) Audit(person, BindingTestVerb, deployed, slot, false, AuditEvent.Refused, new { error = ex.Message });
            return DeployRunOutcome.Error(StatusOf(ex), ex.Message);
        }
    }

    /// <summary>
    /// Activates the version a deploy staged in production for its preflight (<see cref="ConsoleDeployPreflight"/>), once the preflight has ended: with no error, or with <paramref name="confirm"/> when it found errors. The Runner keeps the
    /// confirmation in its record of the activation. A deploy that waited for no preflight, or whose version is active already, is refused in words.
    /// </summary>
    public async Task<DeployRunOutcome> ActivateAsync(string deployId, bool confirm, RelayPerson person, CancellationToken ct)
    {
        Deployed? deployed = null;
        try
        {
            deployed = await FindAsync(deployId, person, ct);
            JsonObject answer;
            try { answer = JsonNode.Parse(deployed.Record.Answer ?? "{}") as JsonObject ?? []; }
            catch (JsonException) { answer = []; }
            if (answer["preflight"] is not JsonObject before || (bool?)before["declared"] != true)
                throw new Refusal(409, $"This deploy did not stage version {deployed.Version} of {deployed.Package} for a preflight, so the console has nothing of it to activate. A version is activated by the deploy, or on the Runner's Packages screen.");
            if ((string?)before["activation"] is "activated" or "already-served")
                throw new Refusal(409, $"Version {deployed.Version} of {deployed.Package} was activated in {deployed.Channel} already.");
            var calls = CallsOf(deployed, person);
            JsonObject report;
            if ((string?)before["run"] is { } runText && Guid.TryParse(runText, out var run))
                report = ConsoleDeployPreflight.Report(run, await calls.RunOfAsync(deployed.Package, deployed.Channel, run, DbDataKit.Runner.Preflight.StepName, ct), deployed.Runner.InstanceId);
            else
                // the preflight could not be started: nothing is known of what it would find, which only a confirmation lets past
                report = new JsonObject
                {
                    ["run"] = null, ["state"] = "finished", ["errors"] = 1, ["warnings"] = 0,
                    ["findings"] = new JsonArray(new JsonObject { ["severity"] = DbDataKit.Runner.Preflight.Error, ["message"] = $"No preflight ran: {(string?)before["error"]}", ["about"] = null }),
                };
            report["declared"] = true;
            var activation = await ConsoleDeployPreflight.ActivateAsync(calls, deployed.Package, deployed.Channel, deployed.Version, report, confirm, person, ct);
            deploys.Settle(deployed.Record, answer, report, activation, confirm, person, deployed.Runner);
            var body = new JsonObject { ["activation"] = activation.State, ["message"] = activation.Message, ["active"] = activation.Active, ["preflight"] = report.DeepClone(), ["deploy"] = ConsoleDeploys.Describe(deploys.Store.Get(deployed.Record.Id)!) };
            if (activation.Status >= 400) body["error"] = activation.Message;
            return new(activation.Status, body);
        }
        catch (Exception ex) when (ex is Refusal or DeployException)
        {
            if (deployed is not null) Audit(person, ConsoleDeployPreflight.ActivateVerb, deployed, DbDataKit.Runner.Preflight.TaskName, false, AuditEvent.Refused, new { error = ex.Message });
            return DeployRunOutcome.Error(StatusOf(ex), ex.Message);
        }
    }

    /// <summary>
    /// Runs the contract plan of a Store model a person read and approved: <paramref name="planRun"/> is the run of <c>contract</c> without an approval whose report has the hash <paramref name="approve"/>. The columns that report drops are
    /// asked of the compatibility check with the nodes of the Runner's group and of every Gateway the console manages, read as the person (<see cref="CheckReadersAsync"/>): a node that reads one holds the step with a warning, until
    /// <paramref name="allowed"/> confirms it (its node id, <c>&lt;name&gt;@&lt;channel&gt;</c> or its name, recorded in the audit); a server that does not answer is a line of the warning, confirmed by <c>server:&lt;name&gt;</c>. Then
    /// <c>contract</c> runs with that hash on the version the deploy staged, which runs exactly that plan or nothing.
    /// </summary>
    public async Task<DeployRunOutcome> ContractAsync(string deployId, Guid planRun, string approve, IReadOnlyCollection<string> allowed, RelayPerson person, CancellationToken ct, string? statements = null,
        DbDataKit.Operations.OperationCaller? caller = null)
    {
        Deployed? deployed = null;
        var steps = new List<string>();
        try
        {
            deployed = await FindAsync(deployId, person, ct);
            var calls = CallsOf(deployed, person);
            if (await calls.RunOfAsync(deployed.Package, deployed.Channel, planRun, ContractPlans.ReportStep, ct) is not { } read || (string?)read["task"] != ContractPlans.Task)
                throw new Refusal(409, $"{deployed.Runner.Name} has no run {planRun} of contract of {deployed.Package}. Read the plan again.");
            var reading = ContractPlans.Read(read, planRun, approve);
            if (reading.Plan is not { } plan)
            {
                var refused = new JsonObject { ["error"] = reading.Refusal };
                if (reading.Blocked) refused["hash"] = approve;
                Audit(person, ContractVerb, deployed, ContractPlans.Task, false, AuditEvent.Refused, new { error = reading.Refusal });
                return new(409, refused);
            }

            // the statements the person approved are the plan's, as the run that read it reported them; the task runs exactly those or nothing
            if (statements is null || !string.Equals(statements, plan.Statements, StringComparison.Ordinal))
                throw new Refusal(409, $"The statements sent are not the ones the run {planRun} read for the plan {approve[..Math.Min(12, approve.Length)]}. Read the plan again and approve its statements.");

            var checkedGateways = 0;
            if (plan.Dropped.Count > 0)
            {
                var gateways = await GatewaysAsync(person, ct);
                checkedGateways = gateways.Count;
                var (hold, consumers) = await CheckReadersAsync(deployed, plan.Dropped, gateways, true, allowed, ContractPlans.AllowField, person, steps, ct);
                if (hold.Held)
                {
                    Audit(person, ContractVerb, deployed, ContractPlans.Task, false, AuditEvent.Refused, new { held = hold.Warning });
                    var answer = Held(hold);
                    answer["consumers"] = consumers;
                    answer["hash"] = approve;
                    answer["steps"] = Steps(steps);
                    return new(409, answer);
                }
                Confirmed(person, deployed, ContractPlans.Task, hold);
            }

            var run = await StartApprovedAsync(deployed, ContractPlans.Task, ContractPlans.Inputs(plan, approve), false, statements, caller, person, steps.Add, ct);
            Audit(person, ContractVerb, deployed, ContractPlans.Task, false, AuditEvent.Ok, new { run = (string?)run["run_id"], approve = approve[..Math.Min(12, approve.Length)] });
            return new(202, new JsonObject { ["steps"] = Steps(steps), ["run"] = run, ["checked"] = plan.Dropped.Count, ["gateways"] = checkedGateways });
        }
        catch (Exception ex) when (ex is Refusal or DeployException)
        {
            if (deployed is not null) Audit(person, ContractVerb, deployed, ContractPlans.Task, false, AuditEvent.Refused, new { error = ex.Message });
            return new(StatusOf(ex), new JsonObject { ["error"] = ex.Message, ["steps"] = Steps(steps) });
        }
    }

    /// <summary>
    /// The Gateways the console manages, each read through a link as the person. A registered server whose product the console does not know (it has not answered since the console started) is listed too: it may be a Gateway, and a
    /// contract that cannot ask it is held with its name, which <c>server:&lt;name&gt;</c> confirms.
    /// </summary>
    private async Task<IReadOnlyList<GatewayLineageSource>> GatewaysAsync(RelayPerson person, CancellationToken ct)
    {
        var sources = new List<GatewayLineageSource>();
        foreach (var instance in instances.Registry.All())
        {
            var product = await relay.ProductOfAsync(instance, ct);
            if (product == ServerProducts.Gateway)
                sources.Add(new GatewayLineageSource(instance.Name, instance.Url.ToString().TrimEnd('/'), _ => Task.FromResult(promotions.LinkFor(instance.InstanceId, person)
                    ?? throw new DeployException($"{instance.Name} is not registered any more.", 404))));
            else if (product is null)
                sources.Add(new GatewayLineageSource(instance.Name, instance.Url.ToString().TrimEnd('/'), _ => throw new DeployException($"{instance.Name} is not answering, so the console does not know whether it is a Gateway.", 502)));
        }
        return sources;
    }

    private static int StatusOf(Exception ex) => (ex is Refusal r ? r.Status : ((DeployException)ex).Status) is var code and >= 400 and < 600 ? code : 502;

    private static JsonArray Steps(List<string> steps) => new([.. steps.Select(s => (JsonNode?)s)]);

    private static JsonArray LogLines(IReadOnlyList<DbDataKit.Runner.Client.ClientLogLine>? lines) =>
        new([.. (lines ?? []).Select(l => (JsonNode?)new JsonObject { ["id"] = l.Id, ["at"] = l.At, ["level"] = l.Level, ["message"] = l.Message })]);

    private void Audit(RelayPerson person, string verb, Deployed deployed, string what, bool served, string outcome, object detail) =>
        audit.Record(new AuditEvent("user", person.Id, verb, outcome, TargetKind: "server", TargetId: deployed.Runner.InstanceId,
            Detail: JsonSerializer.Serialize(new { deploy = deployed.Record.Id, what = deployed.What(what, served ? "as served" : "v" + deployed.Version), result = detail })));
}
