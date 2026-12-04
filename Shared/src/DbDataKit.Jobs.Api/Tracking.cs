namespace DbDataKit.Jobs.Api;

/// <summary>
/// A named append-only table of one side (Build's <c>migration_log</c> is one): what columns it has, the <b>ordering key</b> that only grows (an id, or a time as UTC ticks) and the <b>row key</b> that is the row's own identity.
/// Rows are read as "added after a position"; the position is the pair (ordering value, row key), so rows that share an ordering value (the same timestamp) are neither skipped nor read twice.
/// </summary>
public sealed record TrackingStream
{
    public TrackingStream(string name, IReadOnlyList<string> columns, string orderingKey, string rowKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(orderingKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(rowKey);
        ArgumentNullException.ThrowIfNull(columns);
        if (!columns.Contains(orderingKey)) throw new ArgumentException($"The stream '{name}' names '{orderingKey}' as its ordering key, which is not one of its columns.", nameof(orderingKey));
        if (!columns.Contains(rowKey)) throw new ArgumentException($"The stream '{name}' names '{rowKey}' as its row key, which is not one of its columns.", nameof(rowKey));
        Name = name;
        Columns = [.. columns];
        OrderingKey = orderingKey;
        RowKey = rowKey;
    }

    public string Name { get; }

    public IReadOnlyList<string> Columns { get; }

    /// <summary>The column whose value only grows (an id or a time as ticks).</summary>
    public string OrderingKey { get; }

    /// <summary>The column that identifies a row (what an idempotent write is keyed by).</summary>
    public string RowKey { get; }
}

/// <summary>One row of a stream as it travels: its key, its ordering value and the whole row as a document (text, not JSON-typed: the follower never looks inside).</summary>
public sealed record TrackingRow(string Key, long Order, string Document);

/// <summary>Where in a stream: the ordering value and the row key. Equality is the way two sides are compared; only the ordering value says "behind" or "ahead".</summary>
public sealed record TrackingPosition(long Order, string Key);

/// <summary>A connection and stream whose two sides part.</summary>
/// <param name="Common">The last position both sides agree on (null: they share nothing), the point where they part.</param>
public sealed record TrackingDivergence(
    long Id, string Identity, string Stream, string Status, string Reason, TrackingPosition? Common, TrackingPosition? PrimaryHigh, TrackingPosition? CopyHigh,
    DateTimeOffset DivergedAt, DateTimeOffset? ResolvedAt, string? ResolvedBy)
{
    public const string Diverged = "diverged";
    public const string Archived = "archived";
    public const string Reset = "reset";

    public bool IsOpen => Status == Diverged;
}

/// <summary>What a remote copy holds of one stream and identity: the follower's checkpoint with its version, and the open divergence, if any.</summary>
public sealed record TrackingCopyState(TrackingPosition? Position, long Version, TrackingDivergence? Open);

/// <summary>
/// The copy side of a follower that runs in another process than the state it copies into: a Runner task copies Build's tracking into the Runner's state through the runner protocol. The
/// rows and the checkpoint move in <b>one transaction</b> where the state is (<see cref="WriteAdvanceAsync"/>), which is why the follower's checkpoint is not asked for and moved by the follower itself.
/// </summary>
public interface IRemoteTrackingCopy
{
    /// <summary>The checkpoint of the stream for this identity, and the open divergence.</summary>
    Task<TrackingCopyState> StateAsync(string identity, string stream, CancellationToken cancellationToken);

    /// <summary>Writes the rows (idempotently) and moves the checkpoint to the last one, in one transaction, when the checkpoint is still at <paramref name="expectedVersion"/>; false when it moved (nothing is written).</summary>
    Task<bool> WriteAdvanceAsync(string identity, TrackingStream stream, IReadOnlyList<TrackingRow> rows, long expectedVersion, CancellationToken cancellationToken);

    /// <summary>The positions of the newest <paramref name="count"/> rows of the copy, oldest first.</summary>
    Task<IReadOnlyList<TrackingPosition>> TailAsync(string identity, TrackingStream stream, int count, CancellationToken cancellationToken);

    /// <summary>Marks the stream diverged (the open one, when there already is one, is returned unchanged).</summary>
    Task<TrackingDivergence> MarkDivergenceAsync(string identity, string stream, string reason, TrackingPosition? common, TrackingPosition? primaryHigh, TrackingPosition? copyHigh, CancellationToken cancellationToken);

    /// <summary>Rewrites rows that are already in the copy (a row that changed since it was copied), without moving the checkpoint.</summary>
    Task RewriteAsync(string identity, string stream, IReadOnlyList<TrackingRow> rows, CancellationToken cancellationToken);

    /// <summary>The copy's own rows of a stream after a position, in order (what a snapshot is rebuilt from).</summary>
    Task<IReadOnlyList<TrackingRow>> ReadAsync(string identity, string stream, TrackingPosition? after, int limit, CancellationToken cancellationToken);

    /// <summary>The newest rows of an updated stream that the copy holds as unsettled, with the hash each had when copied.</summary>
    Task<IReadOnlyList<(string Key, string Hash)>> UnsettledAsync(string identity, string stream, int limit, CancellationToken cancellationToken);

    /// <summary>Replaces every live row of a snapshot table of the identity, in one transaction where the copy is.</summary>
    Task<int> ReplaceSnapshotAsync(string identity, string table, IReadOnlyList<TrackingRow> rows, CancellationToken cancellationToken);
}
