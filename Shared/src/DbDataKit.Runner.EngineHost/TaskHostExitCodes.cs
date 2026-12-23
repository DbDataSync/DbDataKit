namespace DbDataKit.Runner.EngineHost;

/// <summary>
/// The exit codes of a task host: the Runner's own (<c>dbdatakit-taskhost</c>) and the program of a runtime package. A runner reconciles them with the end message: an end message wins, and without one a zero is a protocol
/// violation and a non-zero a process that exited.
/// </summary>
public static class TaskHostExitCodes
{
    /// <summary>The job ran and the end message was sent (its outcome may be a failure).</summary>
    public const int Ended = 0;

    /// <summary>The host failed for a reason of its own (an unexpected exception).</summary>
    public const int HostFailure = 1;

    /// <summary>The environment or the command line is wrong: no endpoint, token or task, or an argument where none is taken.</summary>
    public const int BadEnvironment = 64;

    /// <summary>The job could not be found for the task (no job class, more than one, or an assembly that could not be loaded).</summary>
    public const int PackageFailure = 65;

    /// <summary>The runner could not be reached, refused the token or speaks another protocol version.</summary>
    public const int RunnerFailure = 66;

    /// <summary>The parent (the runner) went away; the host stops at once.</summary>
    public const int ParentGone = 67;

    /// <summary>The host was asked to stop (SIGTERM, Ctrl-C) and did not send an end message.</summary>
    public const int Stopped = 68;
}
