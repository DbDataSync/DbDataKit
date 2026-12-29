# DbDataKit.Config.Git

Git for a product's configuration directory: `LocalConfigCopy` and `ConfigCopyApi` (a server's local copy of its configuration folder, `servers/<instance id>/` of the console's configuration repository), `GitCommitService` (auto-commit right after a configuration write reaches disk, so there is no staging step; history, diff and the author of each change), `GitAuthor` (who changed it, and through which console), worktrees and remotes for Build's authoring workspaces (`GitWorktrees`, `GitWorkspaceOperations`, `GitRemote`, `GitPullRequestLink`).

## The layout every product keeps

A server's settings are YAML files in the `config` folder of its data directory:

```
<data>/config/
  server.yaml                   the server's own settings (listen, TLS, state store, secrets, the instance id), schemaVersion
  connections/<name>.yaml       this server's connections (connection/1); the file name is the connection's name
  <product>/                    files that are only the product's (the Gateway's is gateway/auth.yaml)
```

Rules: one strict YAML format for every product (`DbDataKit.Config`); a file in an older format, an `appsettings.json` where `server.yaml` belongs, or a file with no `schemaVersion` is refused with a message that names the file, never converted; secrets are references to the store, which is kept outside the history. The same `connection/1` file is a Sync connection, a Gateway data source and a Build connection, so a console can copy one between servers. Each product's own README has its exact files.

## The local copy

`LocalConfigCopy` is a server's copy of its configuration folder, the folder `servers/<instance id>/` of the console's configuration repository. It manages the files under the roots it is given
(`[""]` for the Gateway's whole `config` folder, `["connections/"]` for a Runner's volume) and keeps `.config-copy.json` (format `config-copy/1`)
beside them:

```json
{
  "format": "config-copy/1",
  "commit": "5f3c9a1b...",
  "digest": "sha256:9d1e...",
  "received_at": "2026-12-16T10:00:00Z",
  "from": "console",
  "files": { "server.yaml": "sha256:...", "connections/crm.yaml": "sha256:..." },
  "changes": [ { "id": "a1b2c3d4e5f6", "message": "Add data source local", "author": { "name": "Ada", "email": "ada@example.com" }, "at": "...", "paths": ["connections/local.yaml"] } ],
  "problem": null
}
```

- `commit` and `files` say which commit of the console's repository the files were and how each file looked when it came. A file whose hash differs
  now was changed on the machine; the console takes it as such.
- `digest` is the SHA-256 over every managed file's path and hash, sorted by path. The console compares it with the digest of the folder in its repository to tell a server behind.
- `changes` is the journal of changes the server made itself, with their author and message, kept until the console takes them.
- `problem` is why the console holds the server back (a conflict or a secret's value), as the console sent it with `PUT {"problem": "..."}`
  (`Report`). The server shows it in its read and log until the console sends the folder again, which clears it.
- A path with a part that starts with a dot (`.git`, `.config-copy.json`) or a temporary file of `ConfigFileReplace` is never managed.
- A manifest of another format is refused with a message naming the file.

`LocalConfigCopy` implements `IConfigChangeLog`, the same interface `GitCommitService` does, so a server's writes record a change in either one.
`Apply` replaces the managed files with the files of the folder as the console sent it: it refuses a path outside the roots or with a dot part (400), a file over 1 MiB (413),
a `basis` that is not the digest of the files now (409), and files the server's own check refuses (422). `ConfigCopyApi` is the HTTP shape both
servers serve at `/api/v1/config/copy`.

## A group's instances

`GroupConfigCopy` hands the configuration folder the console sent to one instance of a group to every other instance, through two settings of the group's
shared state (`config-copy:folder` and `config-copy:instances`, read and written with a compare-and-set). `Share` keeps the folder's files after the console
put them in place; `Follow`, which each instance runs every 10 seconds, puts a newer version of the folder in its own copy and records where the instance stands.
`ConfigCopyApi` given the group lists every instance (`instances`) and the digest the group's state holds (`group_digest`). An instance that
never held the folder takes the group's; one whose files changed on its machine since the last folder it took keeps them and reports a conflict, unless the
folder was shared with `force` (a person kept the console's version). `Apply` takes an `adjust` function for a value that differs on each machine
of a group, such as a Gateway instance's listen address; the manifest keeps the hash of the text written, so the adjusted file is not a change.

## Pushing to a remote

`GitWorkspaceOperations.Push` pushes a branch to the remote `origin`, which `GitRemotePusher` does after each commit of a configuration
repository. A remote can be an address (`https://...`, `ssh://...`, `git@host:path`) or a folder on this machine. When the remote is a folder that
does not exist, the push fails with `the remote folder '<path>' does not exist` and nothing connects. Example: a remote `D:\backup\config.git` on
a drive that is not attached fails at once, and the pusher tries again later.

`GitRemotePusher.Status` is the `git-remote` line of a service's `health` (`GitRemoteProbe`): degraded with the remote's words while a push fails,
since the commit stands and the push is tried again; healthy once a push works, and healthy with "no git remote is set" for a service without one.

## Following a remote

A checkout that follows a remote (a Workspace project made from one, or given one) uses these:

- `GitRemote.CloneOrUpdate` clones the remote's branch, or fetches it and resets the checkout to it.
- `GitRemote.Attach` gives an existing repository a remote without losing a commit: it pushes to an empty remote or one that is behind, moves forward
  to one that is ahead, and refuses, changing nothing, when both have commits the other lacks.
- `GitRemote.RefuseLogin` refuses an address with a login in it, which would end up in `.git/config`.
- `GitCredential.ResolveAsync` reads the login from a secret reference with the service's resolver, limited to the kinds the service takes (the
  Workspace takes `vault:` only), and names the reference, never the value, when it cannot be read.
- `GitWorkspaceOperations.Pull` merges a commit into a draft: `UpToDate`, `FastForward`, `Merged`, or `Conflicts`, which leaves the files with
  conflict markers and the merge in progress. `Commit` with the conflicting files refuses while one still holds markers (`Unresolved`), and ends the
  merge; `AbortPull` puts the draft back. `Behind` counts the commits of a commit that a draft does not have.

Each call is given the address before it connects (`beforeConnect`), which the service checks against its outbound list.
`DbDataKit.Testing.Git`'s `AuthenticatedGitServer` is a git remote over HTTP that asks for a login, for tests.
