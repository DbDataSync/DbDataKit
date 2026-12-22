# OPENBAO-1 (work in progress, branch backup/openbao-1)

Built:
- `vault:<connection>/<path>[#<field>]` (`SecretRefKind.Vault`, `VaultReference`).
- Connection kinds `openbao`, `hashicorp-vault`, `azure-key-vault` (group `Vault`), section `vault:` (mount, namespace, auth_mount, role, cache), sign-in `token`, `approle`, `client_certificate`; Azure `oauth2_client_credentials`, `integrated` (managed identity).
- `DbDataKit.Secrets.Vault` (provider, OpenBao client, Azure client, in-memory cache), `DbDataKit.Testing.Vault` (the fake), tests.

Not built yet: the services' chains, the console's connection screen, docs (docs/vaults.md), formats/ui-editors rows.

Choices:
- A server finds a vault connection in the folder `vaults/` of its directory (a connection/2 file of a vault kind); the console in its Connections; the Runner also in the copies the console hands it. Example: a Runner with `vaults/corp.yaml` resolves `vault:corp/db/orders#password` in a slot's login.
