using Microsoft.Extensions.Logging;

namespace DbDataKit.Sandbox;

/// <summary>
/// One thing the host tries when a session's name stays taken after its process died. It returns whether it ran, not whether it freed the name:
/// the next start says that.
/// </summary>
/// <param name="Name">What it is, for the log and the record of what worked.</param>
/// <param name="TryAsync">Runs it for the session named by its first argument; each call has its own time limit.</param>
public sealed record SessionRemedy(string Name, Func<string, CancellationToken, Task<bool>> TryAsync);

/// <summary>How long and how often a session's start is tried.</summary>
public sealed class SessionStartOptions
{
    /// <summary>The wait after the first failed attempt, doubled after each one, up to <see cref="MaxWait"/>.</summary>
    public TimeSpan FirstWait { get; init; } = TimeSpan.FromSeconds(5);

    public TimeSpan MaxWait { get; init; } = TimeSpan.FromMinutes(1);

    /// <summary>
    /// The failed attempts, each after the remedies were tried, after which the host says Windows must be restarted. It then tries once every
    /// <see cref="SlowRetry"/> instead, in case someone freed the name another way.
    /// </summary>
    public int AttemptsBeforeRestartNeeded { get; init; } = 6;

    public TimeSpan SlowRetry { get; init; } = TimeSpan.FromMinutes(10);
}

/// <summary>
/// Starts a platform session that may keep its name after the process that held it died: when the name is taken, the remedies run in order,
/// then the wait grows, and when nothing frees the name the host says Windows must be restarted and tries only rarely. It never retries in a tight
/// loop and never restarts Windows.
/// Design: docs/host-service.md#after-a-crash
/// </summary>
public static class SessionStart
{
    // a start is called directly and waited for however long it takes: wslc's error after a long wait says why it failed, so it is logged whole
    private static T Start<T>(string name, Func<T> start, ILogger log)
    {
        var timer = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            return start();
        }
        catch (Exception e)
        {
            log.LogWarning(e, "The start of the session {Name} failed after {Milliseconds} ms (0x{HResult:X8}): {Message}", name, timer.ElapsedMilliseconds, e.HResult, e.Message);
            throw;
        }
    }

    /// <summary>
    /// Starts the session with <paramref name="start"/>, retrying until it starts or <paramref name="cancel"/> is cancelled.
    /// </summary>
    /// <param name="name">The session's name.</param>
    /// <param name="start">Starts it; throws when the platform refuses.</param>
    /// <param name="nameTaken">Whether an error says the session's name is still in use.</param>
    /// <param name="remedies">What to try, in order, after each attempt that failed because the name is taken.</param>
    /// <param name="options">The limits.</param>
    /// <param name="log">Where each attempt, each remedy and the restart notice are written.</param>
    /// <param name="restartNeeded">Called with the reason when no remedy freed the name, and with null once the session starts after that.</param>
    /// <param name="cancel">Stops the retrying.</param>
    public static async Task<T> StartAsync<T>(string name, Func<T> start, Func<Exception, bool> nameTaken, IReadOnlyList<SessionRemedy> remedies,
        SessionStartOptions options, ILogger log, Action<string?>? restartNeeded, CancellationToken cancel)
    {
        var wait = options.FirstWait;
        var told = false;
        for (var attempt = 1; ; attempt++)
        {
            Exception failure;
            try
            {
                var started = Start(name, start, log);
                if (told) restartNeeded?.Invoke(null);
                if (attempt > 1) log.LogInformation("The session {Name} started at attempt {Attempt}.", name, attempt);
                return started;
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                failure = e;
            }

            var taken = nameTaken(failure);
            log.LogWarning(failure, "The session {Name} did not start (attempt {Attempt}{Taken}).", name, attempt, taken ? ", its name is taken" : "");
            if (taken)
            {
                foreach (var remedy in remedies)
                {
                    try
                    {
                        var ran = await remedy.TryAsync(name, cancel);
                        log.LogInformation("Remedy {Remedy} for the session {Name}: {Outcome}.", remedy.Name, name, ran ? "ran" : "did not run");
                    }
                    catch (Exception e) when (e is not OperationCanceledException)
                    {
                        // recovery: the other remedies run
                        log.LogWarning(e, "Remedy {Remedy} for the session {Name} failed.", remedy.Name, name);
                    }
                    // a remedy that freed the name shows in the next start, tried at once
                    try
                    {
                        var started = Start(name, start, log);
                        log.LogWarning("The session {Name} started after the remedy {Remedy}.", name, remedy.Name);
                        if (told) restartNeeded?.Invoke(null);
                        return started;
                    }
                    catch (Exception e) when (e is not OperationCanceledException)
                    {
                        failure = e;
                    }
                }
            }

            if (attempt >= options.AttemptsBeforeRestartNeeded && !told)
            {
                told = true;
                var reason = SessionRestartNotice.Text(name, failure, options.SlowRetry);
                log.LogCritical(failure, "{Reason}", reason);
                restartNeeded?.Invoke(reason);
            }
            await Task.Delay(told ? options.SlowRetry : wait, cancel);
            wait = TimeSpan.FromTicks(Math.Min(options.MaxWait.Ticks, wait.Ticks * 2));
        }
    }
}
