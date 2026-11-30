using DbDataKit.Connections.Api;
using DbDataKit.Connections.Api.Files;
using DbDataKit.Connections.Files;
using DbDataKit.Secrets;
using Microsoft.Extensions.Logging;

namespace DbDataKit.Connectors;

/// <summary>What a caller can give a files connection: the log a move writes to when it had to copy because the store has no rename. With none, nothing is logged.</summary>
public sealed record FileConnectorOptions
{
    public ILogger? Log { get; init; }
}

/// <summary>The files connection API over the suite's file stores (<see cref="FileStores"/>): SFTP, SCP, FTPS, SMB, S3 and Azure Blob, and <see cref="PathFileStore"/> over a folder.</summary>
public static class FileConnector
{
    /// <summary>Opens the store of a connection of a file kind and signs in. A failure to connect or sign in throws <see cref="ConnectionApiException"/>: a refused host key or certificate is <see cref="ConnectionApiFailureKind.Tls"/>, an unset secret a rejected login.</summary>
    public static async Task<IFilesConnection> OpenAsync(ConnectionDefinition definition, ISecretResolver secrets, FileConnectorOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (!ConnectionKinds.IsFileStore(definition.KindName))
            throw ApiFailures.Refused(ConnectionApiFailureKind.Unsupported, "not-a-file-connection", $"The connection `{definition.Name}` is of kind `{definition.KindName}`, which is not a kind that keeps files.");
        try { return new FilesConnection(await FileStores.OpenAsync(definition, secrets, cancellationToken).ConfigureAwait(false), definition.Name, definition.KindName, options ?? new FileConnectorOptions()); }
        catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            throw Classified(e, cancellationToken);
        }
    }

    /// <summary>The files connection API over a store already open; the connection disposes it. <paramref name="name"/> is what the log calls the connection.</summary>
    public static IFilesConnection Over(IFileStore store, string? name = null, FileConnectorOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        return new FilesConnection(store, name ?? "files", store.GetType().Name, options ?? new FileConnectorOptions());
    }

    private static readonly Action<ILogger, string, string, Exception?> MovedByCopy = LoggerMessage.Define<string, string>(LogLevel.Warning, new EventId(1, "FileMovedByCopy"),
        "A move on the connection {Connection} was made by a copy and a delete, because a {Kind} store has no rename. The file was read and written once in full; a failure between the two steps leaves it under both names.");

    internal static ConnectionApiException Classified(Exception e, CancellationToken caller) =>
        e as ConnectionApiException ?? ApiFailures.Exception(FileFailures.Classify(e, caller), e);

    private sealed class FilesConnection(IFileStore store, string name, string kind, FileConnectorOptions options) : IFilesConnection
    {
        public Task<IReadOnlyList<FileItem>> ListAsync(string folder = "/", bool includeTemporary = false, CancellationToken cancellationToken = default) =>
            Call(async () => (IReadOnlyList<FileItem>)[.. (await store.ListAsync(folder, includeTemporary, cancellationToken).ConfigureAwait(false)).Select(e => new FileItem(e.Path, e.Name, e.Size, e.Modified, e.IsDirectory))], cancellationToken);

        public Task<Stream> OpenReadAsync(string path, CancellationToken cancellationToken = default) =>
            Call(async () => (Stream)new ClassifiedStream(await store.OpenReadAsync(path, cancellationToken).ConfigureAwait(false)), cancellationToken);

        public Task WriteAsync(string path, Stream content, CancellationToken cancellationToken = default) =>
            Call(async () => { await store.WriteAsync(path, content, cancellationToken).ConfigureAwait(false); return 0; }, cancellationToken);

        public Task DeleteAsync(string path, CancellationToken cancellationToken = default) =>
            Call(async () => { await store.DeleteAsync(path, cancellationToken).ConfigureAwait(false); return 0; }, cancellationToken);

        /// <summary>
        /// A move renames on a store that can (<see cref="IRenamingFileStore"/>). Otherwise, or when the caller asks for it, it is a copy under the new name followed by a delete of the old one. The copy is a write, so the file appears under its
        /// new name only when it is whole; a failure after the copy leaves it under both names, and a retry of the move finishes it.
        /// </summary>
        public Task<FileMoved> MoveAsync(string from, string to, FileMoveOptions? moveOptions = null, CancellationToken cancellationToken = default) => Call(async () =>
        {
            var how = moveOptions ?? new FileMoveOptions();
            var renaming = how.Method == FileMoveMethod.CopyThenDelete ? null : store as IRenamingFileStore;
            if (renaming is null && how.Method == FileMoveMethod.RenameOnly)
                throw ApiFailures.Refused(ConnectionApiFailureKind.Unsupported, "no-rename", $"The connection `{name}` keeps its files in a {kind} store, which has no rename, and the move allows only a rename. Nothing was changed.");
            if (string.Equals(FileStorePaths.Resolve("/", from), FileStorePaths.Resolve("/", to), StringComparison.Ordinal))
                return renaming is null ? FileMoved.Copied : FileMoved.Renamed;
            if (renaming is not null)
            {
                await renaming.RenameAsync(from, to, cancellationToken).ConfigureAwait(false);
                return FileMoved.Renamed;
            }

            await using (var content = await store.OpenReadAsync(from, cancellationToken).ConfigureAwait(false))
                await store.WriteAsync(to, content, cancellationToken).ConfigureAwait(false);
            await store.DeleteAsync(from, cancellationToken).ConfigureAwait(false);
            if (how.Method == FileMoveMethod.RenameOrCopy && how.LogCopy && options.Log is { } log) MovedByCopy(log, name, kind, null);
            return FileMoved.Copied;
        }, cancellationToken);

        public ValueTask DisposeAsync() => store.DisposeAsync();

        private static async Task<T> Call<T>(Func<Task<T>> call, CancellationToken cancellationToken)
        {
            try { return await call().ConfigureAwait(false); }
            catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                throw Classified(e, cancellationToken);
            }
        }
    }

    /// <summary>A file's content whose read failures are classified like every other call, so a dropped connection part way through a file is a temporary failure the caller can retry.</summary>
    private sealed class ClassifiedStream(Stream inner) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }

        public override int Read(byte[] buffer, int offset, int count)
        {
            try { return inner.Read(buffer, offset, count); }
            catch (Exception e) when (e is not OperationCanceledException) { throw Classified(e, default); }
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            try { return await inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false); }
            catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested) { throw Classified(e, cancellationToken); }
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing) inner.Dispose();
            base.Dispose(disposing);
        }

        public override async ValueTask DisposeAsync()
        {
            await inner.DisposeAsync().ConfigureAwait(false);
            await base.DisposeAsync().ConfigureAwait(false);
        }
    }
}
