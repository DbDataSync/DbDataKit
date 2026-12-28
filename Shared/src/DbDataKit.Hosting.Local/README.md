# DbDataKit.Hosting.Local

The local channel: how a product's command line talks to its own running server on the same machine without the network. The admin verbs work this way, so work on a machine never needs a console.

- Windows: a named pipe `dbdata-<name>`, with an access list that lets in SYSTEM and Administrators (`LocalChannelOptions.WindowsIdentities`). Needing those rights is the proof that the caller administers the machine.
- Linux and macOS: a Unix socket `channel.sock` in a folder created for the server's user alone (mode 0700, the socket 0600; `GroupAccess` widens it to the server's group, 0750 and 0660). Default folder: `/run/dbdata/<name>` for root, else `$XDG_RUNTIME_DIR/dbdata/<name>`, else `/tmp/dbdata-<user>/<name>`.
- One channel per name per machine. One request per message, at most `MaxMessageBytes` (1 MiB by default); `LocalChannelServer` takes a handler from bytes to bytes, `LocalChannelClient` sends one message.
- The operating system decides who may connect; the channel adds no password. A caller on the channel is an administrator of that server, and its changes are authored as the local user (`ManagementIdentity.LocalAuthor` in `DbDataKit.Web`).

## Operations on the channel

`LocalOperationChannel` carries a service's operations (`DbDataKit.Operations`) by name. The service serves an `OperationMessageHandler` with the
operations it answers there, and each runs as the service's own account with every role, since only that account can open the socket. The command
line calls them with `LocalOperationClient`, which waits up to 10 seconds for a service that is starting and says when nothing answers.

- `LocalOperationChannel.InVolume(program, volume)` puts the socket in `<volume>/run/local/channel.sock`, so in a container it lives in the
  service's volume and never leaves the container. A volume whose path is too long for a Unix socket keeps it in the account's runtime folder.
- The console, the Runner and the Workspace answer `secret set`, `secret list`, `secret delete` and `secret check` this way, and the console also
  `invite create` (its `user invite` command): [A service's own commands](../../../docs/host-service.md#a-services-own-commands).

