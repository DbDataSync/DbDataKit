using DbDataKit.Connections.Api;

namespace DbDataKit.Connections.Api.Files;

/// <summary>The files connection API's name and version.</summary>
public static class FilesApi
{
    public static ConnectionApiId Id { get; } = new("files", 1);
}

/// <summary>One file or folder of a connection: its path under the connection's root (<c>/</c> separated, starting with <c>/</c>), its name, its size in bytes (0 for a folder), when it last changed, and whether it is a folder.</summary>
public sealed record FileItem(string Path, string Name, long Size, DateTimeOffset Modified, bool IsFolder);

/// <summary>How a move may be made.</summary>
public enum FileMoveMethod
{
    /// <summary>A rename where the store's protocol has one, otherwise a copy and a delete.</summary>
    RenameOrCopy,

    /// <summary>A rename only. On a store with no rename, the move fails and nothing is changed.</summary>
    RenameOnly,

    /// <summary>Always a copy under the new name, then a delete of the old one, even where the store could rename.</summary>
    CopyThenDelete,
}

/// <summary>How a move was made.</summary>
public enum FileMoved
{
    /// <summary>The store renamed the file; its bytes did not move.</summary>
    Renamed,

    /// <summary>The file was copied under the new name, then deleted under the old one.</summary>
    Copied,
}

/// <summary>
/// What the caller of <see cref="IFilesConnection.MoveAsync"/> allows. <see cref="Method"/> is <see cref="FileMoveMethod.RenameOrCopy"/> by default. <see cref="LogCopy"/> says whether a move that had to copy because the store has no rename
/// writes a warning to the connection's log (true by default); a copy the caller asked for with <see cref="FileMoveMethod.CopyThenDelete"/> is not logged.
/// </summary>
public sealed record FileMoveOptions
{
    public FileMoveMethod Method { get; init; } = FileMoveMethod.RenameOrCopy;

    public bool LogCopy { get; init; } = true;
}

/// <summary>
/// A connection to a place that keeps files: an SFTP or FTPS server, a Windows share, an S3 bucket, an Azure Blob container. Every path is under the connection's root, written with <c>/</c>; a path that would leave the root is refused
/// (<see cref="ConnectionApiFailureKind.Permission"/>). A failed call throws <see cref="ConnectionApiException"/>, whose failure says whether trying again can help.
/// </summary>
public interface IFilesConnection : IAsyncDisposable
{
    /// <summary>
    /// The files and folders directly in <paramref name="folder"/>, folders first, then by name. Names that a producer uses while it writes (<c>.part</c>, <c>.tmp</c>, <c>.partial</c>, a trailing <c>~</c> and the like) are left out unless
    /// <paramref name="includeTemporary"/> is true, so a file is listed once it is whole. A connection that cannot list (SCP) fails with <see cref="ConnectionApiFailureKind.Unsupported"/>.
    /// </summary>
    Task<IReadOnlyList<FileItem>> ListAsync(string folder = "/", bool includeTemporary = false, CancellationToken cancellationToken = default);

    /// <summary>The content of a file, to read and dispose. A missing file fails with <see cref="ConnectionApiFailureKind.NotFound"/>.</summary>
    Task<Stream> OpenReadAsync(string path, CancellationToken cancellationToken = default);

    /// <summary>Writes the file, replacing one of that name and making the folders above it. No reader of the connection sees the file under its name until the last byte is written.</summary>
    Task WriteAsync(string path, Stream content, CancellationToken cancellationToken = default);

    /// <summary>
    /// Moves a file to another path of the same connection, replacing a file of that name and making the folders above it. By default the store renames the file where its protocol can (SFTP, SCP, FTPS, a share), and copies then deletes it
    /// where it cannot (S3, Azure Blob), logging that it did; <paramref name="options"/> lets the caller allow only a rename, or ask for a copy and a delete. The file is never seen half written under its new name. A copy that fails part way can
    /// leave the file under both names; it never leaves it under neither. A missing file fails with <see cref="ConnectionApiFailureKind.NotFound"/>; a rename the store cannot make, with <see cref="FileMoveMethod.RenameOnly"/>, fails with
    /// <see cref="ConnectionApiFailureKind.Unsupported"/> and the code <c>no-rename</c>, and nothing is changed. Returns how the file was moved.
    /// </summary>
    Task<FileMoved> MoveAsync(string from, string to, FileMoveOptions? options = null, CancellationToken cancellationToken = default);

    /// <summary>Deletes a file.</summary>
    Task DeleteAsync(string path, CancellationToken cancellationToken = default);
}
