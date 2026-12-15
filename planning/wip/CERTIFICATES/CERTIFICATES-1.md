# CERTIFICATES-1 (work in progress)

Built: `StoredPfxPassword` (shared), `DirectoryCertificate` on the server's secret store (console, Workspace, Runner and its `cert` command), the
Gateway's own and public self-signed certificates on its store; the one-time move of `tls-pfx-password` and the Gateway's `.pwd` files.

Not yet: docs (install.md, Runner README, console README, Gateway README, Hosting.Certificates README), release note, secrets overview label, full builds and suites.

Choices:
- One approach for every server: the server's own secret store (`dbdatakit:server:tls:pfx-password`), not a DPAPI file as the ODBC proxy does.
- The Gateway is covered too (it had its own `.pwd` file, plain text on Linux); its public self-signed certificate uses `dbdatakit:server:tls:public-pfx-password`.
- The re-encryption of an empty-password PFX from an earlier Gateway is removed (pre-release; such a PFX is made again).
