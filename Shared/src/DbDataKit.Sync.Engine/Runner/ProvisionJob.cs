using System.Data.Common;
using DbDataKit.Jobs.Api;
using DbDataKit.Runner;
using DbDataKit.Sync.Drivers.Generic;
using DbDataKit.Jobs;
using DbDataKit.Runner.Protocol;
using DbDataKit.Sync.Core.Config;
using DbDataKit.Sync.Core.Secrets;
using DbDataKit.Sync.Drivers.Abstractions;
using DbDataKit.Sync.Libraries;
using DbDataKit.Sync.Provisioning;
using DbDataKit.Sync.Scripting;
using DbDataKit.Sync.Scripting.Abstractions;

namespace DbDataKit.Sync.Engine.Runner;

/// <summary>
/// What a person asks the provisioning task to apply (plan 28c E21): the replication, and either one mapping's action (<see cref="ProvisioningActions"/>) or, with no mapping, the chosen step ids of the
/// replication-wide plan (comma separated).
/// </summary>
public sealed record ProvisionInput(string Replication, string Mapping = "", string Action = "", string Steps = "", string RepoDir = "repo");

/// <summary>What one apply did: the steps it ran, as the Sync server's Apply answers them, a run output the Sync screens read.</summary>
public sealed record ProvisionReport(string Replication, string Mapping, List<ProvisionStepReport> Steps);

/// <summary>
/// One step of an apply: its title, whether it was applied, and the error when it was not; a step of the replication-wide plan also carries its id and outcome (<see cref="ProvisioningStepOutcome"/>), so the page that chose the steps
/// shows each one's result on its row (a step the fresh plan no longer needs is not a failure).
/// </summary>
public sealed record ProvisionStepReport(string Title, bool Succeeded, string? Error, string? Id = null, string? Outcome = null);

/// <summary>One statement a dry run of <c>provision</c> read: its title and its text, as the apply runs it.</summary>
public sealed record ProvisionStatement(string Title, string Text);

/// <summary>
/// What a dry run of <c>provision</c> read against the live databases with the read login: the statements the apply would run, in order, and <see cref="StatementText"/>, their exact text, which a person approves and the run that
/// applies them checks before it runs one.
/// </summary>
public sealed record ProvisionStatementsReport(string Replication, string Mapping, string Action, List<ProvisionStatement> Statements, string StatementText);

public static class ProvisionSteps
{
    /// <summary>The apply's own report, keyed by the mapping (or the replication, for the replication-wide plan).</summary>
    public static readonly ValueStep<ProvisionReport, ProvisionReport> Applied =
        Step.Value<ProvisionReport, ProvisionReport>("provision-applied", r => r.Mapping.Length > 0 ? r.Mapping : r.Replication);

    /// <summary>The statements a dry run read, which a person approves before the run that applies them (<see cref="ProvisionStatementsReport"/>).</summary>
    public static readonly ValueStep<ProvisionStatementsReport, ProvisionStatementsReport> Statements =
        Step.Value<ProvisionStatementsReport, ProvisionStatementsReport>("provision-statements", r => r.Mapping.Length > 0 ? r.Mapping : r.Replication);

    /// <summary>The renames an apply caught the target up with (<see cref="RunOutputMappingAfterApply"/>).</summary>
    public static readonly ValueStep<AppliedRenamesReport, AppliedRenamesReport> RenamesApplied =
        Step.Value<AppliedRenamesReport, AppliedRenamesReport>("renames-applied", r => r.Mapping);

    /// <summary>The target's columns read back after an apply: the drain's own report, so the Sync screens read both the same way.</summary>
    public static readonly ValueStep<ProvisionedColumnsReport, ProvisionedColumnsReport> ProvisionedColumns = DrainSteps.ProvisionedColumns;
}

/// <summary>
/// A replication's database setup applied on the runner (plan 28c E21, Sync half step c): the manual-only task <c>provision</c> of the replication set's package. It runs the same
/// <see cref="MappingProvisioner"/> the Sync server's Apply runs, over connections opened from the run's slots with the run login (E20), under the name of the person who asked
/// (the run's <c>by</c>); the published definition is read, never written (ED8), so what the apply records about a mapping is reported as outputs of the run (step b).
/// It declares <c>ddl</c>: its dry run reads the statements with the read login and records them (<see cref="ProvisionSteps.Statements"/>), and a run applies only the statements a person approved (<see cref="ProvisionRun"/>).
/// </summary>
[RunnerTask("provision")]
[RunnerDeclarations(typeof(ProvisionSteps))]
public sealed class ProvisionJob : RunnerJob<ProvisionInput, NoProgress, NoSlots>
{
    protected override async Task RunAsync(CancellationToken ct)
    {
        var package = Environment.GetEnvironmentVariable(RunnerProtocolNames.PackageDirectoryVariable)
            ?? throw new InvalidOperationException($"{RunnerProtocolNames.PackageDirectoryVariable} is not set: the runner tells a task where its package's view is.");
        var scratch = Environment.GetEnvironmentVariable(RunnerProtocolNames.ScratchVariable)
            ?? throw new InvalidOperationException($"{RunnerProtocolNames.ScratchVariable} is not set: the runner tells a task where it may write.");
        var repoRoot = Path.GetFullPath(Path.Combine(package, Input.RepoDir));

        var configRoot = Path.Combine(repoRoot, "config");
        var (config, secrets) = await ChannelConnections.OpenAsync(Slots, configRoot, ChannelConnections.OfReplications(ConfigRepository.ReadOnly(configRoot, SecretStore.ForProviders()), [Input.Replication]), ct).ConfigureAwait(false);
        var engine = EngineComposition.Compose(config, repoRoot, new ScriptCacheDirectory(Path.Combine(scratch, "script-cache")));
        var connections = new RunLoginConnections(config, engine.Drivers, engine.Libraries, repoRoot, secrets);
        var outputs = new RunOutputMappingAfterApply(
            columns => Record(ProvisionSteps.ProvisionedColumns, columns),
            renames => Record(ProvisionSteps.RenamesApplied, renames));
        var provisioner = new MappingProvisioner(config, connections, outputs,
            new MappingColumnReader(new RunLoginColumnCatalog(connections, new ScriptedMetadata(engine.Scripts, config))), engine.Drivers);

        var done = await ProvisionRun.RunAsync(provisioner, Input, Run.DryRun, RequireApprovedStatements, ct).ConfigureAwait(false);
        if (done.Planned is { } planned)
        {
            Record(ProvisionSteps.Statements, planned);
            Run.WouldDo(planned.Statements.Count == 0 ? $"run no statement: the provisioning of '{Input.Replication}' needs none now" : $"run {planned.Statements.Count} statement(s), once a person approves them");
            return;
        }

        var report = done.Applied!;
        Record(ProvisionSteps.Applied, report);
        if (report.Steps.FirstOrDefault(s => !s.Succeeded) is { } failed)
            throw new TaskFailureException(TaskFailureKind.Permanent, $"The step '{failed.Title}' of the provisioning of '{Input.Replication}' failed: {failed.Error}", Input.Mapping.Length > 0 ? Input.Mapping : null);
    }

    private void Record<T>(ValueStep<T, T> step, T value) =>
        Step(step, value).Repeatable().RunAsync(_ => Task.FromResult(value), CancellationToken.None).GetAwaiter().GetResult();
}

/// <summary>
/// What a run of <c>provision</c> does, apart from the runner it runs on. A dry run plans against the live databases with the read login and returns the statements the apply would run (<see cref="Result.Planned"/>), changing
/// nothing. A run plans again and gives <c>requireApproved</c> the text of the statements it is about to run (<c>RunnerProtocol.StatementsText</c>) before it runs one, so a run approved for other statements stops with
/// nothing changed (<see cref="Result.Applied"/> otherwise).
/// Design: docs/publishing.md#runs-of-a-deployed-build
/// </summary>
public static class ProvisionRun
{
    /// <summary>A dry run's statements, or an apply's report.</summary>
    public sealed record Result(ProvisionStatementsReport? Planned, ProvisionReport? Applied);

    public static async Task<Result> RunAsync(MappingProvisioner provisioner, ProvisionInput input, bool dryRun, Action<string> requireApproved, CancellationToken ct)
    {
        void Approve(IReadOnlyList<string> statements) => requireApproved(RunnerProtocol.StatementsText(statements));

        if (input.Mapping.Length > 0)
        {
            if (input.Action.Length == 0)
                throw new TaskFailureException(TaskFailureKind.Permanent, $"The provisioning of '{input.Replication}/{input.Mapping}' names no action: one of the Setup card's actions is asked for.");
            if (dryRun)
            {
                var steps = await provisioner.PlanApplyAsync(input.Replication, input.Mapping, input.Action, ct).ConfigureAwait(false);
                return new Result(Planned(input, [.. steps.Select(s => new ProvisionStatement(s.Step.Description, s.Step.Text))]), null);
            }
            var result = await provisioner.ApplyAsync(input.Replication, input.Mapping, input.Action, ct, Approve).ConfigureAwait(false);
            return new Result(null, new ProvisionReport(input.Replication, input.Mapping, [.. result.Steps.Select(s => new ProvisionStepReport(s.Title, s.Succeeded, s.Error))]));
        }

        var ids = input.Steps.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (ids.Length == 0)
            throw new TaskFailureException(TaskFailureKind.Permanent, $"The provisioning of '{input.Replication}' chose no step of the replication's plan.");
        if (dryRun)
        {
            var steps = await provisioner.PlanReplicationApplyAsync(input.Replication, ids, ct).ConfigureAwait(false);
            return new Result(Planned(input, [.. steps.Select(s => new ProvisionStatement(s.Step.Description, s.Step.Text))]), null);
        }
        var applied = await provisioner.ApplyReplicationPlanAsync(input.Replication, ids, ct, Approve).ConfigureAwait(false);
        return new Result(null, new ProvisionReport(input.Replication, "", [.. applied.Steps.Select(s => new ProvisionStepReport(s.Title, s.Outcome is ProvisioningStepOutcome.Applied or ProvisioningStepOutcome.NoLongerNeeded, s.Error, s.Id, s.Outcome.ToString()))]));
    }

    private static ProvisionStatementsReport Planned(ProvisionInput input, List<ProvisionStatement> statements) =>
        new(input.Replication, input.Mapping, input.Action, statements, RunnerProtocol.StatementsText(statements.Select(s => s.Text)));
}
