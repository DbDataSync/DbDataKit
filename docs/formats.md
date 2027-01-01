# File formats
<!-- reviewed: 2026-11-20 -->

Each service reads versioned files: files a person edits (`task.yaml`, a model, a connection, a manifest) and published definitions. This page says
which versions are read, which files are refused, and what is written.

## Upgrading

**The suite is still making breaking changes.** A new release may not read the files an earlier release wrote. To upgrade, set the install up again.
A service that finds a file it cannot read refuses to start, or to load that file, and the message names the file.

**Once breaking changes stop**, an upgrade installs the new release over the old one. Each service reads the files the previous release wrote (see
"Which versions are read"), and the next save writes the current version.

Your own data, such as your databases and DuckDB files, is never changed by an upgrade.

## Which versions are read

Each kind of file has a current version and a previous version, listed in `docs/formats.json`.

- **A file from the previous version up to the current version loads as it is.** The previous version is the current version minus one, unless the
  kind's entry in `docs/formats.json` lists an older one.
- **An older file is read as written.** If someone adds a version 2 section to a version 1 file by hand, the service does not check for it.
- **A file older than the previous version is refused.** The message says what changed and what to do.
- **A file newer than the current version is refused.** The message says to update the service. A service that knows only version 1 refuses a
  version 2 file.

## What is written

- **Every save writes the current version.** A file loaded as version 1 is saved as version 2, whichever service saves it.
- **A publish sends the current version.** The file is loaded, checked and written out in the current version, and that text is what is published.
  The file on disk keeps the person's comments and layout.
- **A service that reads published definitions reads the current version and the one before.** Upgrade the services that read published definitions
  before the ones that publish them.
- **A restore from history writes the commit's files as they were.** The next save writes the current version. A restored file older than the previous
  version is refused when it is loaded, and the message names the file.

Example: Sync's `task.yaml` is at version 2, which adds the optional `checks:` section. A replication whose files say `schemaVersion: 1` loads
unchanged. The first save in the Workspace writes `schemaVersion: 2`. A publish to a Runner sends version 2, whether or not the file was saved.

## Rules for a new file format

These rules hold for every new file format. A format keeps them in all its later versions, so a reader can tell which format and version a file
is before reading the rest.

- **The first key is `schema: name/N`.** `name` is the format's name in lower-case letters, digits and hyphens, and `N` its version.
- **`kind:` says what something is.** `type:` is used only for data types.
- **Keys are written in `snake_case`.** A key that is a name the author chose, such as a channel's or a connection's, is written as the name is.
- **Entries that need unique names:**
  - Their order does not matter: the names are the keys of the section. Every key directly under the section is then a name, and every key
    inside an entry is a fixed property. `default` and `"*"` are allowed as ordinary entries.
  - Their order matters: the section is a list, and each entry has `name:`.
- **A key is written once** in a mapping. A file with a repeated key is an error.
- **A reference says what kind of thing it points at**, by its key (`connection: warehouse`) or in its value as `kind:name` or
  `kind:name@version`. Where one file introduces names in a section and another file refers to them, both call the section by the same name.

```yaml
schema: lifecycle/1
channels:              # the names are the keys
  dev:
    kind: development  # what the channel is
    may_read: [test]
  prod:
    kind: production
```

### Adding a format

Add the format's entry to `docs/formats.json` with an example file of it, and list the sections whose keys are names:

```json
{ "id": "lifecycle", "current": 1, "previous": 1, "status": "open",
  "example": "Shared/tests/Lifecycle.Tests/example.yaml", "name_keys": ["channels"],
  "version_source": { "file": "...", "pattern": "..." }, "files": [{ "path": "...", "sha256": null }] }
```

- `example` is a YAML or JSON file of the current version. Use every section of the format in it, because `scripts/check_formats.py` checks only
  what the example holds. The YAML example writes anchors and aliases out.
- `name_keys` holds dotted paths. `*` stands for any one name: `parts.*.connections` is the `connections` section of every entry of `parts`. A list
  adds nothing to a path.
- A format that is no document, such as a wire protocol, has `"no_example": "why"` instead of `example`.

`scripts/check_formats.py` fails, naming the file and the rule, when the example does not start with `schema: name/N` of the current version, has a
key that is not `snake_case`, or writes a key twice. The other rules are checked in review.

`scripts/format_rules_baseline.txt` lists the formats that were there before these rules and how each differs from them. The check does not fail on
them. A format that is changed to keep the rules gets an `example` and loses its line.
