namespace DbDataKit.Jobs;

/// <summary>
/// Marks a property of a job's input record as one a run waits with: in the generated manifest the input has <c>wait_for_running: true</c>, so a run asked for with a value for it waits on the queue for the task's
/// running run to end instead of being refused.
/// </summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class WaitForRunningAttribute : Attribute;
