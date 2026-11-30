# DbDataKit.Connections.Api.Files

The files connection API, version 1 (`files/1`): `IFilesConnection`, for a place that keeps files. The shipped connectors open it for SFTP, SCP,
FTPS, SMB, S3 and Azure Blob connections (`DbDataKit.Connectors`).

| Call | What it does |
| --- | --- |
| `ListAsync(folder, includeTemporary)` | The files and folders directly in a folder, folders first, then by name. A producer's file that is still being written (`.part`, `.tmp`, `.partial`, a trailing `~` and the like) is left out unless `includeTemporary` is true. |
| `OpenReadAsync(path)` | The content of a file as a stream. |
| `WriteAsync(path, content)` | Writes the file, replacing one of that name and making the folders above it. A reader sees the file under its name only when it is whole. |
| `MoveAsync(from, to)` | Moves a file to another path of the same connection, replacing a file of that name. The file is never seen half written under its new name. |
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

A move that fails part way can leave the file under both names. It never leaves it under neither. Running the move again finishes it.
