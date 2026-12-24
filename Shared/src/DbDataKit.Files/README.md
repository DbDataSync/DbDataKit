# DbDataKit.Files

Files on disk kept once by their SHA-256. The Runner's artifact cache and the Workspace's build store use it, so a large file that many versions or
builds carry, such as a 65 MB `libduckdb.so`, takes its space on disk once.

- `FileLinks.TryCreateHardLink(link, existing)` makes another name of a file. It needs no privilege on Linux, macOS or Windows. It returns false,
  with nothing created, when the system refuses: another volume, a file system without links (FAT, exFAT, some network shares) or the limit on the
  links to one file (NTFS 1023, ext4 about 65000). The caller then copies.
- `FileLinks.TryDeleteIgnoringReadOnly(path)` deletes a link on Windows without clearing the read-only attribute, which belongs to the file and so
  to every other link of it.
- `ContentFolder` keeps objects at `<directory>/<first two hex>/<sha256>`. `Adopt(file, sha256)` renames a finished, checked file into place, so a
  partial file never has an object's name. `Keep(folder)` turns every file of a folder into a hard link to the object of its content: new content
  becomes an object, content kept before costs no more disk.

```csharp
var objects = new ContentFolder("/var/lib/dbdatakit-workspace/builds/.objects");
var kept = objects.Keep("/var/lib/dbdatakit-workspace/builds/orders/2f1c.../artifact");
// kept.Stored: files whose content was new; kept.SavedBytes: what the folder no longer takes because the content was kept before
```

A link and its object are one file. Writing through one name changes every folder that links to it, and they share one set of permissions, so keep
a folder only once nothing writes to it. The objects and the folders that link to them must be on one volume. Where a link is refused, the file stays a
copy and everything still works.

`ArchiveUnpacker.Unpack(archive, kind, folder, limits)` unpacks a `.zip` or `.tar.gz` file that nobody vouched for into plain files of one folder.
An entry with an absolute path or a `..` part, a link to a file outside the archive or to a folder, and a device or a pipe throw
`ArchiveRefusedException`, naming the entry. A link to a file of the archive becomes a copy of that file. The bytes are counted as they are written,
so an archive stops at `UnpackLimits.MaxBytes` whatever sizes it claims. A zip file is checked whole before its first file is written: its entry
count, every name, every entry's kind and the sizes it declares. On Linux and macOS a file keeps the permission bits the archive gives it, so a
program keeps its execute bit; the set-user and set-group bits and write for the group and others are dropped, and the owner can always read and
write it. A copy that stands for a link gets the bits of the file it names. `ArchiveUnpacker.Detect(file)` tells a zip file from a gzip stream by
its first bytes, so a file named by its hash (the updater's `<sha256>.bin`) is read right.

Two callers use it: the Runner's downloaded dependencies (`DbDataKit.Runner.Packaging`) and the updater, which unpacks a verified release
(`DbDataKit.Update.Service`, at most 4 GiB) and reports a refusal as `UnsafeArchive`.

```csharp
var files = ArchiveUnpacker.Unpack("fontconfig.tar.gz", ArchiveKind.TarGz, "unpacked", new UnpackLimits(MaxBytes: 1L << 30));
// files: "usr/lib/x86_64-linux-gnu/libfontconfig.so.1", ... (relative, with '/')
```
