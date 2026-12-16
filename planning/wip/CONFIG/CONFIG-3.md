# CONFIG-3: the central configuration repository and its local copies (work in progress)

## Built so far

Nothing yet.

## The design being built

- Central: the console's configuration repository keeps `servers/<instance id>/`, one folder per server, holding the files that server runs from.
- Local copy: `LocalConfigCopy` (DbDataKit.Config.Git) keeps the files in the server's folder with a manifest `.config-copy.json`
  (format `config-copy/1`): the commit and digest it holds, the hash of each file as received, and the changes made on the server since.
- Transport: `GET` and `PUT /api/v1/config/copy` on the Runner and the Gateway; the console calls them as itself (admin) through the relay's
  pin, every minute and after each commit or relayed write.
- Changes made on a server (its API, by hand) are recorded there and taken into the central repository by the console in the name of who made them,
  then sent back, so the server holds the central commit again.

## Choices (with examples)

(to fill)

## Open questions

(to fill)
