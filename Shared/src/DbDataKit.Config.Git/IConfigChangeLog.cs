namespace DbDataKit.Config.Git;

/// <summary>
/// Where a server records a change it made to its configuration files: who made it, what it says and which files. A git repository of the server's
/// own (<see cref="GitCommitService"/>) commits it; a local copy of the console's configuration (<see cref="LocalConfigCopy"/>) keeps it until the
/// console takes it into the central repository.
/// </summary>
public interface IConfigChangeLog
{
    /// <summary>
    /// Records a change to <paramref name="absoluteFilePaths"/> (each a file or a folder, written or deleted) with <paramref name="message"/>, in the
    /// name of <paramref name="author"/>. The id of what was recorded, or null when nothing changed.
    /// </summary>
    string? CommitChanges(IReadOnlyCollection<string> absoluteFilePaths, string message, GitAuthor author);
}
