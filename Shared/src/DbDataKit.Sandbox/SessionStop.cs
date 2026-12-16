using Microsoft.Extensions.Logging;

namespace DbDataKit.Sandbox;

/// <summary>What one container needs to end: stopping it (SIGTERM, then a kill after the timeout the platform call carries) and deleting it.</summary>
/// <param name="Name">The container's name, for the log.</param>
/// <param name="Stop">Stops the container with SIGTERM and a timeout, so the service in it finishes its writes.</param>
/// <param name="Delete">Deletes the container; its volumes stay.</param>
public sealed record ContainerEnd(string Name, Action Stop, Action Delete);

/// <summary>
/// The steps that end a platform session cleanly, in the order that keeps its end from hanging: the event handlers and process streams first, then
/// the containers stopped, then deleted, then the session's own end on a thread of its own, then its release.
/// </summary>
public sealed class SessionStopPlan
{
    /// <summary>Removes the event handlers on every open container and process and closes their streams (standard input, output and error of each process, relays included).</summary>
    public required Action CloseStreams { get; init; }

    public IReadOnlyList<ContainerEnd> Containers { get; init; } = [];

    /// <summary>Ends the session (wslc's <c>Terminate</c>).</summary>
    public required Action Terminate { get; init; }

    /// <summary>Releases the session object (wslc's <c>Dispose</c>); it is not called when <see cref="Terminate"/> did not return.</summary>
    public required Action Release { get; init; }

    /// <summary>How long each step before the session's end may take.</summary>
    public TimeSpan StepLimit { get; init; } = TimeSpan.FromSeconds(20);

    /// <summary>How long the session's end, and then its release, may take; both return in under a second when wslc answers.</summary>
    public TimeSpan EndLimit { get; init; } = TimeSpan.FromSeconds(30);
}

/// <summary>How a session's end went.</summary>
/// <param name="Steps">What each step did, in order: what it was, and how it ended (<c>ok</c>, <c>timed out</c>, or the error).</param>
/// <param name="Left">True when the session's end or release did not return: the session, its virtual machine and its disk are still there, and no call may be made into it again.</param>
public sealed record SessionStopResult(IReadOnlyList<(string Step, string Outcome)> Steps, bool Left);

/// <summary>Ends a session by its <see cref="SessionStopPlan"/>. Design: docs/host-service.md#wslc-calls-and-their-time-limits</summary>
public static class SessionStop
{
    /// <summary>
    /// Runs the plan. Every step has a time limit and runs where a hang cannot block the caller; an error is logged and the next step goes on, since
    /// a cleanup step never replaces the error already on its way out. A step before the session's end that does not return means the session does
    /// not answer, so the steps that call into it are skipped and the end is tried at once.
    /// </summary>
    public static async Task<SessionStopResult> RunAsync(SessionStopPlan plan, ILogger log, CancellationToken cancel = default)
    {
        var steps = new List<(string, string)>();
        var answering = true;

        async Task<bool> StepAsync(string name, Action action, TimeSpan limit)
        {
            if (!answering && name != "terminate")
            {
                steps.Add((name, "skipped: the session did not answer"));
                return false;
            }
            try
            {
                await PlatformCalls.RunAsync(name, action, limit, cancel);
                steps.Add((name, "ok"));
                return true;
            }
            catch (PlatformCallTimeoutException e)
            {
                answering = false;
                steps.Add((name, "timed out"));
                log.LogWarning("The session's end: {Step} did not return within {Seconds} s.", name, e.Limit.TotalSeconds);
                return false;
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                steps.Add((name, e.GetType().Name + ": " + e.Message));
                log.LogWarning(e, "The session's end: {Step} failed.", name);
                return false;
            }
        }

        // the handlers and streams first: a container whose events or streams are still open can keep the session's end from returning
        await StepAsync("close streams", plan.CloseStreams, plan.StepLimit);
        foreach (var container in plan.Containers) await StepAsync($"stop {container.Name}", container.Stop, plan.StepLimit);
        foreach (var container in plan.Containers) await StepAsync($"delete {container.Name}", container.Delete, plan.StepLimit);
        await StepAsync("terminate", plan.Terminate, plan.EndLimit);
        // a session whose end did not return is left as it is and never called again; any other answer, an error included, means the object can go
        var left = steps[^1].Item2 == "timed out";
        if (!left)
        {
            answering = true;
            await StepAsync("release", plan.Release, plan.EndLimit);
            left = steps[^1].Item2 == "timed out";
        }
        return new SessionStopResult(steps, left);
    }
}
