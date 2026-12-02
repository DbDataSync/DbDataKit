namespace DbDataKit.Runner.Scheduler;

/// <summary>
/// A dry run was asked of a task that does not declare one (<see cref="PackageTask.SupportsDryRun"/>). The task would have ignored the word and run for real, so nothing was queued. It is not an
/// <see cref="InvalidOperationException"/>, so a caller that turns those into "unknown task" passes this one on as it is.
/// </summary>
public sealed class DryRunNotSupportedException(string message) : Exception(message);
