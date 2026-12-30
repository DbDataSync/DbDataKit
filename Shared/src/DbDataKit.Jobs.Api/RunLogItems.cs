namespace DbDataKit.Jobs.Api;

/// <summary>The names of the items a run's log lines are written under that something other than a reader looks for.</summary>
public static class RunLogItems
{
    /// <summary>The lines of a dry run: that it is one, and what it would have done.</summary>
    public const string DryRun = "dry-run";
}
