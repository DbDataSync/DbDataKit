namespace DbDataKit.Jobs.Api;

/// <summary>The inbox of a task: what the Runner received for it (webhooks verified and stored), each item handed out once across runners.</summary>
public interface IInbox<T>
{
    /// <summary>The next received item, parsed as <typeparamref name="T"/>, or null when none waits. A body that does not parse becomes a dead letter and the next item is taken. A dry run takes none.</summary>
    Task<IInboxItem<T>?> TakeAsync(CancellationToken ct);
}

/// <summary>One item of the inbox. Complete it or reject it; an item that is neither when the run ends goes back to the inbox and is taken again.</summary>
public interface IInboxItem<out T>
{
    Guid Id { get; }

    /// <summary>Where the item came from (the serving layer's name for the sender).</summary>
    string Source { get; }

    T Value { get; }

    Task CompleteAsync(CancellationToken ct);

    /// <summary>Makes a dead letter of the item (replayable later) and counts a rejected record: the run ends <c>CompletedWithFailures</c>.</summary>
    Task RejectAsync(string reason, CancellationToken ct);
}
