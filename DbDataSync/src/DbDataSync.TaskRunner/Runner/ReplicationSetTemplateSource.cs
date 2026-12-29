using DbDataKit.Jobs;
using DbDataKit.Runner;
using DbDataKit.Scheduling;
using DbDataKit.Sync.Packaging;

namespace DbDataSync.TaskRunner.Runner;

/// <summary>
/// The tasks of a replication set as this engine's jobs declare them, written as the manifest <see cref="ReplicationSetTemplates"/> embeds: the drain, then the set's own tasks a person starts by hand. A package is made from the
/// embedded copy, without this assembly; the engine's tests compare the two, so a job whose inputs, progress or steps change fails there until the copy is written again.
/// </summary>
public static class ReplicationSetTemplateSource
{
    /// <summary>The templates, in the order a package lists the set's own tasks after its replications.</summary>
    public static IReadOnlyList<PackageTask> Tasks()
    {
        var repoDir = ReplicationSetPackage.RepoDir;
        var drain = ManifestGenerator.TaskOf(typeof(DrainJob));
        var provision = ManifestGenerator.TaskOf(typeof(ProvisionJob));
        return
        [
            drain with
            {
                Name = ReplicationSetTemplates.DrainName, Entry = new TaskEntry(), Connections = [],
                Inputs = [.. drain.Inputs.Select(i => i.Name == "repo_dir" ? i with { Default = repoDir } : i)],
                Limits = drain.Limits with { Attempts = ReplicationSetPackage.DrainAttempts, Backoff = ReplicationSetPackage.DrainBackoff, MaxBackoff = ReplicationSetPackage.DrainMaxBackoff },
            },
            provision with
            {
                Entry = new TaskEntry(), Schedule = new Schedule(), Triggers = [TaskTrigger.ByHand()], Connections = [],
                Inputs = [.. provision.Inputs.Select(i => i.Name == "repo_dir" ? i with { Default = repoDir } : i)],
                Limits = provision.Limits with { Attempts = 1 },
                // it creates and alters tables and enables change capture: a runner starts it only with the statements a person approved, read by its dry run
                Capabilities = [.. provision.Capabilities, TaskCapabilities.DryRun, TaskCapabilities.Ddl],
            },
            Preflight.Declare([], inputs: SetPreflightSteps.Inputs(repoDir)),
            Screen(typeof(PreviewJob), PreviewTasks.PreviewInputs(repoDir)),
            Screen(typeof(TryStrategyJob), PreviewTasks.TryStrategyInputs(repoDir)),
            Screen(typeof(SetDiscoverJob), SetCatalogSteps.DiscoverInputs(repoDir)),
            Screen(typeof(SetDescribeJob), SetCatalogSteps.DescribeInputs(repoDir)),
            Screen(typeof(LibraryValidateJob), LibraryValidateJob.Inputs(repoDir)),
            ByHand(typeof(TrialJob), TrialTasks.Inputs(repoDir)),
        ];
    }

    /// <summary>The manifest text <see cref="ReplicationSetTemplates.ResourceName"/> holds.</summary>
    public static string Text() => PackageManifestWriter.Write(new PackageManifest("replication-set-tasks",
        "The tasks of a Sync replication set as the engine's jobs declare them; a package fills in the replications and the connections.",
        new PackageLaunch(LaunchKind.Executable, Runtime: new RuntimeReference(ReplicationSetPackage.RuntimeName, "*")),
        new BuiltAgainst(ReplicationSetPackage.TargetDotnet(), null, RunnerProtocol.V1), Tasks()));

    /// <summary>A task a person starts by hand that is never scheduled and runs once: the trial, which writes, so it does not overlap itself.</summary>
    private static PackageTask ByHand(Type job, IReadOnlyList<TaskInput> inputs)
    {
        var declared = ManifestGenerator.TaskOf(job);
        return declared with { Entry = new TaskEntry(), Schedule = new Schedule(), Triggers = [TaskTrigger.ByHand()], Connections = [], Inputs = inputs, Limits = declared.Limits with { Attempts = 1 } };
    }

    /// <summary>A task a person starts from a screen and waits for: by hand only, one attempt, five minutes at most, overlapping itself.</summary>
    private static PackageTask Screen(Type job, IReadOnlyList<TaskInput> inputs)
    {
        var declared = ManifestGenerator.TaskOf(job);
        return declared with
        {
            Entry = new TaskEntry(), Schedule = new Schedule(), Triggers = [TaskTrigger.ByHand()], Connections = [], Inputs = inputs, AllowOverlap = true,
            Limits = declared.Limits with { Attempts = 1, Timeout = TimeSpan.FromMinutes(5) },
        };
    }
}
