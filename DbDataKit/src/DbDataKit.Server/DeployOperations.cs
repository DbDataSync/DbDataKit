using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using DbDataKit.Cli;
using DbDataKit.Deploy;
using DbDataKit.Operations;
using DbDataKit.Runner.Api;
using DbDataKit.State;

namespace DbDataKit.Server;

/// <summary>The input of <c>deploy list</c>.</summary>
public sealed record DeployListInput(
    [property: Description("The Workspace server the builds were made on: its id or name.")] string WorkspaceServer,
    [property: Description("Only the deploys of builds of projects of this workspace.")] string? Workspace = null,
    [property: Description("Only the deploys of builds of this project (of the workspace).")] string? Project = null,
    [property: Description("Only the deploys of builds made in this draft of the workspace.")] string? Draft = null,
    [property: Description("Only the deploys of this build.")] string? Build = null);

/// <summary>The input of <c>deploy create</c>.</summary>
public sealed record DeployCreateInput(
    [property: Description("The Workspace server the build was made on: its id or name.")] string WorkspaceServer,
    [property: Description("The workspace of the build's project.")] string Workspace,
    [property: Description("The build's project, by its name in the workspace.")] string Project,
    [property: Description("The draft the build was made in.")] string Draft,
    [property: Description("The build's id, as build show on the Workspace gives it.")] string Build,
    [property: Description("The Runner the build goes to: its id or name.")] string Target,
    [property: Description("The Runner's channel the package goes to, such as dev or prod.")] string? Channel = null,
    [property: Description("Serve the version at once; otherwise it is staged. In a production channel, a package that declares a preflight is staged, checked by its preflight, then served.")] bool Serve = false,
    [property: Description("The latest version you read; the deploy is refused when another was published since. Leave out for the first.")] int? ExpectedVersion = null,
    [property: Description("The package's slots bound to the Runner's connections in the channel, slot to connection.")] IReadOnlyDictionary<string, string>? Bind = null,
    [property: Description("For a Store project's build: the model whose package goes; needed when the build has more than one.")] string? Model = null,
    [property: Description("A note kept with the version, before the build it came from.")] string? Note = null,
    [property: Description("Activate the version although its preflight found errors; the confirmation is kept in the Runner's record of the activation.")] bool ConfirmPreflight = false,
    [property: Description("Go ahead although the move removes or retypes a column another definition reads (the compatibility warning, 409 code compatibility); the console and the Runner keep the confirmation in their audit and the note of the move.")] bool ConfirmCompatibility = false);

/// <summary>The input of <c>deploy handover</c>.</summary>
public sealed record DeployHandoverInput(
    [property: Description("The Gateway: its id or name.")] string Gateway,
    [property: Description("The clients whose definitions the console takes over; the Workspace servers' publisher keys the Gateway lists when left out.")] IReadOnlyList<string>? Clients = null);

/// <summary>The input of an operation on what one deploy put on a Runner.</summary>
public sealed record DeployIdInput([property: Description("The deploy's id, as deploy list gives it.")] string Deploy);

/// <summary>The input of <c>deploy-run start</c>.</summary>
public sealed record DeployRunStartInput(
    [property: Description("The deploy's id, as deploy list gives it.")] string Deploy,
    [property: Description("The task: a manual-only task of the version the deploy staged, or any task with served.")] string Task,
    [property: Description("The task's inputs by name, as text.")] IReadOnlyDictionary<string, string>? Inputs = null,
    [property: Description("Run the version the deploy's channel serves now, not the version the deploy staged.")] bool Served = false,
    [property: Description("Wait up to 10 seconds for the run's answer (the rows of a preview, a strategy's candidates), passed on and kept nowhere.")] bool Answer = false,
    [property: Description("A dry run of the staged version: it reads and changes nothing it keeps. Only a task that declares one takes it.")] bool DryRun = false,
    [property: Description("For a task that creates, alters or drops tables: the exact statements the person read and approved, which the console signs with the run.")] string? Statements = null,
    [property: Description("For Build's apply_plan with statements: the dry run of the same plan, whose columns the console asks the linked Gateways about before the run starts.")] string? CheckedRun = null);

/// <summary>The input of <c>deploy-run show</c>.</summary>
public sealed record DeployRunShowInput(
    [property: Description("The deploy's id, as deploy list gives it.")] string Deploy,
    [property: Description("The run's id, as deploy-run start gives it.")] string Run,
    [property: Description("The name of the steps of the run's task to give with their results, such as preflight-findings.")] string? Step = null);

/// <summary>The input of <c>deploy-run newest</c>.</summary>
public sealed record DeployRunNewestInput(
    [property: Description("The deploy's id, as deploy list gives it.")] string Deploy,
    [property: Description("The task whose newest run in the deploy's channel to read.")] string Task,
    [property: Description("The name of the steps of the task to give with their results.")] string? Step = null);

/// <summary>The input of <c>deploy-run answer</c>.</summary>
public sealed record DeployRunAnswerInput(
    [property: Description("The deploy's id, as deploy list gives it.")] string Deploy,
    [property: Description("The run's id, as deploy-run start gives it.")] string Run);

/// <summary>The input of <c>deploy-run warning</c>.</summary>
public sealed record DeployRunWarningInput(
    [property: Description("The deploy's id, as deploy list gives it.")] string Deploy,
    [property: Description("The task a run of which would be warned of.")] string Task,
    [property: Description("Of the version the deploy's channel serves now, not the version the deploy staged.")] bool Served = false);

/// <summary>The input of <c>deploy binding-test</c>.</summary>
public sealed record DeployBindingTestInput(
    [property: Description("The deploy's id, as deploy list gives it.")] string Deploy,
    [property: Description("The slot of the deployed package whose binding to try.")] string Slot,
    [property: Description("The role of the slot's login: default, read or write; default when left out.")] string? Role = null);

/// <summary>The input of <c>deploy activate</c>.</summary>
public sealed record DeployActivateInput(
    [property: Description("The deploy's id, as deploy list gives it.")] string Deploy,
    [property: Description("Activate although the preflight found errors; the confirmation is kept in the Runner's record of the activation.")] bool Confirm = false,
    [property: Description("Go ahead although the move removes or retypes a column another definition reads (the compatibility warning, 409 code compatibility); the console and the Runner keep the confirmation in their audit and the note of the move.")] bool ConfirmCompatibility = false);

/// <summary>The input of <c>deploy contract</c>.</summary>
public sealed record DeployContractInput(
    [property: Description("The deploy's id, as deploy list gives it.")] string Deploy,
    [property: Description("The run of contract (without an approval) that read the plan.")] string PlanRun,
    [property: Description("The hash of the plan that run reported, which you approve.")] string Approve,
    [property: Description("The plan's statements as that run reported them: what the person read and approves.")] string? Statements = null,
    [property: Description("The readers confirmed to lose what the plan drops: a node id, <name>@<channel> or a name, or server:<name> for a server that does not answer.")] IReadOnlyList<string>? AllowConsumer = null);

/// <summary>A finding of the kind's validators, as the build record keeps it.</summary>
public sealed record DeployBuildFinding(string Severity, string? Code, string Message, string? File, int? Line);

/// <summary>Whether a build passed its kind's validators, with each finding.</summary>
public sealed record DeployBuildChecks(bool Passed, IReadOnlyList<DeployBuildFinding> Findings);

/// <summary>The record of the build a deployed version comes from (<c>build-record/1</c>), as it was signed with the version.</summary>
public sealed record DeployBuildRecord(string Schema, string Server, string Workspace, string Draft, string Project, string Kind, string Build, string? Commit, bool UncommittedChanges, string Item, string? ManifestSha256, DeployBuildChecks Checks);

/// <summary>A finding of a preflight: error or warning, its words and what it is about.</summary>
public sealed record DeployPreflightFinding(string Severity, string Message, string? About);

/// <summary>
/// The preflight a deploy to a production channel waited for: whether the package declares one, its run and the run's link on the Runner's Runs screen, whether it has ended, its findings with their counts, what became of the
/// activation (activated, refused, waiting, already-served, refused-by-runner, not started) and who confirmed errors, when someone did.
/// </summary>
public sealed record DeployPreflight(bool Declared, string? Run, string? Link, string? State, string? Outcome, int Errors, int Warnings, IReadOnlyList<DeployPreflightFinding> Findings, string? Activation, string? ConfirmedBy,
    string? ConfirmedAt, string? Error);

/// <summary>A preview the console retired when its draft was merged or abandoned: by whom, when, and the Store models whose draft layer went.</summary>
public sealed record DeployPreviewRetired(string? By, string? At, IReadOnlyList<string> DraftModels);

/// <summary>The preview of an instance an app's deploy made: the preview instance, the instance it previews, its address and path on the Gateway's apps host, and what became of it once its draft ended.</summary>
public sealed record DeployPreview(string? Instance, string? Previews, string? Address, string? Path, DeployPreviewRetired? Retired, string? RetireError);

/// <summary>
/// A deploy the console keeps: the build it came from (Workspace server, workspace, project, draft, build, item and kind), where it went (target, product, route), what the target holds now (name, channel, version, mode, signature),
/// the build record signed with it, who deployed it and when, whether it was taken (<c>ok</c>) or refused (with the target's words), the tasks a Runner package has, and its preflight or preview.
/// </summary>
public sealed record DeployView(IReadOnlyList<string> Tasks, string Id, string WorkspaceServer, string Workspace, string Project, string Draft, string Build, string Item, string Kind, string Target, string TargetName, string Product,
    string Route, string? Name, string? Channel, int? Version, string? Mode, string? Signature, DeployBuildRecord? BuildRecord, string DeployedBy, string DeployedAt, string Outcome, string? Error, DeployPreflight? Preflight,
    DeployPreview? Preview);

/// <summary>The deploys of a Workspace server's builds, newest first.</summary>
public sealed record DeployList(IReadOnlyList<DeployView> Deploys);

/// <summary>A Build project's operations package, deployed with its refresh package to the same channel as a deploy of its own; a refusal (<see cref="Error"/>) does not undo the refresh package.</summary>
public sealed record DeployedOperations(RunnerPackagePublished? Published, IReadOnlyList<string> Tasks, int Fetched, string? Error, DeployView Deploy);

/// <summary>
/// What the Runner answered a deploy with (<see cref="Published"/>, the Runner's own answer to <c>package publish</c>), the package's tasks, how many files the Runner skipped because it held them, the Runner's name and address,
/// how many files the console read from the Workspace server, the preflight it waited for, and the Build project's operations package.
/// </summary>
public sealed record DeployedPackage(RunnerPackagePublished Published, IReadOnlyList<string> Tasks, int Skipped, string Target, string Runner, int Fetched, DeployPreflight? Preflight, DeployedOperations? Operations);

/// <summary>A deploy done: the steps in words, what the Runner holds now and the record the console keeps.</summary>
public sealed record DeployCreated(IReadOnlyList<string> Steps, DeployedPackage Deployed, DeployView Deploy);

/// <summary>A definition whose owner changed on the Gateway.</summary>
public sealed record DeployHandedDefinition(string Kind, string Name);

/// <summary>What one client owned that the console owns now; <see cref="Unchanged"/> when it owned it already.</summary>
public sealed record DeployHandedClient(string From, string To, bool Unchanged, IReadOnlyList<DeployHandedDefinition> Definitions);

/// <summary>The hand-over on one Gateway: the Gateway, the console's client id and each client handed over.</summary>
public sealed record DeployHanded(string Gateway, string To, IReadOnlyList<DeployHandedClient> Handovers);

/// <summary>A hand-over done: the steps in words and what changed owner.</summary>
public sealed record DeployHandedOver(IReadOnlyList<string> Steps, DeployHanded Handed);

/// <summary>Where a run started: the task, the package, its channel, the version (a number, or served), the Runner's name, address and id, and the person it runs for.</summary>
public sealed record DeployRunPlace(string Task, string Package, string Channel, string Version, string Target, string Runner, string? Instance, string OnBehalfOf);

/// <summary>
/// Where the answer of a run stands: <c>done</c> with the answer as JSON text, <c>running</c>, <c>failed</c> with the reason, or <c>gone</c> (taken already, or not taken in time). The answer is passed on and kept nowhere.
/// </summary>
public sealed record DeployRunAnswered(string State, string RunId, string Runner, string RunnerName, string Channel, bool Production, string Link, string? Answer, string? Error);

/// <summary>A run started on what a deploy put on a Runner: the steps in words, the Runner's own answer to <c>task run</c>, where it runs, the deploy, and with <c>answer</c> where its answer stands.</summary>
public sealed record DeployRunStarted(IReadOnlyList<string> Steps, RunnerTaskStarted Run, DeployRunPlace Place, DeployView? Deploy, DeployRunAnswered? Answered);

/// <summary>A step of a run's task, recorded while the run ran: its key, when it started and completed, and its result as JSON text.</summary>
public sealed record DeployRunStep(string Key, DateTimeOffset Started, DateTimeOffset? Completed, string? Result);

/// <summary>A run on the deploy's Runner, as the Runner's <c>run show</c> gives it, with the steps of the name asked for.</summary>
public sealed record DeployRunShown(RunnerRunShown Run, IReadOnlyList<DeployRunStep> Steps);

/// <summary>The newest run of a task in the deploy's channel, of any version, with its link on the Runner's Runs screen; null when the task never ran there.</summary>
public sealed record DeployRunNewest(string Package, string Channel, string Task, string Runner, string RunnerName, string? Link, DeployRunShown? Run);

/// <summary>What a run would warn of because a read slot the channel leaves unbound reads production's connection, in the Runner's words; null when it reads none.</summary>
public sealed record DeployRunWarning(string? Warning);

/// <summary>The Runner's test of a slot's binding: how far the bound login got (binding, connection, login, connect) and where it was tried. No value comes back.</summary>
public sealed record DeployBindingTest(string Slot, bool Ok, string Step, string Message, bool Connected, string Package, string Channel, string Target, string? Instance);

/// <summary>A binding tested.</summary>
public sealed record DeployBindingTested(DeployBindingTest Test);

/// <summary>What became of an activation after a preflight: its word, the words, the version active now, the preflight it was checked against and the deploy's record.</summary>
public sealed record DeployActivated(string Activation, string Message, int? Active, DeployPreflight Preflight, DeployView Deploy);

/// <summary>A Store model's approved contract started: the steps, the run (the Runner's own answer to <c>task run</c>), where it runs, how many dropped columns were checked and how many Gateways were asked.</summary>
public sealed record DeployContracted(IReadOnlyList<string> Steps, RunnerTaskStarted Run, DeployRunPlace Place, int Checked, int Gateways);

/// <summary>
/// The console's deploys of builds to Runners as operations: list them, deploy a build, take over on a Gateway what the Workspace servers' publisher keys published there, and act on what a deploy put on a Runner (start a run and read
/// it, its answer and the newest run of a task, the warning of a run that reads production, the test of a slot's binding, the activation after a preflight, and a Store model's approved contract). The Builds, Runs, Deploy and
/// Provisioning tabs of a Workspace project (<see cref="DeploysController"/>) and an agent call them through the pipeline as the signed-in person.
/// <para>
/// Each needs only <c>viewer</c> on the console: the console asks the Workspace server whether the person may read the project, and the Runner or the Gateway decides what the person may do there and records it, as for the
/// screens before. A refusal carries what the screen shows beside the sentence in <see cref="OperationFailedException.Details"/>: the <c>steps</c> made before it, the <c>deploy</c> the console kept of a refused deploy, and
/// <c>adopt</c> when a target asks for an adoption. A deploy to a Gateway and a preview of an app are not these operations: the screen sends them to the route, which runs them as before.
/// </para>
/// Design: docs/agent-tools.md#the-consoles-deploys
/// </summary>
public sealed class DeployOperations(ConsoleDeploys deploys, ConsoleDeployRuns runs, IUserAccounts users)
{
    private static IReadOnlyList<OperationNeed> Viewer => [Need.OnServer(OperationRoles.Viewer)];

    public Operation<DeployListInput, DeployList> List => new("deploy", "list", "Lists the deploys of the builds of a Workspace server, newest first: what went where, by whom, and what the target answered", EffectClass.OfflineOnly,
        (_, input, _) => Task.FromResult(new DeployList([.. deploys.List(input.WorkspaceServer, input.Workspace, input.Project, input.Draft, input.Build).Select(d => View(ConsoleDeploys.Describe(d)))])))
    {
        Needs = Viewer, TargetInput = ["workspace_server"],
        Text = list => list.Deploys.Count == 0 ? "No deploy." : string.Join('\n', list.Deploys.Select(d => $"{d.Id}  {d.Build}  {d.TargetName}  {d.Outcome}{(d.Name is null ? "" : $"  {d.Name}")}{(d.Channel is null ? "" : $"/{d.Channel}")}{(d.Version is { } v ? $" v{v}" : "")}")),
    };

    public Operation<DeployCreateInput, DeployCreated> Create => new("deploy", "create",
        "Deploys a build of a Workspace project to a Runner as you, signed over its build record: staged, or served at once; in a production channel a package that declares a preflight is checked first", EffectClass.RepoFilesOnly,
        async (caller, input, ct) => await CreateAsync(caller, input, ct))
    {
        Needs = Viewer, TargetInput = ["target"],
        Text = done => string.Join('\n', [.. done.Steps, $"Deploy {done.Deploy.Id}: {done.Deployed.Published.Package} version {done.Deployed.Published.Version} on {done.Deployed.Published.Channel} ({done.Deployed.Published.Mode})."]),
    };

    public Operation<DeployHandoverInput, DeployHandedOver> Handover => new("deploy", "handover",
        "Makes the console the owner, on a Gateway, of what the Workspace servers' publisher keys published there, as you (an administrator of that Gateway)", EffectClass.RepoFilesOnly,
        async (caller, input, ct) =>
        {
            var done = await deploys.HandOverAsync(input.Gateway.Trim(), input.Clients, Person(caller), ct);
            if (done.Status >= 400) throw Refused(done.Status, done.Body);
            var handed = done.Body["handed"] as JsonObject ?? [];
            return new DeployHandedOver(StepsOf(done.Body), new DeployHanded(Str(handed, "gateway") ?? input.Gateway, Str(handed, "to") ?? "",
                [.. Objects(handed["handovers"]).Select(h => new DeployHandedClient(Str(h, "from") ?? "", Str(h, "to") ?? "", Bool(h, "unchanged"),
                    [.. Objects(h["definitions"]).Select(d => new DeployHandedDefinition(Str(d, "kind") ?? "", Str(d, "name") ?? ""))]))]));
        })
    { Needs = Viewer, TargetInput = ["gateway"], AsksEveryTime = true, Text = done => string.Join('\n', done.Steps) };

    public Operation<DeployRunStartInput, DeployRunStarted> RunStart => new("deploy-run", "start",
        "Starts a task of what a deploy put on a Runner, as you: a manual-only task of the staged version, or any task of the version the channel serves; with answer, waits for its answer", EffectClass.TargetDataWrites,
        async (caller, input, ct) => await StartAsync(caller, input, ct))
    {
        Needs = Viewer, TargetInput = ["deploy"],
        Text = started => string.Join('\n', [.. started.Steps, $"Run {started.Run.Run} of {started.Run.Task}.", .. started.Run.Warning is { } w ? [w] : Array.Empty<string>()]),
    };

    public Operation<DeployRunShowInput, DeployRunShown> RunShow => new("deploy-run", "show", "Shows a run on a deploy's Runner with its log, and the steps of the name asked for with their results", EffectClass.OfflineOnly,
        async (caller, input, ct) =>
        {
            var body = Answered(await runs.RunAsync(input.Deploy, RunId(input.Run), Blank(input.Step), Person(caller), ct, log: true));
            return Shown(body["run"] as JsonObject ?? [], body["log"], Str(body, "package"), Str(body, "channel"));
        })
    { Needs = Viewer, TargetInput = ["deploy"], Text = shown => $"Run {shown.Run.Run.Id} of {shown.Run.Run.Task}: {shown.Run.Run.Outcome}{(shown.Run.Run.Failure is { } f ? ": " + f : ".")}" };

    public Operation<DeployRunNewestInput, DeployRunNewest> RunNewest => new("deploy-run", "newest", "Shows the newest run of a task in a deploy's channel, of any version, with its log and the steps of the name asked for", EffectClass.OfflineOnly,
        async (caller, input, ct) =>
        {
            var task = TaskName(input.Task);
            var body = Answered(await runs.NewestAsync(input.Deploy, task, Blank(input.Step), Person(caller), ct, log: true));
            var package = Str(body, "package") ?? "";
            var channel = Str(body, "channel") ?? "";
            return new DeployRunNewest(package, channel, Str(body, "task") ?? task, Str(body, "runner") ?? "", Str(body, "runner_name") ?? "", Str(body, "link"),
                body["run"] is JsonObject run ? Shown(run, body["log"], package, channel) : null);
        })
    { Needs = Viewer, TargetInput = ["deploy"], Text = newest => newest.Run is { } r ? $"Run {r.Run.Run.Id} of {newest.Task}: {r.Run.Run.Outcome}." : $"{newest.Task} never ran in {newest.Channel}." };

    public Operation<DeployRunAnswerInput, DeployRunAnswered> RunAnswer => new("deploy-run", "answer",
        "Takes the answer of a run started with answer on a deploy's Runner (the rows of a preview, a strategy's candidates), once it is there; it is passed on and kept nowhere", EffectClass.TargetReadOnly,
        async (caller, input, ct) => AnswerOf((await runs.AnswerAsync(input.Deploy, RunId(input.Run), Person(caller), ct)).Body))
    { Needs = Viewer, TargetInput = ["deploy"], Text = a => a.State == "done" ? a.Answer ?? "" : $"{a.State}{(a.Error is { } e ? ": " + e : "")}" };

    public Operation<DeployRunWarningInput, DeployRunWarning> RunWarning => new("deploy-run", "warning",
        "Says what a run of a task in a deploy's channel would warn of because a read slot the channel leaves unbound reads production's connection", EffectClass.OfflineOnly,
        async (caller, input, ct) => new DeployRunWarning(Str(Answered(await runs.ProductionReadWarningAsync(input.Deploy, TaskName(input.Task), input.Served, Person(caller), ct)), "warning")))
    { Needs = Viewer, TargetInput = ["deploy"], Text = w => w.Warning ?? "No warning." };

    public Operation<DeployBindingTestInput, DeployBindingTested> BindingTest => new("deploy", "binding-test",
        "Tries the login a deploy's channel binds to a slot, on the Runner, as a run would; no value comes back", EffectClass.OfflineOnly,
        async (caller, input, ct) =>
        {
            var slot = input.Slot.Trim();
            var role = string.IsNullOrWhiteSpace(input.Role) ? "default" : input.Role.Trim();
            if (slot.Length is 0 or > 64 || role is not ("default" or "read" or "write"))
                throw new OperationFailedException("Name the slot to try (the connection's slot in the deployed package) and optionally the role of its login: default, read or write.") { Reason = OperationFailures.BadRequest };
            var test = Answered(await runs.TestBindingAsync(input.Deploy, slot, role, Person(caller), ct))["test"] as JsonObject ?? [];
            return new DeployBindingTested(new DeployBindingTest(Str(test, "slot") ?? slot, Bool(test, "ok"), Str(test, "step") ?? "", Str(test, "message") ?? "", Bool(test, "connected"), Str(test, "package") ?? "",
                Str(test, "channel") ?? "", Str(test, "target") ?? "", Str(test, "instance")));
        })
    { Needs = Viewer, TargetInput = ["deploy"], Text = t => $"{t.Test.Slot}: {(t.Test.Ok ? "ok" : "failed at " + t.Test.Step)}. {t.Test.Message}" };

    public Operation<DeployActivateInput, DeployActivated> Activate => new("deploy", "activate",
        "Activates the version a deploy staged in production for its preflight, once the run has ended: with no error, or with confirm when it found errors", EffectClass.RepoFilesOnly,
        async (caller, input, ct) =>
        {
            DeployRunOutcome done;
            using (ConsoleCompatibility.Confirming(input.ConfirmCompatibility)) done = await runs.ActivateAsync(input.Deploy, input.Confirm, Person(caller), ct);
            var body = done.Body;
            if (done.Status >= 400)
            {
                var details = DetailsOf(body);
                if (details is not null && body["preflight"] is JsonObject failed) details["preflight"] = Node(PreflightOf(failed));
                if (details is not null && body["deploy"] is JsonObject kept) details["deploy"] = Node(View(kept));
                throw new OperationFailedException(Str(body, "error") ?? "The version was not activated.") { Reason = ReasonOf(done.Status), Details = details };
            }

            return new DeployActivated(Str(body, "activation") ?? "", Str(body, "message") ?? "", Int(body, "active"), PreflightOf(body["preflight"] as JsonObject ?? []), View(body["deploy"] as JsonObject ?? []));
        })
    { Needs = Viewer, TargetInput = ["deploy"], AsksEveryTime = true, Text = a => a.Message };

    public Operation<DeployContractInput, DeployContracted> Contract => new("deploy", "contract",
        "Runs a Store model's contract plan you read and approved on a deploy's staged version, once the Gateways the console manages say no published consumer reads what it drops", EffectClass.TargetWrites,
        async (caller, input, ct) =>
        {
            if (!Guid.TryParse(input.PlanRun, out var planRun) || string.IsNullOrWhiteSpace(input.Approve))
                throw new OperationFailedException("Name the run of contract that read the plan (plan_run) and that plan's hash (approve).") { Reason = OperationFailures.BadRequest };
            var allowed = (input.AllowConsumer ?? []).Select(a => a.Trim()).Where(a => a.Length > 0).ToList();
            var done = await runs.ContractAsync(input.Deploy, planRun, input.Approve.Trim(), allowed, Person(caller), ct, input.Statements, caller);
            var body = Answered(done);
            var run = body["run"] as JsonObject ?? [];
            return new DeployContracted(StepsOf(body), Started(run), Place(run), Int(body, "checked") ?? 0, Int(body, "gateways") ?? 0);
        })
    { Needs = Viewer, TargetInput = ["deploy"], AsksEveryTime = true, Text = c => string.Join('\n', [.. c.Steps, $"Run {c.Run.Run} of {c.Run.Task}."]) };

    /// <summary>Every operation of the deploys, in the order the golden list of tools has them.</summary>
    public IReadOnlyList<Operation> All => [List, Create, Handover, BindingTest, Activate, Contract, RunStart, RunShow, RunNewest, RunAnswer, RunWarning];

    private async Task<DeployCreated> CreateAsync(OperationCaller caller, DeployCreateInput input, CancellationToken ct)
    {
        // a deploy to a Gateway is sent by the Builds tab's route, which runs it as before; this operation deploys to a Runner only
        if (await deploys.TargetProductAsync(input.Target, ct) == DeployProducts.Gateway)
            throw new OperationFailedException($"{input.Target} is a Gateway. This tool deploys a build to a Runner; a build goes to a Gateway from the Builds tab of its project.") { Reason = OperationFailures.BadRequest };
        DeployBuildOutcome done;
        using (ConsoleCompatibility.Confirming(input.ConfirmCompatibility))
            done = await deploys.DeployAsync(new DeployBuildRequest(input.WorkspaceServer, input.Workspace, input.Project, input.Draft, input.Build, input.Target, input.Channel, input.Serve, input.ExpectedVersion, input.Bind, null, null,
                input.Model, input.Note, input.ConfirmPreflight), Person(caller), ct);
        var body = done.Body;
        if (done.Status >= 400)
        {
            var details = DetailsOf(body);
            if (details is not null && body["deployed"] is JsonObject answered) details["deployed"] = Node(Package(answered));
            if (details is not null && body["deploy"] is JsonObject kept) details["deploy"] = Node(View(kept));
            throw new OperationFailedException(Str(body, "error") ?? "The deploy was refused.") { Reason = ReasonOf(done.Status), Details = details };
        }

        return new DeployCreated(StepsOf(body), Package(body["deployed"] as JsonObject ?? []), View(body["deploy"] as JsonObject ?? []));
    }

    private async Task<DeployRunStarted> StartAsync(OperationCaller caller, DeployRunStartInput input, CancellationToken ct)
    {
        var task = TaskName(input.Task);
        var person = Person(caller);
        Guid? checkedRun = string.IsNullOrWhiteSpace(input.CheckedRun) ? null : RunId(input.CheckedRun.Trim());
        var done = await runs.StartAsync(input.Deploy, task, input.Inputs ?? new Dictionary<string, string>(), input.Served, person, ct, false, input.DryRun, input.Statements, caller, checkedRun);
        var body = Answered(done);
        var run = body["run"] as JsonObject ?? [];
        var answered = input.Answer && Guid.TryParse(Str(run, "run_id"), out var started)
            ? AnswerOf((await runs.AnswerAsync(input.Deploy, started, person, ct, ConsoleDeployRuns.AnswerWait)).Body)
            : null;
        return new DeployRunStarted(StepsOf(body), Started(run), Place(run), body["deploy"] is JsonObject kept ? View(kept) : null, answered);
    }

    /// <summary>
    /// The person a call is for, as the console knows them now (their name for the steps and the provenance a version keeps); the console's relay gives the Workspace server and the Runner that person's roles there. A caller
    /// who can no longer sign in here is refused.
    /// </summary>
    private RelayPerson Person(OperationCaller caller) => users.Get(caller.Person) is { Enabled: true } user
        ? new RelayPerson(user.Id, user.DisplayName)
        : throw new OperationFailedException("The person this runs for must be able to sign in here.") { Reason = OperationFailures.Forbidden };

    private static string TaskName(string task) =>
        task.Trim() is { Length: > 0 and <= 64 } name ? name : throw new OperationFailedException("Name the task: at most 64 characters.") { Reason = OperationFailures.BadRequest };

    private static Guid RunId(string run) =>
        Guid.TryParse(run, out var id) ? id : throw new OperationFailedException($"'{run}' is not the id of a run.") { Reason = OperationFailures.NotFound };

    private static string? Blank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text;

    /// <summary>The body of an answer the deploys' code gave, or its refusal as the operation's failure, with what the body carried beside its words as the failure's details.</summary>
    private static JsonObject Answered(DeployRunOutcome done) => done.Status >= 400 ? throw Refused(done.Status, done.Body) : done.Body;

    private static OperationFailedException Refused(int status, JsonObject body) =>
        new(Str(body, "error") ?? "The Runner refused.") { Reason = ReasonOf(status), Details = DetailsOf(body) };

    /// <summary>What a refusal's body carries beside its words (the steps, the deploy kept, an adoption asked for, the consumers that read what a contract drops), or null when nothing.</summary>
    private static JsonObject? DetailsOf(JsonObject body)
    {
        var details = new JsonObject();
        foreach (var (name, value) in body)
            if (name != "error") details[name] = value?.DeepClone();
        return details.Count > 0 ? details : null;
    }

    /// <summary>The kind of a refusal by the status the deploys' code gave it: the same status on the web.</summary>
    internal static string? ReasonOf(int status) => status switch
    {
        400 => OperationFailures.BadRequest,
        401 or 403 => OperationFailures.Forbidden,
        404 => OperationFailures.NotFound,
        409 => OperationFailures.Conflict,
        413 => OperationFailures.TooLarge,
        >= 500 => OperationFailures.Upstream,
        _ => null,
    };

    private static JsonNode? Node<T>(T value) => JsonSerializer.SerializeToNode(value, OperationJson.Options);

    private static IReadOnlyList<string> StepsOf(JsonObject body) => Texts(body["steps"]);

    private static RunnerTaskStarted Started(JsonObject run)
    {
        var place = Place(run);
        return new RunnerTaskStarted($"{place.Package}/{place.Channel}/{place.Task}", Str(run, "run_id") ?? "", Str(run, "warning")) { Version = place.Version == "served" ? null : place.Version };
    }

    private static DeployRunPlace Place(JsonObject run) => new(Str(run, "task") ?? "", Str(run, "package") ?? "", Str(run, "channel") ?? "", Str(run, "version") ?? "served", Str(run, "target") ?? "", Str(run, "runner") ?? "",
        Str(run, "instance"), Str(run, "on_behalf_of") ?? "");

    private static DeployRunAnswered AnswerOf(JsonObject body) => new(Str(body, "state") ?? "gone", Str(body, "run_id") ?? "", Str(body, "runner") ?? "", Str(body, "runner_name") ?? "", Str(body, "channel") ?? "",
        Bool(body, "production"), Str(body, "link") ?? "", body["answer"] is { } answer ? answer.ToJsonString() : null, Str(body, "error"));

    /// <summary>A run the Runner answered, as its <c>run show</c> gives it, with the steps of its task: the run's failure in the words everyone may read.</summary>
    private static DeployRunShown Shown(JsonObject run, JsonNode? log, string? package, string? channel) => new(
        new RunnerRunShown(
            new RunnerRunLine(Str(run, "id") ?? "", package, Str(run, "version"), channel, Str(run, "task") ?? "", Str(run, "outcome") ?? "", Time(run["started"]) ?? DateTimeOffset.MinValue, Time(run["finished"]),
                run["failure"] is JsonObject failure ? Str(failure, "message") : null, null),
            [.. Objects(log).Select(l => new RunnerRunLogLine(Long(l, "id") ?? 0, Time(l["at"]) ?? DateTimeOffset.MinValue, Str(l, "level") ?? "", Str(l, "message") ?? ""))]),
        [.. Objects(run["steps"]).Select(s => new DeployRunStep(Str(s, "key") ?? "", Time(s["started"]) ?? DateTimeOffset.MinValue, Time(s["completed"]), s["result"] is { } result ? result.ToJsonString() : null))]);

    /// <summary>The Runner's answer to a deploy, with the version as the Runner took it and what the console added: the files it read, the preflight, the operations package.</summary>
    private static DeployedPackage Package(JsonObject answer) => new(Published(answer), Texts(answer["tasks"]), Int(answer, "skipped") ?? 0, Str(answer, "target") ?? "", Str(answer, "runner") ?? "", Int(answer, "fetched") ?? 0,
        answer["preflight"] is JsonObject preflight ? PreflightOf(preflight) : null,
        answer["operations"] is JsonObject operations
            ? new DeployedOperations(Str(operations, "package") is null ? null : Published(operations), Texts(operations["tasks"]), Int(operations, "fetched") ?? 0, Str(operations, "error"), View(operations["deploy"] as JsonObject ?? []))
            : null);

    private static RunnerPackagePublished Published(JsonObject answer) => new(Str(answer, "package") ?? "", Str(answer, "channel") ?? "", Int(answer, "version") ?? 0, Bool(answer, "changed"), Str(answer, "mode") ?? "",
        Str(answer, "signature") ?? "unsigned", Int(answer, "uploaded") ?? 0);

    /// <summary>A deploy record as <see cref="ConsoleDeploys.Describe"/> writes it, typed.</summary>
    internal static DeployView View(JsonObject d) => new(
        Texts(d["tasks"]), Str(d, "id") ?? "", Str(d, "workspace_server") ?? "", Str(d, "workspace") ?? "", Str(d, "project") ?? "", Str(d, "draft") ?? "", Str(d, "build") ?? "", Str(d, "item") ?? "", Str(d, "kind") ?? "",
        Str(d, "target") ?? "", Str(d, "target_name") ?? "", Str(d, "product") ?? "", Str(d, "route") ?? "", Str(d, "name"), Str(d, "channel"), Int(d, "version"), Str(d, "mode"), Str(d, "signature"),
        d["build_record"] is JsonObject record ? RecordOf(record) : null, Str(d, "deployed_by") ?? "", Str(d, "deployed_at") ?? "", Str(d, "outcome") ?? "", Str(d, "error"),
        d["preflight"] is JsonObject preflight ? PreflightOf(preflight) : null, d["preview"] is JsonObject preview ? PreviewOf(preview) : null);

    private static DeployBuildRecord RecordOf(JsonObject r)
    {
        var checks = r["checks"] as JsonObject ?? [];
        return new DeployBuildRecord(Str(r, "schema") ?? BuildRecord.Schema, Str(r, "server") ?? "", Str(r, "workspace") ?? "", Str(r, "draft") ?? "", Str(r, "project") ?? "", Str(r, "kind") ?? "", Str(r, "build") ?? "", Str(r, "commit"),
            Bool(r, "uncommitted_changes"), Str(r, "item") ?? "", Str(r, "manifest_sha256"),
            new DeployBuildChecks(Bool(checks, "passed"), [.. Objects(checks["findings"]).Select(f => new DeployBuildFinding(Str(f, "severity") ?? "error", Str(f, "code"), Str(f, "message") ?? "", Str(f, "file"), Int(f, "line")))]));
    }

    private static DeployPreflight PreflightOf(JsonObject p) => new(
        p["declared"] is null || Bool(p, "declared"), Str(p, "run"), Str(p, "link"), Str(p, "state"), Str(p, "outcome"), Int(p, "errors") ?? 0, Int(p, "warnings") ?? 0,
        [.. Objects(p["findings"]).Select(f => new DeployPreflightFinding(Str(f, "severity") ?? "", Str(f, "message") ?? "", Str(f, "about")))], Str(p, "activation"), Str(p, "confirmed_by"), Str(p, "confirmed_at"), Str(p, "error"));

    private static DeployPreview PreviewOf(JsonObject p) => new(Str(p, "instance"), Str(p, "previews"), Str(p, "address"), Str(p, "path"),
        p["retired"] is JsonObject r ? new DeployPreviewRetired(Str(r, "by"), Str(r, "at"), Texts(r["draft_models"])) : null, Str(p, "retire_error"));

    private static IEnumerable<JsonObject> Objects(JsonNode? node) => (node as JsonArray ?? []).OfType<JsonObject>();

    private static IReadOnlyList<string> Texts(JsonNode? node) =>
        [.. (node as JsonArray ?? []).Select(t => t is JsonValue v && v.TryGetValue<string>(out var text) ? text : null).Where(t => t is not null).Select(t => t!)];

    private static string? Str(JsonObject o, string name) => o[name] switch
    {
        JsonValue v when v.TryGetValue<string>(out var text) => text,
        JsonValue v when v.TryGetValue<Guid>(out var id) => id.ToString("D"),
        JsonValue v when v.TryGetValue<DateTimeOffset>(out var at) => at.UtcDateTime.ToString("O", CultureInfo.InvariantCulture),
        JsonValue v when v.TryGetValue<long>(out var number) => number.ToString(CultureInfo.InvariantCulture),
        _ => null,
    };

    private static int? Int(JsonObject o, string name) => o[name] is JsonValue v && v.TryGetValue<int>(out var n) ? n : o[name] is JsonValue s && s.TryGetValue<string>(out var t) && int.TryParse(t, CultureInfo.InvariantCulture, out var p) ? p : null;

    private static long? Long(JsonObject o, string name) => o[name] is JsonValue v && v.TryGetValue<long>(out var n) ? n : null;

    private static bool Bool(JsonObject o, string name) => o[name] is JsonValue v && v.TryGetValue<bool>(out var b) && b;

    private static DateTimeOffset? Time(JsonNode? node) => node switch
    {
        JsonValue v when v.TryGetValue<DateTimeOffset>(out var at) => at,
        JsonValue v when v.TryGetValue<DateTime>(out var when) => new DateTimeOffset(DateTime.SpecifyKind(when, DateTimeKind.Utc)),
        JsonValue v when v.TryGetValue<string>(out var text) && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed) => parsed,
        _ => null,
    };
}
