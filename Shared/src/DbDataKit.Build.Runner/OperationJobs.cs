using System.Text.RegularExpressions;
using DbDataKit.Jobs.Api;
using DbDataKit.Runner;
using DbDataKit.Jobs;
using DbDataKit.State;
using DbDataKit.Tracking.Build;
using DbDataKit.Build.Core;
using DbDataKit.Build.Execution;
using DbDataKit.Build.Models;
using DbDataKit.Build.Sample;
using DbDataKit.Build.Targets;
using DbDataKit.Build.Targets.Ddl;
using DbDataKit.Dialect;
using DbDataKit.SampleData;
using DbDataKit.Transfer;
using DbDataKit.Build.Commands;
using DbDataKit.Build.Commands.Runner;

namespace DbDataKit.Build.Runner;

/// <summary>What the deploy plan task is started with: the connection, and the text of an answers file with the person's choices for the questions the plan asks.</summary>
public sealed record DeployPlanInput(string Connection, string Answers = "");

/// <summary>What the apply task is started with: the connection, the stored plan (its id in the tracking tables, or its id with the plan's text in <see cref="PlanText"/> for a plan that lives in a file), and what the person allowed.</summary>
public sealed record ApplyPlanInput(string Connection, string Plan, string PlanText = "", bool AllowRisky = false, string AllowDestructive = "", string AllowConsumers = "", string InputPins = "");

/// <summary>What the acknowledge task is started with: the connection, the kind (`drift`, `definition` or `history`), what is acknowledged and why.</summary>
public sealed record AckInput(string Connection, string Kind, string Name, string Reason);

/// <summary>What the sample data task is started with: the connection, the variables the sample queries read and whether a sample table that exists is dropped and recreated.</summary>
public sealed record SampleDataInput(string Connection, int Seed = 1, string Scale = "", bool Replace = false);

/// <summary>What the seeds task is started with: the connection whose seed tables are made to hold the project's seeds.</summary>
public sealed record SeedsInput(string Connection);

/// <summary>What the init task is started with: the connection whose tracking tables are created, and whether tables of an older layout are brought to this one first.</summary>
public sealed record InitInput(string Connection, bool Upgrade = false);

/// <summary>What the publish task is started with: the connection the metadata is stored in, and the model selectors (comma separated; blank: every model).</summary>
public sealed record PublishInput(string Connection, string Models = "");

/// <summary>What the key map repair task is started with: the connection and key, the repair (add, set-text, remove, reseed), the mapping it is about, why, and whether a used mapping may be removed.</summary>
public sealed record KeyMapRepairInput(string Connection, string Key, string Operation, string Reason, string Value = "", string Text = "", string Parts = "", bool Force = false, bool ShowValues = false);

/// <summary>
/// The shared run of the operations that run a command: the command in this process, the logins from the environment the runner's slots fill, the tracking journal of a state-first project, the command's document recorded as the
/// step <see cref="BuildOperations.StepName"/>, the follower copy afterwards.
/// </summary>
public abstract class OperationJob<TInput> : RunnerJob<TInput, NoProgress, NoSlots>
{
    internal abstract string Operation { get; }

    protected override async Task RunAsync(CancellationToken ct)
    {
        var project = Environment.GetEnvironmentVariable(RefreshJob.PackageDirectoryVariable);
        if (string.IsNullOrWhiteSpace(project) || !Directory.Exists(project))
            throw new TaskFailureException(TaskFailureKind.Permanent, $"The package directory ({RefreshJob.PackageDirectoryVariable}) is not set or does not exist; an operation runs from the project the package holds.");

        var inputs = InputBinder.ToStrings(Input);
        if (BuildOperations.Refusal(Operation, inputs) is { } refusal) throw new TaskFailureException(TaskFailureKind.Permanent, $"{Operation}: {refusal}");

        var scratch = Environment.GetEnvironmentVariable(DbDataKit.Runner.Protocol.RunnerProtocolNames.ScratchVariable);
        var actor = BuildOperations.ActorOf(Environment.GetEnvironmentVariable, Run.Package, Run.Channel);
        string? Env(string name) =>
            name == Actor.Variable ? actor
            : name == InitCommand.StatementLogVariable && !string.IsNullOrEmpty(scratch) ? Path.Combine(scratch, "statement-log")
            : Environment.GetEnvironmentVariable(name);

        // an operation that changes table structure runs only the statements a person approved: apply_plan's are the plan's text it is given; init's and sample_data's are what the same command lists without applying,
        // which connects to nothing, so the statements checked are the ones the run then executes
        if (BuildOperations.ChangesStructure(Operation) && Run.ApprovedStatements is not null && !Run.DryRun)
        {
            if (Operation == BuildOperations.ApplyPlan)
            {
                if (inputs.GetValueOrDefault("plan_text") is not { Length: > 0 } approvedText)
                    throw new TaskFailureException(TaskFailureKind.Permanent, "A plan is applied with the person's approval of its text: the run carries it as plan_text. Nothing was changed.");
                RequireApprovedStatements(approvedText);
            }
            else
            {
                var listed = await System.Threading.Tasks.Task.Run(() => RefreshJob.Invoke(BuildOperations.Call(Operation, inputs, project, null, dryRun: true), Env, Run, slots: Slots), ct).ConfigureAwait(false);
                using var listing = listed.Document;
                RequireApprovedStatements(BuildOperations.StatementTextOf(listing)
                    ?? throw new TaskFailureException(TaskFailureKind.Permanent, $"{Operation} could not list the statements it would run ({RefreshJob.Describe(listing)}), so nothing was changed."));
            }
        }

        // a plan that lives in a file is written to the run's scratch directory (the package's view is read-only) and applied from there
        string? planFile = null;
        if (Operation == BuildOperations.ApplyPlan && inputs.GetValueOrDefault("plan_text") is { Length: > 0 } text)
        {
            if (string.IsNullOrEmpty(scratch)) throw new TaskFailureException(TaskFailureKind.Permanent, "The run has no scratch directory to put the plan's text in.");
            var directory = Path.Combine(scratch, "plans");
            Directory.CreateDirectory(directory);
            planFile = Path.Combine(directory, inputs["plan"] + ".plan.yml");
            await File.WriteAllTextAsync(planFile, text, new System.Text.UTF8Encoding(false), ct).ConfigureAwait(false);
        }

        // an acknowledgement and a publish have no dry form of their own: a dry run of the task says what it would record and records nothing
        if (Run.DryRun && Operation == BuildOperations.Ack)
        {
            Run.WouldDo($"record the acknowledgement {inputs["kind"]}:{inputs["name"]} on {inputs["connection"]} for {actor}: {inputs["reason"]}");
            return;
        }
        if (Run.DryRun && Operation == BuildOperations.Publish)
        {
            var models = inputs.GetValueOrDefault("models") is { Length: > 0 } selected ? selected : "every model";
            Run.WouldDo($"store the metadata of the project and of {models} in {inputs["connection"]} for {actor}");
            return;
        }

        var call = BuildOperations.Call(Operation, inputs, project, planFile, Run.DryRun);
        Status($"{Operation} {inputs["connection"]} for {actor}{(Run.DryRun ? " (dry run)" : "")}");
        int exit;
        System.Text.Json.JsonDocument document;
        // a project whose tracking is state-first writes each record to the runner's state, through the protocol, before it writes the target
        using (TrackingJournalSource.Use(new RemoteBuildTrackingSink(Tracking)))
        {
            var invoked = await System.Threading.Tasks.Task.Run(() => RefreshJob.Invoke(call, Env, Run, slots: Slots), ct).ConfigureAwait(false);
            (exit, document) = (invoked.Exit, invoked.Document);
        }
        using var _ = document;
        var recorded = BuildOperations.Recorded(Operation, exit, document);
        await Step(BuildOperations.Result, recorded).Repeatable().RunAsync(_ => Task.FromResult(recorded), ct).ConfigureAwait(false);
        try
        {
            if (exit == CommandExit.Busy) throw new TaskFailureException(TaskFailureKind.Temporary, $"Another operation holds the lock of `{inputs["connection"]}` ({RefreshJob.Describe(document)}).");
            if (exit != CommandExit.Ok)
            {
                var said = RefreshJob.Describe(document);
                if (said.Length == 0) said = string.Join(" ", RefreshJob.Lines(document, "messages").Concat(RefreshJob.Lines(document, "errors")).TakeLast(5));
                throw new TaskFailureException(TaskFailureKind.Permanent, $"`{string.Join(' ', call.Arguments.Take(3))}` ended with exit code {exit}. {said}".TrimEnd());
            }
        }
        finally
        {
            if (!Run.DryRun && Operation != BuildOperations.Init) await CopyTrackingAsync(project, Env, inputs["connection"], ct).ConfigureAwait(false);
        }
    }

    /// <summary>The follower step after a write: the tracking rows it wrote are copied into the runner's state. Never fails the run.</summary>
    private async Task CopyTrackingAsync(string project, Func<string, string?> env, string connection, CancellationToken ct)
    {
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromMinutes(1));
            foreach (var line in await RunnerTrackingCopy.CopyAsync(Tracking, project, connection, env, TimeSpan.FromSeconds(50), limit.Token).ConfigureAwait(false)) Console.Out.WriteLine("tracking " + line);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            // a copy that could not be made is the catch-up task's to make
        }
    }
}

/// <summary>Applies a plan a person made: `connection deploy --apply-plan` on the runner, the tracking tables naming the person the run is for.</summary>
[RunnerTask(BuildOperations.ApplyPlan)]
public sealed class ApplyPlanJob : OperationJob<ApplyPlanInput>
{
    internal override string Operation => BuildOperations.ApplyPlan;
}

/// <summary>Records a person's decision about a block (`connection deploy --ack`): one `block_log` row naming the person and the reason.</summary>
[RunnerTask(BuildOperations.Ack)]
public sealed class AckJob : OperationJob<AckInput>
{
    internal override string Operation => BuildOperations.Ack;
}

/// <summary>Creates the sample tables on a connection and fills them (`connection sample-data --apply`); a dry run prints what it would do and connects to nothing.</summary>
[RunnerTask(BuildOperations.SampleData)]
public sealed class SampleDataJob : OperationJob<SampleDataInput>
{
    internal override string Operation => BuildOperations.SampleData;
}

/// <summary>Creates the tracking tables of a connection and their schema name (`connection init --apply`, with `--upgrade` when asked); a dry run prints the script and connects to nothing.</summary>
[RunnerTask(BuildOperations.Init)]
public sealed class InitJob : OperationJob<InitInput>
{
    internal override string Operation => BuildOperations.Init;
}

/// <summary>Stores the project's and the selected models' metadata as JSON in the connection's tracking tables (`connection publish`); a dry run says what it would store and stores nothing.</summary>
[RunnerTask(BuildOperations.Publish)]
public sealed class PublishJob : OperationJob<PublishInput>
{
    internal override string Operation => BuildOperations.Publish;
}

/// <summary>An audited repair of a key map (`connection key-map repair --apply`), recorded in the repair log with the person the run is for and the reason; a dry run prints the change and the statements and writes nothing.</summary>
[RunnerTask(BuildOperations.KeyMapRepair)]
public sealed class KeyMapRepairJob : OperationJob<KeyMapRepairInput>
{
    internal override string Operation => BuildOperations.KeyMapRepair;
}

/// <summary>
/// Makes the seed tables of a connection hold the project's seeds: the library call <see cref="SeedLoad"/> in the task process, on the project the package holds and the write login the runner's slot gives, with no command
/// line in between. A dry run counts what the load would insert, update and delete and changes nothing.
/// </summary>
[RunnerTask(BuildOperations.Seeds)]
public sealed class SeedsJob : RunnerJob<SeedsInput, NoProgress, NoSlots>
{
    protected override async Task RunAsync(CancellationToken ct)
    {
        var project = Environment.GetEnvironmentVariable(RefreshJob.PackageDirectoryVariable);
        if (string.IsNullOrWhiteSpace(project) || !Directory.Exists(project))
            throw new TaskFailureException(TaskFailureKind.Permanent, $"The package directory ({RefreshJob.PackageDirectoryVariable}) is not set or does not exist; the seeds are read from the project the package holds.");
        var connection = Input.Connection;
        if (BuildOperations.Refusal(BuildOperations.Seeds, InputBinder.ToStrings(Input)) is { } refusal) throw new TaskFailureException(TaskFailureKind.Permanent, $"{BuildOperations.Seeds}: {refusal}");

        var scratch = Environment.GetEnvironmentVariable(DbDataKit.Runner.Protocol.RunnerProtocolNames.ScratchVariable);
        string? Env(string name) =>
            name == InitCommand.StatementLogVariable && !string.IsNullOrEmpty(scratch) ? Path.Combine(scratch, "statement-log") : Environment.GetEnvironmentVariable(name);

        var diagnostics = new List<Diagnostic>();
        var config = ProjectConfigLoader.LoadFromProject(project, diagnostics);
        if (diagnostics.Any(d => d.Severity == Severity.Error))
            throw new TaskFailureException(TaskFailureKind.Permanent, string.Join(Environment.NewLine, diagnostics.Where(d => d.Severity == Severity.Error).Select(DiagnosticFormatter.Format)));
        if (!config.Connections.ContainsKey(connection))
            throw new TaskFailureException(TaskFailureKind.Permanent, $"`{connection}` is not a connection of the project.");

        IReadOnlyList<DeclaredModel> mapped;
        SeedData? all;
        try
        {
            var set = Seeds.Load(project);
            foreach (var warning in set.Warnings) Console.Out.WriteLine($"warning: {warning}");
            mapped = ProjectValidator.Validate(project).MappedModels;
            all = SeedLoad.Run(set, mapped);
        }
        catch (SampleDataException ex) { throw new TaskFailureException(TaskFailureKind.Permanent, ex.Message, inner: ex); }
        using var _ = all;
        if (all is null) { Status($"The project has no seeds ({Seeds.Folder}/)."); return; }
        using var here = SeedLoad.On(all, mapped, config.DefaultConnections, connection);
        if (here.Tables.Count == 0) { Status($"No seed fills a table on `{connection}`."); return; }

        var (write, missing) = LoginSettings.FromEnvironment(config, connection, Login.Write, Env);
        if (write is null)
        {
            if (!Run.DryRun) throw new TaskFailureException(TaskFailureKind.Permanent, missing?.Found ?? $"The write login of `{connection}` is not set.");
            // a dry run without the write login: the seeds ran and were checked; what they would change is counted on the target with the write login
            foreach (var t in here.Tables) Run.WouldDo($"load {t.Rows} row(s) of {t.File} into {t.Name} on {connection}");
            return;
        }

        Status($"{BuildOperations.Seeds} {connection}{(Run.DryRun ? " (dry run)" : "")}");
        var runId = Guid.NewGuid();
        SeedLoadResult result;
        try
        {
            var dialect = DialectCatalog.For(new EngineId(write.Engine));
            var ddl = TargetRegistry.Get(write.Engine).CreateDdl(config.ForConnection(connection));
            using var log = new FileStatementLog(InitCommand.StatementLogPath(project, Env), Run.DryRun ? "seeds-dry-run" : "seeds", runId);
            await using var gate = await MutationGate.OpenSharedAsync(write, dialect, BuildOperations.Seeds, StatementKind.Ddl | StatementKind.Data, log, runId, ct).ConfigureAwait(false);
            // a seed table the connection lacks is created first: those statements run only when they are the ones the person approved
            result = await SeedLoad.LoadAsync(here, mapped, gate, dialect, ddl, Run.DryRun, new SeedLoadOptions(Guards: SeedGuards.Load(project)), ct,
                beforeStructure: statements => RequireApprovedStatements(RunnerProtocol.StatementsText(statements))).ConfigureAwait(false);
        }
        catch (SampleDataException ex) { throw new TaskFailureException(TaskFailureKind.Permanent, ex.Message, inner: ex); }
        catch (DbDataKit.Transfer.GateRefusedException ex) { throw new TaskFailureException(TaskFailureKind.Permanent, ex.Message, inner: ex); }
        catch (DdlUnsupportedException ex) { throw new TaskFailureException(TaskFailureKind.Permanent, DiagnosticFormatter.Format(ex.Diagnostic), inner: ex); }

        // the load's document: what each seed changes (or would), and the statements that create the missing tables, which a person approves before a run that writes
        var recorded = new System.Text.Json.Nodes.JsonObject
        {
            ["operation"] = BuildOperations.Seeds, ["exit_code"] = 0, ["statementText"] = RunnerProtocol.StatementsText(result.Statements),
            ["document"] = new System.Text.Json.Nodes.JsonObject
            {
                ["dry_run"] = Run.DryRun, ["created"] = new System.Text.Json.Nodes.JsonArray([.. result.Created.Select(c => (System.Text.Json.Nodes.JsonNode?)c)]),
                ["statements"] = new System.Text.Json.Nodes.JsonArray([.. result.Statements.Select(s => (System.Text.Json.Nodes.JsonNode?)s)]),
                ["changes"] = new System.Text.Json.Nodes.JsonArray([.. result.Changes.Select(c => (System.Text.Json.Nodes.JsonNode?)new System.Text.Json.Nodes.JsonObject
                {
                    ["table"] = c.Table, ["file"] = c.File, ["rows"] = c.Rows, ["inserted"] = c.Inserted, ["updated"] = c.Updated, ["deleted"] = c.Deleted, ["guard_refuses"] = c.GuardRefuses,
                })]),
            },
        };
        await Step(BuildOperations.Result, recorded).Repeatable().RunAsync(_ => Task.FromResult(recorded), ct).ConfigureAwait(false);
        foreach (var c in result.Changes)
        {
            var created = result.Created.Contains(c.Table, StringComparer.OrdinalIgnoreCase);
            var line = $"{c.Table}: {c.Rows} row(s) from {c.File}, {c.Inserted} inserted, {c.Updated} updated, {c.Deleted} deleted{(created ? " (the table is created)" : "")}{(c.GuardRefuses ? $" (its delete guard refuses deleting {c.Deleted} of {c.TargetRows} row(s); a load needs this seed confirmed)" : "")}";
            if (Run.DryRun) Run.WouldDo(line);
            else Console.Out.WriteLine("seeds " + line);
        }
    }
}

/// <summary>
/// Makes a deploy plan (`connection deploy --write-plan`) on the project the package holds, with the target read through the slot the runner fills. Nothing is written to a target or to tracking tables. The whole
/// result (the open questions with their options and proposals, or the plan with its text) is the run's answer, which the console passes to the person who started the run and nothing keeps; the recorded step
/// holds the plan's id, the open questions' ids and the codes of what was blocked, without the values a plan computes.
/// Design: docs/publishing.md#a-build-projects-deploy-plan
/// </summary>
[RunnerTask(BuildOperations.DeployPlan)]
public sealed class DeployPlanJob : RunnerJob<DeployPlanInput, NoProgress, NoSlots>
{
    protected override async Task RunAsync(CancellationToken ct)
    {
        var project = Environment.GetEnvironmentVariable(RefreshJob.PackageDirectoryVariable);
        if (string.IsNullOrWhiteSpace(project) || !Directory.Exists(project))
            throw new TaskFailureException(TaskFailureKind.Permanent, $"The package directory ({RefreshJob.PackageDirectoryVariable}) is not set or does not exist; a plan is made from the project the package holds.");
        var inputs = InputBinder.ToStrings(Input);
        if (BuildOperations.Refusal(BuildOperations.DeployPlan, inputs) is { } refusal) throw new TaskFailureException(TaskFailureKind.Permanent, $"{BuildOperations.DeployPlan}: {refusal}");
        if (Run.DryRun)
        {
            Run.WouldDo($"make a deploy plan of {Input.Connection} from the project and the target; nothing is written");
            return;
        }

        var scratch = Environment.GetEnvironmentVariable(DbDataKit.Runner.Protocol.RunnerProtocolNames.ScratchVariable);
        if (string.IsNullOrEmpty(scratch)) throw new TaskFailureException(TaskFailureKind.Permanent, "The run has no scratch directory to put the plan in.");
        var directory = Path.Combine(scratch, "deploy-plan", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string? answers = null;
        if (Input.Answers.Length > 0)
        {
            answers = Path.Combine(directory, "answers.yml");
            await File.WriteAllTextAsync(answers, Input.Answers, new System.Text.UTF8Encoding(false), ct).ConfigureAwait(false);
        }

        var call = BuildOperations.Call(BuildOperations.DeployPlan, inputs, project, null, dryRun: false, answers, directory);
        Status($"{BuildOperations.DeployPlan} {Input.Connection}");
        var invoked = await System.Threading.Tasks.Task.Run(() => RefreshJob.Invoke(call, Environment.GetEnvironmentVariable, Run, keepMessages: false, Slots), ct).ConfigureAwait(false);
        using var document = invoked.Document;
        var planFile = Directory.EnumerateFiles(directory, "*.plan.yml").SingleOrDefault();
        var planText = planFile is null ? null : await File.ReadAllTextAsync(planFile, ct).ConfigureAwait(false);
        await AnswerAsync(new { operation = BuildOperations.DeployPlan, exit_code = invoked.Exit, document = DeployPlanDocument.Answered(document), plan_text = planText }, ct).ConfigureAwait(false);

        using var kept = DeployPlanDocument.Kept(document);
        var recorded = BuildOperations.Recorded(BuildOperations.DeployPlan, invoked.Exit, kept);
        await Step(BuildOperations.Result, recorded).Repeatable().RunAsync(_ => Task.FromResult(recorded), ct).ConfigureAwait(false);
        // open questions and blocked models are what a plan is asked for: the document says them
        if (invoked.Exit is not (CommandExit.Ok or CommandExit.Findings))
        {
            var said = RefreshJob.Describe(document);
            if (said.Length == 0) said = string.Join(" ", RefreshJob.Lines(document, "errors").TakeLast(5));
            throw new TaskFailureException(invoked.Exit == CommandExit.Busy ? TaskFailureKind.Temporary : TaskFailureKind.Permanent, $"`connection deploy` ended with exit code {invoked.Exit}. {said}".TrimEnd());
        }
    }
}
