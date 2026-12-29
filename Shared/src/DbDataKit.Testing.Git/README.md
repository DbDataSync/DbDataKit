# DbDataKit.Testing.Git

`AuthenticatedGitServer`, a git server for the suites that test a clone, fetch or push to a remote that requires a login, so no test needs a
live remote. It runs the machine's `git http-backend` behind a listener on a free loopback port and answers 401 until a request carries basic
authentication with the user and token it was made with.

- `CreateBare(name)` makes an empty bare repository and returns its address (`BaseAddress + name + ".git"`); `PathOf(name)` is its folder.
- `Requests` lists each request with whether it carried the login, so a test can tell a refusal from a call that never reached the server.

The machine needs git on its `PATH`. The Config.Git suite and the Workspace's suite use it.
