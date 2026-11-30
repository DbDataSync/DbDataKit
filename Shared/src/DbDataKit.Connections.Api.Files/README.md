# DbDataKit.Connections.Api.Files

The files connection API, version 1 (`files/1`): `IFilesConnection`, for a place that keeps files. The shipped connectors open it for SFTP, SCP,
FTPS, SMB, S3 and Azure Blob connections (`DbDataKit.Connectors`).

| Call | What it does |
| --- | --- |
| `ListAsync(folder, includeTemporary)` | The files and folders directly in a folder, folders first, then by name. A producer's file that is still being written (`.part`, `.tmp`, `.partial`, a trailing `~` and the like) is left out unless `includeTemporary` is true. |
| `OpenReadAsync(path)` | The content of a file as a stream. |
| `WriteAsync(path, content)` | Writes the file, replacing one of that name and making the folders above it. A reader sees the file under its name only when it is whole. |
| `MoveAsync(from, to, options)` | Moves a file to another path of the same connection, replacing a file of that name, and returns how it moved it (`Renamed` or `Copied`). The file is never seen half written under its new name. |
| `DeleteAsync(path)` | Deletes a file. |

Every path is under the connection's root and is written with `/`. A path that would leave the root, such as `/../etc/passwd`, fails with
`Permission`. A missing file fails with `NotFound`. A connection that cannot list, such as SCP, fails a list with `Unsupported`.

Example: a job moves each new order file to its archive once it has read it.

```csharp
foreach (var file in await inbox.ListAsync("/orders"))
{
    if (file.IsFolder) continue;
    await using (var content = await inbox.OpenReadAsync(file.Path)) { /* read the orders */ }
    await inbox.MoveAsync(file.Path, "/archive/" + file.Name);
}
```

## How a move is made

The store renames the file where its protocol can: SFTP, SCP, FTPS and an SMB share. A rename keeps the file's bytes where they are, so a 2 GB file
moves in one round trip. S3 and Azure Blob have no rename, so there the connector copies the file under its new name and then deletes the old one.
A copy reads and writes the whole file once.

`FileMoveOptions.Method` lets the caller choose:

- `RenameOrCopy`, the default: a rename where the store has one, otherwise a copy and a delete. When the move has to copy, the connector writes a
  warning to the connection's log, naming the connection and the kind of store.
- `RenameOnly`: a rename only. On S3 or Azure Blob the move fails with `Unsupported` and the code `no-rename`, and nothing is changed. Use it
  when a copy of a large file would cost too much, or when a reader must never see the file under both names.
- `CopyThenDelete`: always a copy and a delete, even where the store could rename. Nothing is logged, because the caller asked for it.

`FileMoveOptions.LogCopy` set to `false` keeps a default move's copy out of the log, for a job that moves many small files to an object store and
expects to copy.

```csharp
// an archive on S3: copying is expected, so it is not logged
await archive.MoveAsync(file.Path, "/done/" + file.Name, new FileMoveOptions { LogCopy = false });

// a 2 GB file on SFTP: a copy would read and write it all, so only a rename is allowed
await inbox.MoveAsync("/inbox/orders.csv", "/archive/orders.csv", new FileMoveOptions { Method = FileMoveMethod.RenameOnly });
```

A copy that fails part way can leave the file under both names. It never leaves it under neither. Running the move again finishes it.
