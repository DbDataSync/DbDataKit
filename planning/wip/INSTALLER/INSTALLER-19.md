# INSTALLER-19: clean-break messages for what leaves with the old pairing

Nothing is built yet. The task waits on the order of work against other subjects:

- The row answers `server pair` as an unknown command (exit 2). Today `server pair` is not only the console's old pairing: it makes the code every
  client of a Gateway or a Runner pairs with. `dbdatagateway apps instance-save|list|rollback|approve --to --code` (`AppsRemote.PairAsync`), the
  Runner's and `dbdatastore`'s `gateway add --code`, five Playwright stories (`apps-authoring.spec.ts`, `apps-host.spec.ts`, `gateway-apps.spec.ts`,
  `gateway-apps-editors.ts`, and the editors' screen) and 19 files of the Servers suite (`RealServers.CodeIn`) pair through it. Their replacements
  are other subjects' tasks: the apps commands' operations move to the console (AGENTTOOLS-9, CLI), and `dbdatastore gateway add` leaves with
  PUBLISHING-2.
- `--announce-listen`, `DBDATAKIT_ANNOUNCE_URL` and `bundle.json` are still the install path of `install.sh --announce-url/--bundle-token-file`,
  `install.ps1`, `msi.py` and `dist/tests/msi-announce-e2e.ps1` (the MSI and Scoop paths CTRIMAGE-5 and CTRHOST-2 replace).

Example of what breaks if the row is built now: an author runs `dbdatagateway apps instance-save --to https://gw:7822 --code <code>`; the code comes
from `dbdatakit-gateway server pair`, which would answer "unknown command", so the author has no way to pair the command with the Gateway.

What would let it go ahead: the owner's word on the order. Either (a) INSTALLER-19 and INSTALLER-20 wait until AGENTTOOLS-9 and PUBLISHING-2 have
moved the clients off code pairing (recommended: then 19 and 20 remove only code nobody calls), or (b) 19 is built now with `server pair` kept for
clients, and only the console's own verbs (`instance add --code`, `instance pending`, `instance confirm`, `bundle init`) and the announcement and
bundle answered as gone, leaving `server pair` to INSTALLER-20.
