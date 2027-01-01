namespace DbDataKit.Sync.State.Tests;

/// <summary>
/// A clock for the state's time stamps that a test moves forward instead of sleeping. It starts at the real time and moves on by one microsecond at each
/// read, so two stamps never coincide, as on a real clock; <see cref="Advance"/> puts the gap a test means between two writes.
/// </summary>
internal sealed class SteppingClock : TimeProvider
{
    private static readonly TimeSpan Step = TimeSpan.FromTicks(10);
    private readonly Lock _gate = new();
    private DateTimeOffset _now = DateTimeOffset.UtcNow;

    public override DateTimeOffset GetUtcNow()
    {
        lock (_gate) return _now += Step;
    }

    /// <summary>Moves the clock on by <paramref name="by"/>: the time between two writes that a test would otherwise wait for.</summary>
    public void Advance(TimeSpan by)
    {
        lock (_gate) _now += by;
    }
}
