using System.Diagnostics;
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
    public TimeSpan StepLimit { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>How long the session's end, and then its release, may take; both return in under a second when wslc answers.</summary>
    public TimeSpan EndLimit { get; init; } = TimeSpan.FromSeconds(8);

    /// <summary>
    /// How long the whole stop may take. A Windows service that does not stop within the service manager's wait is ended by it, which leaves what a
    /// crash leaves, so the steps before the session's end are cut short to leave the end its time.
    /// </summary>
    public TimeSpan TotalLimit { get; init; } = TimeSpan.FromSeconds(25);
}

/// <summary>One step of a session's end.</summary>
/// <param name="Step">What it was.</param>
/// <param name="Outcome"><c>ok</c>, <c>timed out</c>, <c>skipped: ...</c>, or the error.</param>
/// <param name="Milliseconds">How long it took.</param>
public sealed record SessionStopStep(string Step, string Outcome, long Milliseconds);

/// <summary>How a session's end went.</summary>
/// <param name="Steps">What each step did, in the order they ended.</param>
/// <param name="Left">True when the session's end or release did not return: the session, its virtual machine and its disk are still there, and no call may be made into it again.</param>
public sealed record SessionStopResult(IReadOnlyList<SessionStopStep> Steps, bool Left)
{
    /// <summary>The steps as one line for a log.</summary>
    public string Summary => string.Join("; ", Steps.Select(s => $"{s.Step}: {s.Outcome} ({s.Milliseconds} ms)"));
}

/// <summary>Ends a session by its <see cref="SessionStopPlan"/>. Design: docs/host-service.md#wslc-calls-and-their-time-limits</summary>
public static class SessionStop
{
    private static readonly TimeSpan LeastForTheEnd = TimeSpan.FromSeconds(2);

    /// <summary>
    /// Runs the plan. Every step has a time limit and runs where a hang cannot block the caller; an error is logged and the next step goes on, since
    /// a cleanup step never replaces the error already on its way out. The containers are stopped together, and deleted together. A step before the
    /// session's end that does not return means the session does not answer, so the steps that call into it are skipped and the end is tried at once.
    /// </summary>
    public static async Task<SessionStopResult> RunAsync(SessionStopPlan plan, ILogger log, CancellationToken cancel = default)
    {
        var steps = new List<SessionStopStep>();
        var total = Stopwatch.StartNew();
        var answering = true;

        // a step may take its own limit, less than what is left of the whole stop, and never less than what the session's end needs
        TimeSpan Allowed(TimeSpan limit, bool theEnd)
        {
            var left = plan.TotalLimit - total.Elapsed - (theEnd ? TimeSpan.Zero : LeastForTheEnd * 2);
            return TimeSpan.FromTicks(Math.Min(limit.Ticks, Math.Max(left.Ticks, LeastForTheEnd.Ticks)));
        }

        async Task StepAsync(string name, Action action, TimeSpan limit, bool theEnd = false)
        {
            if (!answering && !theEnd)
            {
                lock (steps) steps.Add(new SessionStopStep(name, "skipped: the session did not answer", 0));
                return;
            }
            var watch = Stopwatch.StartNew();
            string outcome;
            try
            {
                await PlatformCalls.RunAsync(name, action, Allowed(limit, theEnd), cancel);
                outcome = "ok";
            }
            catch (PlatformCallTimeoutException e)
            {
                answering = false;
                outcome = "timed out";
                log.LogWarning("The session's end: {Step} did not return within {Seconds:F0} s.", name, e.Limit.TotalSeconds);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                outcome = e.GetType().Name + ": " + e.Message;
                log.LogWarning(e, "The session's end: {Step} failed.", name);
            }
            lock (steps) steps.Add(new SessionStopStep(name, outcome, watch.ElapsedMilliseconds));
            log.LogInformation("The session's end: {Step}: {Outcome} in {Milliseconds} ms.", name, outcome, watch.ElapsedMilliseconds);
        }

        // the handlers and streams first: a container whose events or streams are still open can keep the session's end from returning
        await StepAsync("close streams", plan.CloseStreams, plan.StepLimit);
        await Task.WhenAll(plan.Containers.Select(c => StepAsync($"stop {c.Name}", c.Stop, plan.StepLimit)));
        await Task.WhenAll(plan.Containers.Select(c => StepAsync($"delete {c.Name}", c.Delete, plan.StepLimit)));
        await StepAsync("terminate", plan.Terminate, plan.EndLimit, theEnd: true);
        // a session whose end did not return is left as it is and never called again; any other answer, an error included, means the object can go
        bool TimedOut(string step) => steps.Any(s => s.Step == step && s.Outcome == "timed out");
        var left = TimedOut("terminate");
        if (!left)
        {
            await StepAsync("release", plan.Release, plan.EndLimit, theEnd: true);
            left = TimedOut("release");
        }
        return new SessionStopResult(steps, left);
    }
}
