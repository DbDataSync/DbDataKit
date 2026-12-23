namespace DbDataKit.Failures;

/// <summary>Where a process keeps the detail of its failures, by id.</summary>
public interface IFailureDetails
{
    /// <summary>Keeps the detail; the newest are kept when the store is full.</summary>
    void Keep(FailureDetail detail);

    /// <summary>The detail with this id, or null when it is not kept (an unknown id, or one the store has let go).</summary>
    FailureDetail? Find(string id);

    /// <summary>The newest details, newest first, at most <paramref name="count"/>.</summary>
    IReadOnlyList<FailureDetail> Recent(int count);
}

/// <summary>
/// The failures of a process, in memory, the newest <see cref="Capacity"/> of them. A detail lives as long as the process: the log line written
/// beside it (with the same id) is what outlives a restart.
/// </summary>
public sealed class FailureDetailStore(int capacity = FailureDetailStore.DefaultCapacity) : IFailureDetails
{
    /// <summary>How many failures a process keeps by default.</summary>
    public const int DefaultCapacity = 1000;

    private readonly object _gate = new();
    private readonly LinkedList<FailureDetail> _order = new();
    private readonly Dictionary<string, LinkedListNode<FailureDetail>> _byId = new(StringComparer.Ordinal);

    public int Capacity { get; } = capacity > 0 ? capacity : throw new ArgumentOutOfRangeException(nameof(capacity), capacity, "A store keeps at least one failure.");

    public void Keep(FailureDetail detail)
    {
        ArgumentNullException.ThrowIfNull(detail);
        lock (_gate)
        {
            if (_byId.Remove(detail.Id, out var old)) _order.Remove(old);
            _byId[detail.Id] = _order.AddFirst(detail);
            while (_order.Count > Capacity)
            {
                _byId.Remove(_order.Last!.Value.Id);
                _order.RemoveLast();
            }
        }
    }

    public FailureDetail? Find(string id)
    {
        lock (_gate) return _byId.TryGetValue(id, out var node) ? node.Value : null;
    }

    public IReadOnlyList<FailureDetail> Recent(int count)
    {
        lock (_gate) return [.. _order.Take(Math.Max(0, count))];
    }
}
