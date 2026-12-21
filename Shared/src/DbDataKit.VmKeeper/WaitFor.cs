namespace DbDataKit.VmKeeper;

/// <summary>
/// Waits for something that is not there yet at the start of Windows: Hyper-V's management service answers its first queries some seconds after the
/// keeper's own service, which starts with the machine.
/// </summary>
public static class WaitFor
{
    /// <summary>
    /// The value of <paramref name="look"/> once it is not null, asking again every <paramref name="every"/> until <paramref name="within"/> has passed.
    /// A look that throws counts as not there yet, and the last one's exception is the inner exception of the failure when the time is out.
    /// </summary>
    /// <exception cref="VmKeeperException">Nothing came within the time, with <paramref name="what"/> and the time in the message.</exception>
    public static T Value<T>(Func<T?> look, string what, TimeSpan within, TimeSpan every, TimeProvider? clock = null, Action<TimeSpan>? pause = null) where T : class
    {
        clock ??= TimeProvider.System;
        pause ??= Thread.Sleep;
        var until = clock.GetUtcNow() + within;
        Exception? last = null;
        while (true)
        {
            try
            {
                if (look() is { } found) return found;
                last = null;
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                last = e;
            }
            if (clock.GetUtcNow() >= until)
                {
                var message = $"{what} did not answer within {within.TotalSeconds:0} s.";
                throw last is null ? new VmKeeperException(message) : new VmKeeperException(message, last);
            }
            pause(every);
        }
    }
}
