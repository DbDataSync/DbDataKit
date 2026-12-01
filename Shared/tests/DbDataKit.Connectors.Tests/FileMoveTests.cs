using DbDataKit.Connections.Api;
using DbDataKit.Connections.Api.Files;
using DbDataKit.Connections.Files;
using Microsoft.Extensions.Logging;

namespace DbDataKit.Connectors.Tests;

/// <summary>
/// How a move is made, over a folder: a store that renames renames by default, a store with no rename copies and deletes and says so in the log, and the caller's options allow only a rename, ask for a copy and a delete, or keep the
/// copy out of the log.
/// </summary>
public sealed class FileMoveTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("dbdatakit-file-move-").FullName;
    private readonly KeptLog _log = new();

    public void Dispose() => Support.DeleteFolder(_root);

    /// <summary>A store that renames and counts the renames.</summary>
    private sealed class CountingStore(PathFileStore inner) : IRenamingFileStore
    {
        public int Renames { get; private set; }

        public Task<IReadOnlyList<FileEntry>> ListAsync(string folder = "/", bool includeTemporary = false, CancellationToken ct = default) => inner.ListAsync(folder, includeTemporary, ct);
        public Task<Stream> OpenReadAsync(string path, CancellationToken ct = default) => inner.OpenReadAsync(path, ct);
        public Task WriteAsync(string path, Stream content, CancellationToken ct = default) => inner.WriteAsync(path, content, ct);
        public Task DeleteAsync(string path, CancellationToken ct = default) => inner.DeleteAsync(path, ct);

        public Task RenameAsync(string from, string to, CancellationToken ct = default)
        {
            Renames++;
            return inner.RenameAsync(from, to, ct);
        }

        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }

    /// <summary>A store with no rename, as an object store is.</summary>
    private sealed class NoRenameStore(PathFileStore inner) : IFileStore
    {
        public Task<IReadOnlyList<FileEntry>> ListAsync(string folder = "/", bool includeTemporary = false, CancellationToken ct = default) => inner.ListAsync(folder, includeTemporary, ct);
        public Task<Stream> OpenReadAsync(string path, CancellationToken ct = default) => inner.OpenReadAsync(path, ct);
        public Task WriteAsync(string path, Stream content, CancellationToken ct = default) => inner.WriteAsync(path, content, ct);
        public Task DeleteAsync(string path, CancellationToken ct = default) => inner.DeleteAsync(path, ct);
        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }

    /// <summary>A log that keeps what is written to it.</summary>
    private sealed class KeptLog : ILogger
    {
        public List<(LogLevel Level, string Text)> Lines { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Lines.Add((logLevel, formatter(state, exception)));
    }

    private FileConnectorOptions Options => new() { Log = _log };

    private async Task<IFilesConnection> WithFileAsync(IFileStore store)
    {
        var files = FileConnector.Over(store, "supplier-drop", Options);
        await files.WriteAsync("/inbox/orders.csv", Support.Bytes("id\n1\n"));
        return files;
    }

    private async Task AssertMovedAsync(IFilesConnection files)
    {
        Assert.Equal("id\n1\n", await Support.TextAsync(await files.OpenReadAsync("/archive/orders.csv")));
        Assert.Equal(ConnectionApiFailureKind.NotFound, (await Assert.ThrowsAsync<ConnectionApiException>(() => files.OpenReadAsync("/inbox/orders.csv"))).Failure.Kind);
    }

    [Fact]
    public async Task A_store_that_renames_renames_by_default_and_logs_nothing()
    {
        var store = new CountingStore(new PathFileStore(_root));
        await using var files = await WithFileAsync(store);
        Assert.Equal(FileMoved.Renamed, await files.MoveAsync("/inbox/orders.csv", "/archive/orders.csv"));
        await AssertMovedAsync(files);
        Assert.Equal(1, store.Renames);
        Assert.Empty(_log.Lines);
    }

    [Fact]
    public async Task A_store_with_no_rename_copies_and_deletes_by_default_and_says_so_in_the_log()
    {
        await using var files = await WithFileAsync(new NoRenameStore(new PathFileStore(_root)));
        Assert.Equal(FileMoved.Copied, await files.MoveAsync("/inbox/orders.csv", "/archive/orders.csv"));
        await AssertMovedAsync(files);
        var (level, text) = Assert.Single(_log.Lines);
        Assert.Equal(LogLevel.Warning, level);
        Assert.Contains("supplier-drop", text, StringComparison.Ordinal);
        Assert.Contains("copy and a delete", text, StringComparison.Ordinal);
        Assert.DoesNotContain("orders.csv", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_caller_can_keep_the_copy_out_of_the_log()
    {
        await using var files = await WithFileAsync(new NoRenameStore(new PathFileStore(_root)));
        Assert.Equal(FileMoved.Copied, await files.MoveAsync("/inbox/orders.csv", "/archive/orders.csv", new FileMoveOptions { LogCopy = false }));
        await AssertMovedAsync(files);
        Assert.Empty(_log.Lines);
    }

    [Fact]
    public async Task A_move_that_allows_only_a_rename_is_refused_on_a_store_with_no_rename_and_changes_nothing()
    {
        await using var files = await WithFileAsync(new NoRenameStore(new PathFileStore(_root)));
        var refused = await Assert.ThrowsAsync<ConnectionApiException>(() => files.MoveAsync("/inbox/orders.csv", "/archive/orders.csv", new FileMoveOptions { Method = FileMoveMethod.RenameOnly }));
        Assert.Equal((ConnectionApiFailureKind.Unsupported, "no-rename", false), (refused.Failure.Kind, refused.Failure.Code, refused.Failure.IsTemporary));
        Assert.Contains("supplier-drop", refused.Message, StringComparison.Ordinal);
        Assert.Equal("id\n1\n", await Support.TextAsync(await files.OpenReadAsync("/inbox/orders.csv")));
        Assert.False(Directory.Exists(Path.Combine(_root, "archive")));
        Assert.Empty(_log.Lines);
    }

    [Fact]
    public async Task A_move_that_allows_only_a_rename_renames_on_a_store_that_can()
    {
        var store = new CountingStore(new PathFileStore(_root));
        await using var files = await WithFileAsync(store);
        Assert.Equal(FileMoved.Renamed, await files.MoveAsync("/inbox/orders.csv", "/archive/orders.csv", new FileMoveOptions { Method = FileMoveMethod.RenameOnly }));
        await AssertMovedAsync(files);
        Assert.Equal(1, store.Renames);
    }

    [Fact]
    public async Task A_caller_can_require_a_copy_and_a_delete_on_a_store_that_renames_and_it_is_not_logged()
    {
        var store = new CountingStore(new PathFileStore(_root));
        await using var files = await WithFileAsync(store);
        Assert.Equal(FileMoved.Copied, await files.MoveAsync("/inbox/orders.csv", "/archive/orders.csv", new FileMoveOptions { Method = FileMoveMethod.CopyThenDelete }));
        await AssertMovedAsync(files);
        Assert.Equal(0, store.Renames);
        Assert.Empty(_log.Lines);
    }

    [Fact]
    public async Task A_rename_replaces_a_file_of_the_new_name_and_a_missing_file_leaves_it_as_it_was()
    {
        await using var files = await WithFileAsync(new PathFileStore(_root));
        await files.WriteAsync("/archive/orders.csv", Support.Bytes("old"));
        Assert.Equal(FileMoved.Renamed, await files.MoveAsync("/inbox/orders.csv", "/archive/orders.csv"));
        await AssertMovedAsync(files);

        var missing = await Assert.ThrowsAsync<ConnectionApiException>(() => files.MoveAsync("/inbox/orders.csv", "/archive/orders.csv"));
        Assert.Equal(ConnectionApiFailureKind.NotFound, missing.Failure.Kind);
        Assert.Equal("id\n1\n", await Support.TextAsync(await files.OpenReadAsync("/archive/orders.csv")));
    }
}
