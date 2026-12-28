namespace DbDataKit.Host;

/// <summary>The daily copies the host keeps in folders of the machine: the signer's records and each zone's vault snapshots.</summary>
public static class HostDailyCopies
{
    /// <summary>How many copies a folder keeps, the newest.</summary>
    public const int Kept = 14;
}
