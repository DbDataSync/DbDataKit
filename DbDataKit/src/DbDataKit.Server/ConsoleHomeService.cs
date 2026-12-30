using System.Collections.Concurrent;
using DbDataKit.Web.Trust;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace DbDataKit.Server;

/// <summary>
/// Runs <see cref="ConsoleHome"/> over the servers the console manages, which sets the console's identity home up at its Gateway: every registered server
/// once after the console starts, a server that joined at once (<see cref="Request"/>), and a server that could not be reached again later, waiting longer each time up to
/// <see cref="LongestWait"/>. A server whose pass finished is not asked again until it joins again, or the console restarts.
/// </summary>
public sealed class ConsoleHomeService(InstanceRegistry registry, ConsoleHome home, ILogger<ConsoleHomeService> log, TimeProvider? clock = null) : BackgroundService
{
    /// <summary>How long after the console starts the first pass waits, so a start does nothing but start.</summary>
    public static readonly TimeSpan FirstWait = TimeSpan.FromSeconds(15);

    public static readonly TimeSpan LongestWait = TimeSpan.FromMinutes(10);

    private static readonly TimeSpan[] Waits = [TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(15), TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), LongestWait];

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly ConcurrentDictionary<string, (DateTimeOffset Due, int Tries)> _due = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, bool> _done = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _wake = new(0);

    /// <summary>Asks for a pass over this server now: it joined, and may be the Gateway of the console's identity home.</summary>
    public void Request(string instanceId)
    {
        _done.TryRemove(instanceId, out _);
        _due[instanceId] = (_clock.GetUtcNow(), 0);
        _wake.Release();
    }

    /// <summary>One pass over every server that is due now; returns when the next one is due (null when none waits).</summary>
    public async Task<DateTimeOffset?> PassAsync(CancellationToken ct)
    {
        var now = _clock.GetUtcNow();
        foreach (var instance in registry.All())
        {
            if (_done.ContainsKey(instance.InstanceId)) continue;
            var (due, tries) = _due.GetOrAdd(instance.InstanceId, _ => (now, 0));
            if (due > now) continue;
            bool done;
            try { done = (await home.EnsureAsync(instance, ct)).Done; }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // recovery: the home's setup is shown as not done, and tried again
                log.LogWarning(ex, "Setting the console's identity home up at {Server} failed", instance.Name);
                done = false;
            }
            if (done)
            {
                _done[instance.InstanceId] = true;
                _due.TryRemove(instance.InstanceId, out _);
            }
            else _due[instance.InstanceId] = (now + Waits[Math.Min(tries, Waits.Length - 1)], tries + 1);
        }
        return _due.IsEmpty ? null : _due.Values.Min(d => d.Due);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // a server that joins is passed at once: the console may have no identity home yet
        void Recorded(RegisteredInstance instance) => Request(instance.InstanceId);
        registry.Recorded += Recorded;
        using var unsubscribe = stoppingToken.Register(() => registry.Recorded -= Recorded);
        try { await Task.Delay(FirstWait, _clock, stoppingToken); }
        // recovery: the console is stopping
        catch (OperationCanceledException) { return; }
        while (!stoppingToken.IsCancellationRequested)
        {
            DateTimeOffset? next;
            try { next = await PassAsync(stoppingToken); }
            // recovery: the console is stopping
            catch (OperationCanceledException) { return; }
            var wait = next is { } at ? at - _clock.GetUtcNow() : LongestWait;
            if (wait < TimeSpan.Zero) wait = TimeSpan.Zero;
            if (wait > LongestWait) wait = LongestWait;
            try { await _wake.WaitAsync(wait, stoppingToken); }
            // recovery: the console is stopping
            catch (OperationCanceledException) { return; }
        }
    }
}
