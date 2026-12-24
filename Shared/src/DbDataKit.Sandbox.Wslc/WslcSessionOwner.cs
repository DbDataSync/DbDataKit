using System.Diagnostics;
using System.Runtime.Versioning;
using System.Threading.Channels;
using DbDataKit.Sandbox.Relay;
using Microsoft.Extensions.Logging;
using Microsoft.WSL.Containers;

namespace DbDataKit.Sandbox.Wslc;

/// <summary>
/// The one owner of a wslc session, its containers and the handlers and streams on them. Every call into wslc is a request on one queue, and one
/// loop takes the requests one at a time and runs each to its end, so wslc is never called from two places at once. The loop starts the session,
/// serves the requests and, when the owner is disposed, ends everything in a fixed order, as straight-line code: nothing runs on a thread of its
/// own, and no call is given up on. A call that takes long is waited for, and its time and error are logged, because wslc's error says why.
/// A watchdog only reads the time the current call started and logs and reports that the call is still running; it never calls wslc.
/// <code>
/// await using var owner = await WslcSessionOwner.StartAsync(settings, log);
/// var container = await owner.CreateContainerAsync(containerSettings, c =&gt; { c.InitProcess.OutputReceived += Add; return () =&gt; c.InitProcess.OutputReceived -= Add; });
/// </code>
/// Design: docs/host-service.md#the-order-of-a-clean-stop
/// </summary>
[SupportedOSPlatform("windows10.0.19041.0")]
public sealed class WslcSessionOwner : IAsyncDisposable
{
    private sealed record Request(string What, Func<Session, object?> Work, TaskCompletionSource<object?> Done);

    private sealed record Owned(string Name, Container Container, Action? Detach);

    private readonly Channel<Request> queue = Channel.CreateUnbounded<Request>(new UnboundedChannelOptions { SingleReader = true });
    private readonly TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly CancellationTokenSource watchdogStop = new();
    private readonly List<Owned> containers = [];
    private readonly List<IDisposable> streams = [];
    private readonly List<(RelayChannel Channel, Stream[] Streams)> relays = [];
    private readonly SessionSettings settings;
    private readonly ILogger log;
    private readonly Action<string>? blocked;
    private readonly TimeSpan watchEvery;
    private Task loop = Task.CompletedTask;
    private Task watchdog = Task.CompletedTask;
    private Session? session;
    private SessionTerminationHandler? onTerminated;
    private string? current;
    private long currentSince;

    private WslcSessionOwner(SessionSettings settings, ILogger log, Action<string>? blocked, TimeSpan watchEvery)
    {
        this.settings = settings;
        this.log = log;
        this.blocked = blocked;
        this.watchEvery = watchEvery;
    }

    /// <summary>What happened at the session's end: each step, its time and its error; null until the owner is disposed.</summary>
    public IReadOnlyList<string>? StopSteps { get; private set; }

    /// <summary>The session's <c>Terminated</c> event, as the reason wslc gave; null while the session runs.</summary>
    public string? Terminated { get; private set; }

    /// <summary>
    /// Makes the owner and waits for its session to start. A start that fails throws what wslc threw (its HRESULT and message are logged), and the
    /// owner is then ended.
    /// </summary>
    /// <param name="settings">The session's settings.</param>
    /// <param name="log">Where each call's time and error are written.</param>
    /// <param name="blocked">Called with a sentence when a call has run for more than <paramref name="watchEvery"/>, again at each such interval.</param>
    /// <param name="watchEvery">The interval, 30 seconds when null.</param>
    public static async Task<WslcSessionOwner> StartAsync(SessionSettings settings, ILogger log, Action<string>? blocked = null, TimeSpan? watchEvery = null)
    {
        var owner = new WslcSessionOwner(settings, log, blocked, watchEvery ?? TimeSpan.FromSeconds(30));
        owner.loop = owner.RunLoopAsync();
        owner.watchdog = owner.WatchAsync(owner.watchdogStop.Token);
        try
        {
            await owner.ready.Task;
        }
        catch
        {
            await owner.DisposeAsync();
            throw;
        }
        return owner;
    }

    /// <summary>Runs <paramref name="call"/> with the session when its turn comes, and returns its result or throws its error.</summary>
    public async Task<T> RunAsync<T>(string what, Func<Session, T> call)
    {
        var done = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!queue.Writer.TryWrite(new Request(what, s => call(s), done))) throw new ObjectDisposedException(nameof(WslcSessionOwner), "The wslc session is ending.");
        return (T)(await done.Task)!;
    }

    /// <summary>
    /// Makes a container. <paramref name="attach"/> adds the caller's handlers to it and returns what removes them; the owner removes them before it
    /// stops the container.
    /// </summary>
    public Task<Container> CreateContainerAsync(ContainerSettings options, Func<Container, Action>? attach = null) =>
        RunAsync($"create container {options.Name}", s =>
        {
            var container = s.CreateContainer(options);
            containers.Add(new Owned(options.Name ?? container.Id, container, attach?.Invoke(container)));
            return container;
        });

    /// <summary>Hands a stream the owner closes before it stops the containers (a process's standard input or output, a relay's).</summary>
    public void Own(IDisposable stream)
    {
        lock (streams) streams.Add(stream);
    }

    /// <summary>
    /// Hands a relay's channel and its streams to the owner. At the end the owner stops the channel's writing, closes the streams and then disposes the
    /// channel (<see cref="RelayChannel.CloseOwnedAsync"/>), before it stops the containers.
    /// </summary>
    public void OwnRelay(RelayChannel channel, params Stream[] relayStreams)
    {
        lock (relays) relays.Add((channel, relayStreams));
    }

    private async Task RunLoopAsync()
    {
        try
        {
            var watch = Stopwatch.StartNew();
            Begin("start the session");
            try
            {
                var started = new Session(settings);
                onTerminated = reason => Terminated = reason.ToString();
                started.Terminated += onTerminated;
                session = started;
                started.Start();
            }
            catch (Exception e)
            {
                log.LogError(e, "The wslc session '{Name}' did not start after {Milliseconds} ms (0x{HResult:X8}): {Message}", settings.Name, watch.ElapsedMilliseconds, e.HResult, e.Message);
                End();
                ready.TrySetException(e);
                return;
            }
            End();
            log.LogInformation("The wslc session '{Name}' started in {Milliseconds} ms.", settings.Name, watch.ElapsedMilliseconds);
            ready.TrySetResult();
            await foreach (var request in queue.Reader.ReadAllAsync())
            {
                Begin(request.What);
                var timer = Stopwatch.StartNew();
                try
                {
                    request.Done.TrySetResult(request.Work(session!));
                }
                catch (Exception e)
                {
                    log.LogWarning(e, "wslc: {What} failed after {Milliseconds} ms (0x{HResult:X8}): {Message}", request.What, timer.ElapsedMilliseconds, e.HResult, e.Message);
                    request.Done.TrySetException(e);
                }
                End();
                if (timer.Elapsed > TimeSpan.FromSeconds(10)) log.LogWarning("wslc: {What} took {Seconds:F0} s.", request.What, timer.Elapsed.TotalSeconds);
            }
        }
        finally
        {
            StopSteps = Stop();
        }
    }

    private List<string> Stop()
    {
        if (session is null) return [];
        (RelayChannel Channel, Stream[] Streams)[] ending;
        lock (relays) ending = [.. relays];
        var closed = new List<string>();
        foreach (var (channel, relayStreams) in ending)
        {
            Begin("close a relay");
            var timer = Stopwatch.StartNew();
            try
            {
                RelayChannel.CloseOwnedAsync(channel, relayStreams, e => e is IOException or System.Runtime.InteropServices.COMException or ObjectDisposedException).GetAwaiter().GetResult();
                closed.Add($"close a relay: ok ({timer.ElapsedMilliseconds} ms)");
            }
            catch (Exception e)
            {
                // recovery: the session's end goes on with its next step
                closed.Add($"close a relay: 0x{e.HResult:X8} {e.Message.Trim()} ({timer.ElapsedMilliseconds} ms)");
                log.LogWarning(e, "The session's end: a relay did not close after {Milliseconds} ms (0x{HResult:X8}): {Message}", timer.ElapsedMilliseconds, e.HResult, e.Message);
            }
            End();
        }
        var steps = WslcLinearStop.Run(session, [.. containers.Select(c => (c.Name, c.Container, c.Detach))], streams, onTerminated, log, Begin, End);
        session = null;
        closed.AddRange(steps);
        return closed;
    }

    private void Begin(string what)
    {
        current = what;
        Interlocked.Exchange(ref currentSince, Stopwatch.GetTimestamp());
    }

    private void End() => current = null;

    // reads only the name and the start time of the call in progress
    private async Task WatchAsync(CancellationToken stop)
    {
        using var timer = new PeriodicTimer(watchEvery);
        try
        {
            while (await timer.WaitForNextTickAsync(stop))
            {
                var what = current;
                if (what is null) continue;
                var seconds = Stopwatch.GetElapsedTime(Interlocked.Read(ref currentSince)).TotalSeconds;
                if (seconds < watchEvery.TotalSeconds) continue;
                var text = $"wslc: {what} has been running for {seconds:F0} s.";
                log.LogWarning("{Text}", text);
                blocked?.Invoke(text);
            }
        }
        catch (OperationCanceledException)
        {
            // the owner ended
        }
    }

    /// <summary>Ends everything the owner holds, in order, and waits for it to end.</summary>
    public async ValueTask DisposeAsync()
    {
        queue.Writer.TryComplete();
        await loop;
        await watchdogStop.CancelAsync();
        await watchdog;
        watchdogStop.Dispose();
    }
}

/// <summary>
/// The session's end, in a fixed order and straight through on the calling thread: handlers removed, streams closed, each container stopped with
/// SIGTERM, deleted and released, then the session ended and released. No call is given up on; each step's time and error (HRESULT and message) are
/// logged and kept. Both the owner and the lab's spike use it.
/// </summary>
[SupportedOSPlatform("windows10.0.19041.0")]
public static class WslcLinearStop
{
    /// <summary>Ends the session and returns each step with its outcome and time.</summary>
    public static List<string> Run(Session session, IReadOnlyList<(string Name, Container Container, Action? Detach)> containers, List<IDisposable> streams,
        SessionTerminationHandler? onTerminated, ILogger log, Action<string>? begin = null, Action? end = null)
    {
        var steps = new List<string>();
        void Step(string name, Action action)
        {
            var timer = Stopwatch.StartNew();
            begin?.Invoke(name);
            string outcome;
            try
            {
                action();
                outcome = "ok";
            }
            catch (Exception e)
            {
                // recovery: the session's end goes on with its next step
                outcome = $"0x{e.HResult:X8} {e.Message.Trim()}";
                log.LogWarning(e, "The session's end: {Step} failed after {Milliseconds} ms (0x{HResult:X8}): {Message}", name, timer.ElapsedMilliseconds, e.HResult, e.Message);
            }
            end?.Invoke();
            steps.Add($"{name}: {outcome} ({timer.ElapsedMilliseconds} ms)");
            log.LogInformation("The session's end: {Step}: {Outcome} in {Milliseconds} ms.", name, outcome, timer.ElapsedMilliseconds);
        }
        foreach (var c in containers) Step($"remove handlers of {c.Name}", () => c.Detach?.Invoke());
        IDisposable[] open;
        lock (streams) open = [.. streams];
        foreach (var stream in open) Step("close a stream", stream.Dispose);
        foreach (var c in containers) Step($"stop {c.Name}", () => c.Container.Stop(Signal.SIGTERM, TimeSpan.FromSeconds(5)));
        foreach (var c in containers) Step($"delete {c.Name}", () => c.Container.Delete(DeleteContainerOption.Force));
        foreach (var c in containers) Step($"release {c.Name}", c.Container.Dispose);
        if (onTerminated is not null) Step("remove the Terminated handler", () => session.Terminated -= onTerminated);
        Step("terminate", session.Terminate);
        Step("release the session", session.Dispose);
        return steps;
    }
}
