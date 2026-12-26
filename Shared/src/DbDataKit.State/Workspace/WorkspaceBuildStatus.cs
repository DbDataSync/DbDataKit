namespace DbDataKit.State;

/// <summary>
/// The statuses a Workspace build has, as the <c>workspace</c> module stores them and as the Workspace's API, the console's deploy and the build
/// record answer them: the one place they are spelt. A build starts <see cref="Queued"/>, moves to <see cref="Running"/>, and ends
/// <see cref="Succeeded"/>, <see cref="Failed"/> or <see cref="Canceled"/>.
/// </summary>
public static class WorkspaceBuildStatus
{
    public const string Queued = "queued";
    public const string Running = "running";
    public const string Succeeded = "succeeded";
    public const string Failed = "failed";
    public const string Canceled = "canceled";

    /// <summary>Every status, in the order a build moves through them.</summary>
    public static IReadOnlyList<string> All { get; } = [Queued, Running, Succeeded, Failed, Canceled];

    /// <summary>Whether a build in <paramref name="status"/> has not ended: queued or running.</summary>
    public static bool IsBusy(string? status) => status is Queued or Running;
}
