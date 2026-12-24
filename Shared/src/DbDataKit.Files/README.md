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
