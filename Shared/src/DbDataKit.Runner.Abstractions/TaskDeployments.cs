using DbDataKit.State;

namespace DbDataKit.Runner;

/// <summary>
/// The key the Runner keeps a task's records under: its runs, the trigger cursors, pauses and queued runs of the scheduler, its progress (checkpoints, state values, idempotency
/// keys, results) and its lineage. A task in a named deployment is kept under the deployment's name; a task a channel route names is kept under the channel's implicit deployment,
/// <c>channel:&lt;channel id&gt;</c>, so its records name the channel by its id, as the <c>definitions</c> module does. A state database without the <c>definitions</c> module (a stand-alone run of a
/// task, a test's simulator) has no channel ids and keeps a task's records under its channel's name.
/// Design: docs/publishing.md#deployments-and-the-channel-id
/// </summary>
public static class TaskDeployments
{
    /// <summary>The key of <paramref name="task"/>'s deployment; the channel's implicit deployment is made, with the channel's id, when the group has none yet. For what is written.</summary>
    public static string KeyOf(StateDatabase database, TaskRef task)
    {
        ArgumentNullException.ThrowIfNull(database);
        ArgumentNullException.ThrowIfNull(task);
        if (task.Deployment is { } named) return named;
        return KeyOfChannel(database, task.Channel);
    }

    /// <summary>
    /// The key of <paramref name="task"/>'s deployment, for what is only read: nothing is made. A channel the group never held anything under gives a key no record is kept under,
    /// so the read finds nothing.
    /// </summary>
    public static string FindKeyOf(StateDatabase database, TaskRef task)
    {
        ArgumentNullException.ThrowIfNull(database);
        ArgumentNullException.ThrowIfNull(task);
        if (task.Deployment is { } named) return named;
        return HasDeployments(database) ? new DefinitionDeployments(database).FindImplicitKeyOf(task.Channel) ?? DefinitionDeployments.ImplicitPrefix : task.Channel;
    }

    /// <summary>The key of the implicit deployment of <paramref name="channel"/>, for what is only read (<see cref="FindKeyOf"/>).</summary>
    public static string FindKeyOfChannel(StateDatabase database, string channel)
    {
        ArgumentNullException.ThrowIfNull(database);
        return HasDeployments(database) ? new DefinitionDeployments(database).FindImplicitKeyOf(channel) ?? DefinitionDeployments.ImplicitPrefix : channel;
    }

    /// <summary>The key of the implicit deployment of <paramref name="channel"/>, made when the group has none yet (<see cref="KeyOf"/>).</summary>
    public static string KeyOfChannel(StateDatabase database, string channel)
    {
        ArgumentNullException.ThrowIfNull(database);
        if (!HasDeployments(database)) return channel;
        var deployments = new DefinitionDeployments(database);
        // a read first: the channel has its id nearly always (something was published under it before a task of it runs), and a read takes no write lock
        return deployments.FindImplicitKeyOf(channel) ?? deployments.ImplicitKeyOf(channel);
    }

    /// <summary>The progress store key of <paramref name="task"/>, for a run or anything else that writes its progress.</summary>
    public static ProgressKey ProgressKeyOf(StateDatabase database, TaskRef task) => new(task.Package, KeyOf(database, task), task.Task);

    /// <summary>The progress store key of <paramref name="task"/>, for a route or a screen that only reads it.</summary>
    public static ProgressKey FindProgressKeyOf(StateDatabase database, TaskRef task) => new(task.Package, FindKeyOf(database, task), task.Task);

    /// <summary>
    /// The task a record kept under <paramref name="deployment"/> belongs to, named by its channel now; null when the group has no deployment under that key (it was removed) or the
    /// names break the rule. A database without the <c>definitions</c> module keeps records under the channel's name, which is the key.
    /// </summary>
    public static TaskRef? TaskOf(StateDatabase database, string package, string deployment, string task)
    {
        ArgumentNullException.ThrowIfNull(database);
        if (!HasDeployments(database))
            return TaskRef.Problem(package, deployment, task) is null ? new TaskRef(package, deployment, task) : null;
        if (new DefinitionDeployments(database).OfKey(deployment) is not { } found || TaskRef.Problem(package, found.Channel, task) is not null) return null;
        return new TaskRef(package, found.Channel, task) { Deployment = found.Implicit ? null : found.Name };
    }

    /// <summary>
    /// Names the deployment kept under <paramref name="deployment"/> for a message: <c>channel 'prod'</c> for a channel's implicit deployment, <c>deployment 'sales-eu'</c> for a
    /// named one, and the key itself when the group no longer has it.
    /// </summary>
    public static string Describe(StateDatabase database, string deployment)
    {
        ArgumentNullException.ThrowIfNull(database);
        if (!HasDeployments(database)) return $"channel '{deployment}'";
        return new DefinitionDeployments(database).OfKey(deployment) switch
        {
            { Implicit: true } found => $"channel '{found.Channel}'",
            { } found => $"deployment '{found.Name}'",
            null => $"deployment '{deployment}'",
        };
    }

    /// <summary>The runs of <paramref name="task"/> that <paramref name="service"/> recorded: by its package, its deployment's key and its name, whatever its channel was called when each ran.</summary>
    public static RunQuery RunsOf(StateDatabase database, TaskRef task, string service, int limit = 100) =>
        new(service, Limit: limit, Package: task.Package, Deployment: FindKeyOf(database, task), Task: task.Task);

    /// <summary>
    /// Records that a run of <paramref name="task"/> began, under its deployment's key, with the channel's name as it is now; the job is the task in its deployment
    /// (<see cref="TaskJobs.JobId"/>), so the runs of two deployments of one channel are two jobs.
    /// </summary>
    public static Guid StartRun(this RunStore runs, StateDatabase database, TaskRef task, Guid? runId, string? packageVersion = null, int? attempt = null, Guid? parentRunId = null,
        System.Data.Common.DbConnection? connection = null, System.Data.Common.DbTransaction? transaction = null)
    {
        ArgumentNullException.ThrowIfNull(runs);
        var deployment = KeyOf(database, task);
        return runs.Start(TaskJobs.JobId(task.Package, deployment, task.Task), runId, connection: connection, transaction: transaction, package: task.Package, packageVersion: packageVersion,
            channel: task.Channel, attempt: attempt, parentRunId: parentRunId, deployment: deployment, task: task.Task);
    }

    /// <summary>
    /// The owner the Runner's scheduler keeps a task's queued runs, its schedule's state and its pause under: <c>&lt;package&gt;/&lt;deployment key&gt;</c>, with the task as the
    /// subject or job.
    /// </summary>
    public static string SchedulerOwner(string package, string deployment) => $"{package}/{deployment}";

    /// <summary>The owner of the items a run of <paramref name="task"/> claims from its own queue (the queue <c>runner.work</c>): <c>&lt;package&gt;/&lt;deployment key&gt;/&lt;task&gt;</c>.</summary>
    public static string WorkOwner(StateDatabase database, TaskRef task) => $"{SchedulerOwner(task.Package, KeyOf(database, task))}/{task.Task}";

    private static bool HasDeployments(StateDatabase database) => database.Layout.Has(DefinitionsModule.Name);
}
