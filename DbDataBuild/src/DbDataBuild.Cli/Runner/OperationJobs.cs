using System.Text.RegularExpressions;
using DbDataKit.Runner;
using DbDataKit.Jobs;
using DbDataKit.State;
using DbDataKit.Tracking.Build;

namespace DbDataBuild.Cli.Runner;

/// <summary>What the apply task is started with: the connection, the stored plan (its id in the tracking tables, or its id with the plan's text in <see cref="PlanText"/> for a plan that lives in a file), and what the person allowed.</summary>
public sealed record ApplyPlanInput(string Connection, string Plan, string PlanText = "", bool AllowRisky = false, string AllowDestructive = "", string AllowConsumers = "", string InputPins = "");

/// <summary>What the acknowledge task is started with: the connection, the kind (`drift`, `definition` or `history`), what is acknowledged and why.</summary>
public sealed record AckInput(string Connection, string Kind, string Name, string Reason);

/// <summary>What the sample data task is started with: the connection, the variables the sample queries read and whether a sample table that exists is dropped and recreated.</summary>
public sealed record SampleDataInput(string Connection, int Seed = 1, string Scale = "", bool Replace = false);

/// <summary>The shared run of the three operations: the command in this process, the logins from the environment the runner's slots fill, the tracking journal of a state-first project, the follower copy afterwards.</summary>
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

        // an acknowledgement has no dry form of its own: a dry run of the task says what it would record and records nothing
        if (Run.DryRun && Operation == BuildOperations.Ack)
        {
            Run.WouldDo($"record the acknowledgement {inputs["kind"]}:{inputs["name"]} on {inputs["connection"]} for {actor}: {inputs["reason"]}");
            return;
        }

        var args = BuildOperations.Arguments(Operation, inputs, project, planFile, Run.DryRun);
        Status($"{Operation} {inputs["connection"]} for {actor}{(Run.DryRun ? " (dry run)" : "")}");
        int exit;
        System.Text.Json.JsonDocument document;
        // a project whose tracking is state-first writes each record to the runner's state, through the protocol, before it writes the target (plan 28c E16)
        using (TrackingJournalSource.Use(new RemoteBuildTrackingSink(Tracking)))
            (exit, document) = await System.Threading.Tasks.Task.Run(() => RefreshJob.Invoke(args, Env), ct).ConfigureAwait(false);
        using var _ = document;
        try
        {
            if (exit == CommandExit.Busy) throw new TaskFailureException(TaskFailureKind.Temporary, $"Another operation holds the lock of `{inputs["connection"]}` ({RefreshJob.Describe(document)}).");
            if (exit != CommandExit.Ok)
            {
                var said = RefreshJob.Describe(document);
                if (said.Length == 0) said = string.Join(" ", RefreshJob.Lines(document, "messages").Concat(RefreshJob.Lines(document, "errors")).TakeLast(5));
                throw new TaskFailureException(TaskFailureKind.Permanent, $"`{string.Join(' ', args.Take(3))}` ended with exit code {exit}. {said}".TrimEnd());
            }
        }
        finally
        {
            if (!Run.DryRun) await CopyTrackingAsync(project, Env, inputs["connection"], ct).ConfigureAwait(false);
        }
    }

    /// <summary>The follower step after a write (plan 28c E16): the tracking rows it wrote are copied into the runner's state. Never fails the run.</summary>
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

/// <summary>Applies a plan a person made (plan 28c E21): `connection deploy --apply-plan` on the runner, the tracking tables naming the person the run is for.</summary>
[RunnerTask(BuildOperations.ApplyPlan)]
public sealed class ApplyPlanJob : OperationJob<ApplyPlanInput>
{
    internal override string Operation => BuildOperations.ApplyPlan;
}

/// <summary>Records a person's decision about a block (`connection deploy --ack`): one `block_log` row naming the person and the reason (plan 28c E21).</summary>
[RunnerTask(BuildOperations.Ack)]
public sealed class AckJob : OperationJob<AckInput>
{
    internal override string Operation => BuildOperations.Ack;
}

/// <summary>Creates the sample tables on a connection and fills them (`connection sample-data --apply`); a dry run prints what it would do and connects to nothing (plan 28c E21).</summary>
[RunnerTask(BuildOperations.SampleData)]
public sealed class SampleDataJob : OperationJob<SampleDataInput>
{
    internal override string Operation => BuildOperations.SampleData;
}
