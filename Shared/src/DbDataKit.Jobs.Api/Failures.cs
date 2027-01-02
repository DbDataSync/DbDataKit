namespace DbDataKit.Jobs.Api;

/// <summary>How a task failed. A job names <see cref="Temporary"/> or <see cref="Permanent"/> in a <see cref="TaskFailureException"/>; the Runner sets the others.</summary>
public enum TaskFailureKind
{
    /// <summary>Worth trying again: a connection that could not be reached, a timeout against a database.</summary>
    Temporary,
    /// <summary>Trying again changes nothing: a rejected login, a statement the server refuses, a task that reported its own failure as final.</summary>
    Permanent,
    /// <summary>Stopped because it was asked to (an operator, a failure policy).</summary>
    Cancelled,
    /// <summary>Ran past the task's time limit and was stopped.</summary>
    TimedOut,
    /// <summary>The process ended without the end message (a crash, a kill, a non-zero exit code).</summary>
    ProcessExited,
    /// <summary>The task broke the protocol (spoke another version, ended twice, sent something the runner cannot read).</summary>
    ProtocolViolation,
    /// <summary>Went over a memory or other resource limit and was stopped.</summary>
    LimitExceeded,
}

/// <summary>
/// A job's own verdict on its failure: retryable or not, by <see cref="Kind"/>. <see cref="Item"/> names the record it failed on, when there is one. Anything else a job throws is classified by its type.
/// </summary>
public class TaskFailureException(TaskFailureKind kind, string message, string? item = null, Exception? inner = null) : Exception(message, inner)
{
    public TaskFailureKind Kind { get; } = kind;

    public string? Item { get; } = item;
}

/// <summary>A unit failed and the run's options said to stop at the first failure: the run fails with that unit's error, its key as the failed item.</summary>
public sealed class UnitFailedException(TaskFailureKind kind, string message, string unit, string key, Exception inner) : TaskFailureException(kind, message, key, inner)
{
    /// <summary>The unit's name.</summary>
    public string Unit { get; } = unit;
}

/// <summary>
/// Thrown by a unit's body when the unit has nothing it can do, such as a load whose upstream failed: the unit is recorded <c>skipped</c> with <see cref="Exception.Message"/> as its reason, the other units go on,
/// and a retry runs it again. It is not a failure of the unit or of the run.
/// </summary>
public sealed class UnitSkippedException(string reason) : Exception(reason);

/// <summary>A checkpoint moved since the run read it (another run got there first, or an administrator rewound it): the job should stop, and the run is recorded <c>Stopped</c>.</summary>
public sealed class ProgressConflictException(string message) : Exception(message);

/// <summary>An item or a run the job named is not one of the task this run belongs to. The Runner refuses it; nothing was changed.</summary>
public sealed class WorkNotOwnedException(string message) : UnauthorizedAccessException(message);

/// <summary>
/// A failure whose detail the run kept (<see cref="IRun.KeepFailure"/>): <see cref="Words"/> are what anyone reading the run sees, <see cref="Id"/> names the detail (the exceptions, the
/// stack, a database's own message), which only an administrator of the Runner reads. <see cref="Answer"/> is the two together, as a run's log and a finding show them.
/// Design: docs/error-handling.md#who-reads-a-failures-detail
/// </summary>
public sealed record KeptFailure(string Id, string Words)
{
    public string Answer => $"{Words} (failure {Id})";
}
