namespace DbDataKit.Jobs.Api;

/// <summary>The file ledger of a task: a file whose content arrives twice on one connection is processed once, whatever it is called the second time.</summary>
public interface IFileLedger
{
    /// <summary>A handle for the file, or null when a file with this content hash was already processed on this connection. A dry run claims every file and writes nothing to the ledger.</summary>
    Task<IFileClaim?> ClaimAsync(string connection, string path, long size, DateTimeOffset modified, string hash, CancellationToken ct);
}

/// <summary>A file the job claimed and is processing.</summary>
public interface IFileClaim
{
    string Connection { get; }

    string Path { get; }

    /// <summary>The content hash the file was claimed with.</summary>
    string Hash { get; }

    /// <summary>Marks the file processed, with a word for how it went (<c>done</c> by default). A dry run only says in the run's log what it would have marked.</summary>
    Task CompleteAsync(string outcome = "done", CancellationToken ct = default);
}
