# ODBCPROXY-3: the proxy's configuration published by the console

## Built so far

- nothing yet

## Choices made

- The sources live on the proxy, one `connection/2` file each under `sources/` of its data folder (the existing format, engine `odbc`,
  `access: readonly`). The console's screen edits them through the relay as the signed-in administrator, the way it edits a Gateway's data
  sources; the console keeps no copy and no login. Example: an administrator opens the 32-bit proxy in the console, adds `sales` with
  `Driver={Microsoft Access Driver (*.mdb, *.accdb)};Dbq=C:\data\sales.accdb;Uid=reader;Pwd=secret:dbdatakit:proxy:source:sales` and types the
  password once; the proxy stores the password in its own secret store and the file in `sources/sales.yaml`, and serves `sales` after a restart
  with the console stopped.
- A login is a reference into the proxy's own store under `dbdatakit:proxy:source:<source>[:<part>]`; a literal password in the connection string
  and a reference to another source's login or to anything outside the store are refused naming the key.
- The bitness of a source is the program's: a source on `dbdatakit-proxy-x32` is read with 32-bit drivers.
- Each read is written to `audit.log` in the data folder: the console, the group (the calling service), the credential, the source, the call and
  the run or person the caller names in the header `x-odbc-proxy-for`.

## Open questions

- none yet
