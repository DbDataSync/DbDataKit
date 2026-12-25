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

`ArchiveUnpacker.Unpack(archive, kind, folder, limits, select)` unpacks an archive that nobody vouched for into plain files of one folder. It reads
`.zip`, `.tar`, `.tar.gz`, `.tar.xz`, `.tar.zst` and `.deb` files; xz and zstd are read with the SharpCompress package.
An entry with an absolute path or a `..` part, a link to a file outside the archive or to a folder, and a device or a pipe throw
`ArchiveRefusedException`, naming the entry. A link to a file of the archive becomes a copy of that file. The bytes are counted as they are written,
so an archive stops at `UnpackLimits.MaxBytes` whatever sizes it claims. A zip file is checked whole before its first file is written: its entry
count, every name, every entry's kind and the sizes it declares. On Linux and macOS a file keeps the permission bits the archive gives it, so a
program keeps its execute bit; the set-user and set-group bits and write for the group and others are dropped, and the owner can always read and
write it. A copy that stands for a link gets the bits of the file it names. `ArchiveUnpacker.Detect(file)` tells the kind by the file's first bytes, never
by its name, so a file named by its hash (the updater's `<sha256>.bin`) is read right:

| Kind | First bytes |
| --- | --- |
| `.zip` | `PK` |
| `.tar.gz` | `0x1F 0x8B` |
| `.tar.xz` | `0xFD 0x37 0x7A 0x58 0x5A 0x00` |
| `.tar.zst` | `0x28 0xB5 0x2F 0xFD` |
| `.deb` | `!<arch>` and a new line (an `ar` file) |
| `.tar` | `ustar` at byte 257 |

A `.deb` file is a Debian package. Only its `data.tar` member is unpacked, the package's files, read as a `.tar`, `.tar.gz`, `.tar.xz` or `.tar.zst` file
(told by its own first bytes), with the same checks and limits. Its `control.tar` (the package's description and its maintainer scripts) is skipped,
and nothing in the package runs. A package's files are installed at the system's root, so a link in a `.deb` whose target is absolute
(`/usr/lib/x86_64-linux-gnu/libfontconfig.so.1.12.1`) names a file of the package from its root; in any other kind an absolute target is refused. A
link reaches only files of its own archive: a link to a file of another package is refused, even when that package is unpacked beside it. Nothing
reads a package's dependencies: whoever names the `.deb` names each package it needs too.

The optional `select` takes an entry's name as the archive writes it and returns the name to unpack it under, or null to skip the entry. The
name it returns is checked as any entry's name is, so a name it decodes cannot leave the folder. An entry it skips is counted but not checked:
nothing of it is written. A `.nupkg` file's names are URL-encoded and decoded
this way, and the DuckDB engine's archive gives up its one library and nothing else.

These callers use it:

- the package build's downloaded dependencies (`DownloadedDependencies` of `DbDataKit.Runner.Packaging`), which the Workspace runs and
  `dbdatakit-runner package build` runs, and which unpacks only the entries of a dependency's `source_path` when it has one;
- the updater, which unpacks a verified release (`DbDataKit.Update.Service`) and reports a refusal as `UnsafeArchive`, and the release tool,
  which gives each artifact of a release its kind by `Detect` (`ManifestBuilder` of `DbDataKit.Update`);
- the Gateway's install of the export component (`ExportInstaller`), a zip file;
- the NuGet package cache of scripts and libraries (`PackageStore` of `DbDataKit.Scripting`), which unpacks a `.nupkg` and skips its packaging
  files (`_rels/`, `package/`, `[Content_Types].xml`);
- the DuckDB engine of a Sync library (`DuckDbEngine` of `DbDataKit.Sync.Libraries`), which takes `libduckdb.so` (or the engine of another
  platform) out of DuckDB's release archive.

Two other places read tar files and are not unpackers of this kind. `HostShareArchive` (`DbDataKit.Host`) copies a tar stream into another tar stream
for `tar -x` in a share's volume: it writes no files itself. `HostRunProtocol.ExtractAsync` (`DbDataKit.Sandbox`) writes the files a sandboxed run
returns into the caller's folder as they arrive over a socket. It adds them to a folder that already holds files, and skips a link where this class
refuses one.

```csharp
var deb = "libfontconfig1_2.15.0-1.1ubuntu2_amd64.deb"; // Ubuntu 24.04's
var kind = ArchiveUnpacker.Detect(deb); // ArchiveKind.Deb
var files = ArchiveUnpacker.Unpack(deb, kind!.Value, "unpacked", new UnpackLimits(MaxBytes: 1L << 30),
    entry => entry.TrimStart('.', '/').StartsWith("usr/lib/x86_64-linux-gnu/", StringComparison.Ordinal) ? entry : null);
// files: "usr/lib/x86_64-linux-gnu/libfontconfig.so.1" (a copy of the file the link names), "usr/lib/x86_64-linux-gnu/libfontconfig.so.1.12.1"
// (relative, with '/'). Without the select, the package's link from usr/share/doc/libfontconfig1/changelog.Debian.gz to a file of the package
// fontconfig-config is refused, because the archive does not hold that file.
```
