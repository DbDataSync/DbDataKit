using DbDataKit.Hosting;

namespace DbDataKit.Config.Git;

/// <summary>
/// The <c>git-remote</c> line of a service's <c>health</c>: where the push of its configuration repository to <c>git.remote</c> stands (<see cref="GitRemotePusher.Status"/>).
/// A push that failed makes the line degraded, with the remote's words and when it failed, and never unhealthy: the commit stands, the service runs on, and the push is tried again.
/// No pusher (no remote set) makes the line healthy, saying that no remote is set.
/// Design: docs/backup-and-recovery.md#git-remotes
/// </summary>
public sealed class GitRemoteProbe(Func<GitPushStatus?> status) : IReadinessProbe
{
    /// <summary>The name of the line.</summary>
    public const string LineName = "git-remote";

    public string Name => LineName;

    public Task<ComponentHealth> CheckAsync(CancellationToken cancellationToken) => Task.FromResult(Line(status()));

    /// <summary>The line for a push status; null: no remote is set.</summary>
    public static ComponentHealth Line(GitPushStatus? status)
    {
        if (status is null) return new ComponentHealth(LineName, HealthStatus.Healthy, "no git remote is set: the configuration repository is kept on this machine only");
        if (status.Failing)
            return new ComponentHealth(LineName, HealthStatus.Degraded,
                $"the last push to {status.Remote} failed at {status.LastFailureAt:u}: {status.LastFailure} The commits stand and the push is tried again."
                + (status.LastPushedAt is { } at ? $" The last push that worked was at {at:u}." : " No push has worked yet."));
        if (status.LastPushedAt is { } pushed)
            return new ComponentHealth(LineName, HealthStatus.Healthy, $"pushed to {status.Remote} at {pushed:u} ({status.LastPushedSha?[..Math.Min(8, status.LastPushedSha.Length)]})" + (status.Pending ? "; a newer commit is being pushed" : ""));
        return new ComponentHealth(LineName, HealthStatus.Healthy, $"a push to {status.Remote} is waiting");
    }
}
