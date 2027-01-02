using DbDataKit.State;

namespace DbDataKit.Runner;

/// <summary>
/// The key the Runner keeps a task's records under: its runs, the trigger cursors, pauses and queued runs of the scheduler, its progress (checkpoints, state values, idempotency
/// keys, results) and its lineage. A task in a named deployment is kept under the deployment's name; a task a channel route names is kept under the channel's implicit deployment,
/// <c>channel:&lt;channel id&gt;</c>, so a rename of the channel keeps its records where they were. A state database without the <c>definitions</c> module (a stand-alone run of a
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

    private static bool HasDeployments(StateDatabase database) => database.Layout.Has(DefinitionsModule.Name);
}
