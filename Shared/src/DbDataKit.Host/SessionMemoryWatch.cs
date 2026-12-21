namespace DbDataKit.Host;

/// <summary>
/// What a container platform that shares one memory limit among its containers can say of it: wslc limits only the virtual machine, never a
/// container, so one container that fills it makes every object of the session fail. The host reads each container's use and the session's size.
/// Design: docs/host-service.md#memory
/// </summary>
public interface IContainerMemory
{
    /// <summary>The memory all containers share, in bytes.</summary>
    long SessionBytes { get; }

    /// <summary>Each running container's memory in use (by container id), in bytes.</summary>
    Task<IReadOnlyDictionary<string, long>> UsageAsync(CancellationToken cancel);
}

/// <summary>
/// Decides which container to restart before the containers fill the session's memory: when their total is over <see cref="Fraction"/> of the
/// session's memory in <see cref="Samples"/> looks in a row, the container using the most is the one to restart. A look under the limit starts the
/// count again, so a short peak does not restart anything.
/// </summary>
public sealed class SessionMemoryWatch(double fraction = 0.9, int samples = 3)
{
    private int over;

    /// <summary>The share of the session's memory the containers may use together.</summary>
    public double Fraction { get; } = fraction;

    /// <summary>How many looks in a row must be over the limit.</summary>
    public int Samples { get; } = samples;

    /// <summary>Takes one look; answers the id of the container to restart, or null.</summary>
    public string? Look(IReadOnlyDictionary<string, long> usage, long sessionBytes)
    {
        if (usage.Count == 0 || sessionBytes <= 0)
        {
            over = 0;
            return null;
        }
        if (usage.Values.Sum() < sessionBytes * Fraction)
        {
            over = 0;
            return null;
        }
        if (++over < Samples) return null;
        over = 0;
        return usage.MaxBy(u => u.Value).Key;
    }
}
