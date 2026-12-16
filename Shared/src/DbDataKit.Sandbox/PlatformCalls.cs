namespace DbDataKit.Sandbox;

/// <summary>A call to the container platform did not return within its time limit; the call's thread is left running.</summary>
public sealed class PlatformCallTimeoutException : TimeoutException
{
    public PlatformCallTimeoutException(string what, TimeSpan limit)
        : base($"{what} did not return within {limit.TotalSeconds:F0} s.")
    {
        What = what;
        Limit = limit;
    }

    /// <summary>What the call was, in words for a message.</summary>
    public string What { get; }

    public TimeSpan Limit { get; }
}

/// <summary>
/// Runs a call into a container platform that can fail to return (wslc's <c>Terminate</c> and session start do, for reasons Windows keeps) on a
/// thread of its own, and gives up on it after a time limit, so a hung call never blocks the host or the launcher. The hung thread is a background
/// thread and stays blocked in the platform; whoever called goes on, and treats whatever the call was working on as left behind. An exception the
/// call throws is thrown to the caller as it is.
/// Design: docs/host-service.md#wslc-calls-and-their-time-limits
/// </summary>
public static class PlatformCalls
{
    /// <summary>Runs <paramref name="call"/> and returns its result, or throws <see cref="PlatformCallTimeoutException"/> after <paramref name="limit"/>.</summary>
    public static async Task<T> RunAsync<T>(string what, Func<T> call, TimeSpan limit, CancellationToken cancel = default)
    {
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                done.TrySetResult(call());
            }
            catch (Exception e)
            {
                done.TrySetException(e);
            }
        })
        {
            IsBackground = true,
            Name = "platform call: " + what,
        };
        thread.Start();
        var finished = await Task.WhenAny(done.Task, Task.Delay(limit, cancel));
        if (finished != done.Task)
        {
            cancel.ThrowIfCancellationRequested();
            throw new PlatformCallTimeoutException(what, limit);
        }
        return await done.Task;
    }

    /// <summary>Runs <paramref name="call"/>, or throws <see cref="PlatformCallTimeoutException"/> after <paramref name="limit"/>.</summary>
    public static Task RunAsync(string what, Action call, TimeSpan limit, CancellationToken cancel = default) =>
        RunAsync<bool>(what, () =>
        {
            call();
            return true;
        }, limit, cancel);
}
