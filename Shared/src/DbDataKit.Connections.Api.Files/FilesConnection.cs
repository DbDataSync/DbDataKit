using DbDataKit.Connections.Api;

namespace DbDataKit.Connections.Api.Files;

/// <summary>The files connection API's name and version.</summary>
public static class FilesApi
{
    public static ConnectionApiId Id { get; } = new("files", 1);
}

/// <summary>One file or folder of a connection: its path under the connection's root (<c>/</c> separated, starting with <c>/</c>), its name, its size in bytes (0 for a folder), when it last changed, and whether it is a folder.</summary>
public sealed record FileItem(string Path, string Name, long Size, DateTimeOffset Modified, bool IsFolder);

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
    /// Moves a file to another path of the same connection, replacing a file of that name. The file is never seen half written under its new name. A failure part way can leave the file under both names; it never leaves it under neither.
    /// A missing file fails with <see cref="ConnectionApiFailureKind.NotFound"/>.
    /// </summary>
    Task MoveAsync(string from, string to, CancellationToken cancellationToken = default);

    /// <summary>Deletes a file.</summary>
    Task DeleteAsync(string path, CancellationToken cancellationToken = default);
}
