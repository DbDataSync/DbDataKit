namespace DbDataKit.Failures;

/// <summary>Where a service keeps the detail of its failures, by id: its log (<c>DbDataKit.Logs</c>), and for a Runner the runs' details in its state as well.</summary>
public interface IFailureDetails
{
    /// <summary>Keeps the detail.</summary>
    void Keep(FailureDetail detail);

    /// <summary>The detail with this id, or null when it is not kept (an unknown id, or one older than what the service keeps).</summary>
    FailureDetail? Find(string id);

    /// <summary>The newest details, newest first, at most <paramref name="count"/>.</summary>
    IReadOnlyList<FailureDetail> Recent(int count);
}
