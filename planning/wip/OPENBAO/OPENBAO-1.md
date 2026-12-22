# OPENBAO-1 (work in progress, branch backup/openbao-1)

Built (the task's "Done when" passes: tests against the fake in the console, the Gateway, the Runner and the Store; an unreachable vault fails naming the connection and the path):
- `vault:<connection>/<path>[#<field>]` (`SecretRefKind.Vault`, `VaultReference`).
- Connection kinds `openbao`, `hashicorp-vault`, `azure-key-vault` (group `Vault`), section `vault:` (mount, namespace, auth_mount, role, cache); sign-in `token`, `approle`, `client_certificate`; Azure `workload_identity`, `integrated`, `oauth2_client_credentials`.
- `DbDataKit.Secrets.Vault`: provider, OpenBao client, Azure client, `IVaultCache` (async, pluggable), `MemoryVaultCache`, `IWorkloadIdentity` and `WorkloadTokenIssuer` (the members issuer: RS256, subject `dbdatakit:<kind>:<group>`, 10 minutes, discovery and JWKS documents). `DbDataKit.Testing.Vault`: the fake (OpenBao KV v2, AppRole, cert, token; Azure secrets, client credentials, managed identity, federated assertion checked as Entra does).
- Chains: console (`ConsoleConnections`), Gateway (`SecretsRuntime`), Runner (`RunnerHostSettings.DefaultSecrets`, `vaults/` then the console's copies), Store (`StoreConnections`). The console sends a vault connection to a Runner before a connection that reads from it.
- Console Connections page: the three kinds, a form for each, Test signs in. docs/vaults.md, READMEs, ui-editors row, release note.

Not built: the members issuer's wiring (its signing key held by TRUST's signer member, never the console; issuing over the member's mutual TLS, writing the two documents for the administrator) needs TRUST-1's mutual TLS; it goes in with OPENBAO-2 once TRUST-1 is in dev.

Choices (to resolve before ready):
- Significant, OPENBAO-P1: Entra checks a federated token against the issuer's discovery and key documents, read from the internet, and takes RS256 only (the identity home signs ES256). Built: the members issuer has its own RSA key and writes the two documents for the administrator to publish on a static site (an Azure storage static web site), so the console's address stays private. Other options: serve them from the console (needs the console reachable from the internet), or skip federation and use client secrets.
- A server finds vault connections in `vaults/` of its directory; the console in its Connections; the Runner also in the console's copies (docs/vaults.md, "Where a service finds its vault connections").
- Sync and the Workspace are not wired: Sync resolves secret names only, and the Workspace's only secret is its state login, which stays local.
- The Store's suite now builds the HTTP client (scripts/tests/test_affected.py updated).
