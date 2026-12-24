# TRUSTZONES-17, part 2 (work in progress)

## Built so far
- `ConnectionDestinations` (DbDataKit.Connections): stored address, address in a string, `WithAddress` on save, `Problems` (incl. secret mismatch). The Runner and `HostedDestinations` use it; `OutboundConnectionProblem` moved to DbDataKit.Outbound.List.
- `OutboundConnectionChecks` (DbDataKit.Web): the start/after-change check shared by the Runner and the Gateway; `Flagged` on the API and operations options shows its findings on the card.
- Runner: secret connection strings compared with the stored address at start (after the engine starts) and after every change.
- connection/2 loader: `address` may stand beside a connection string (it is then where the string goes, and needs a host).

## Not built yet
- Gateway: write refusal and add-host offer, load check, connect check, cut-off preview.
- `address:` on save in the console and the Workspace.
- Screens, Playwright story, docs, release notes, ui-editors row.

## Choices
- `address` beside a connection string: the composer applies the address over the string (as it did for a login's string), and a string that names another host is refused at connect. Example: a person pastes `Host=pg01;Database=sales` on the console's form; the file gets `address: {host: pg01, port: 5432}` beside it.
