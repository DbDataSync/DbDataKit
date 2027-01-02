namespace DbDataKit.Hosting.Startup;

/// <summary>
/// The names of the suite's backup set every part reaches: the file the console keeps it in and copies into each server's configuration folder, and
/// where the host service mounts a service's part of it. The file is read by <c>BackupSet</c> (<c>DbDataKit.State.Engines</c>).
/// Design: docs/backup-and-recovery.md#the-backup-set
/// </summary>
public static class BackupSetNames
{
    /// <summary>The file of the set, in the console's configuration repository and in each server's copy of its configuration folder.</summary>
    public const string FileName = "backup.yml";

    /// <summary>Where the host service mounts the service's part of the set in its container.</summary>
    public const string ContainerFolder = "/backup";

    /// <summary>The variable the host service sets in each service's container: the folder it mounts there.</summary>
    public const string FolderVariable = "DBDATAKIT_BACKUP";
}
