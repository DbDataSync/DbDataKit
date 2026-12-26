namespace DbDataKit.Runner.Scheduler;

/// <summary>
/// A manual run was refused before anything was queued, for a reason the caller can act on: the message says what to do instead. It is not an <see cref="InvalidOperationException"/>, so a caller that turns those
/// into "unknown task" passes this one on as it is.
/// </summary>
public class RunRequestRefusedException(string message) : Exception(message);

/// <summary>
/// A dry run was asked of a task that does not declare one (<see cref="PackageTask.SupportsDryRun"/>). The task would have ignored the word and run for real, so nothing was queued.
/// </summary>
public sealed class DryRunNotSupportedException(string message) : RunRequestRefusedException(message);
