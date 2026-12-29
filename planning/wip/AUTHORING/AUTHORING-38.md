# AUTHORING-38: a Workspace project follows a git remote

## Built so far

- Config.Git: `GitRemote.Attach`, `GitRemote.RefuseLogin`, `GitCredential.ResolveAsync`, `GitWorkspaceOperations.Pull/AbortPull/Unresolved/Behind`, `GitRemoteProbe`.
- `DbDataKit.Testing.Git` holds `AuthenticatedGitServer` for every suite.
- State: workspace module migration 3, the project's remote (address, branch, login reference).
- Authoring: a draft's update (`Updating`, `Conflicts`), `POST .../pull`, `.../pull/abort`; a merge of a remote project pushes.
- Workspace server: create from a remote, give a remote (`PUT .../remote`), fetch (`POST .../fetch`); login read through `VaultChains`.

## Not built yet

- console relay rows, web screens, tests, docs.

## Choices

- The Workspace accepts only a `vault:` reference for a remote's login: an administrator types `vault:git/acme#token`, and `secret:x` is refused naming the reference.
- A merge of a remote project pushes the draft's branch and keeps the draft: Ada merges, gets the pull-request link, and abandons the draft once the pull request merges.
