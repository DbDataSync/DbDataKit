using DbDataKit.Jobs.Api;

namespace DbDataKit.Runner.Protocol.Server;

/// <summary>
/// Starts a task of another package for one run and waits for its end (<c>StartTask</c> of the runner protocol). The runner's scheduler gives a run one when it starts it; the run's grant carries it, and a run whose grant has none
/// cannot make the call.
/// Design: docs/channel-bindings.md#a-run-starts-a-task-of-another-package
/// </summary>
public interface ITaskStarter
{
    /// <summary>
    /// Starts <paramref name="task"/> of <paramref name="package"/> in the run's channel with <paramref name="inputs"/> and returns how it ended. <paramref name="note"/> writes a line to the calling run's log. Cancelling
    /// <paramref name="ct"/> cancels the started run. Throws <see cref="TaskStartRefusedException"/> naming the package and the task for a start the run may not make.
    /// </summary>
    Task<StartedRun> StartAsync(string package, string task, IReadOnlyDictionary<string, string> inputs, Action<string> note, CancellationToken ct);

    /// <summary>The sentence <see cref="StartAsync"/> would refuse the same start with now, or null when it would start it. Nothing is started or queued.</summary>
    string? Refusal(string package, string task, IReadOnlyDictionary<string, string> inputs);
}

/// <summary>A start of a task a run may not make, in words that name the run's package, the task it asked for and why.</summary>
public sealed class TaskStartRefusedException : Exception
{
    public TaskStartRefusedException(string message) : base(message) { }

    public TaskStartRefusedException(string message, Exception inner) : base(message, inner) { }
}
