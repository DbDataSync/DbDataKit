# OPENBAO-1 (work in progress, branch backup/openbao-1)

Built (the task's "Done when" passes: tests against the fake in the console, the Gateway, the Runner and the Store; an unreachable vault fails naming the connection and the path):
- `vault:<connection>/<path>[@<version>][#<field>]` (`SecretRefKind.Vault`, `VaultReference`; the version is an exact-version read, for copies).
- Connection kinds `openbao`, `hashicorp-vault`, `azure-key-vault` (group `Vault`), section `vault:` (zone for openbao, mount, namespace, auth_mount, role, cache). No stored sign-in secret (third security review): openbao and hashicorp-vault sign in with `client_certificate` only, the member's own certificate (`VaultMemberTrust`); Azure with `workload_identity` or `integrated`. Token, AppRole and client-secret sign-in are removed and refused by the loader.
- An openbao node is signed in to only when the member's check passes: its certificate is a suite certificate of kind `vault` naming the connection's zone (`VaultMemberTrust.NodeProblem`).
- The console reads no vault value: no vault provider in its chain (a `vault:` reference there fails with words), Test of a vault connection says the members sign in. It keeps the connections and sends them to Runners.
- `DbDataKit.Secrets.Vault`: provider, OpenBao client, Azure client, `IVaultCache` (async, pluggable), `MemoryVaultCache`, `IWorkloadIdentity` and `WorkloadTokenIssuer` (the members issuer: RS256, subject `dbdatakit:<kind>:<group>`, 10 minutes, discovery and JWKS documents). `DbDataKit.Testing.Vault`: the fake (OpenBao KV v2, AppRole, cert, token; Azure secrets, client credentials, managed identity, federated assertion checked as Entra does).
- Chains: console (`ConsoleConnections`), Gateway (`SecretsRuntime`), Runner (`RunnerHostSettings.DefaultSecrets`, `vaults/` then the console's copies), Store (`StoreConnections`). The console sends a vault connection to a Runner before a connection that reads from it.
- Console Connections page: the three kinds, a form for each with no secret. docs/vaults.md, READMEs, ui-editors row, release note.
- `HttpConnectionClient` no longer disposes a client certificate the caller gave (a member's certificate outlives each client); found when a changed connection file disposed it.

Not built: the members' suite certificates are not wired into `VaultProviderOptions.Member` (Gateway, Runner, Store runtime): they come with TRUST-1, so until then an openbao or hashicorp-vault connection fails "this member holds none"; Azure works. The members issuer's wiring (its signing key held by TRUST's signer member, never the console; issuing over the member's mutual TLS, writing the two documents for the administrator) needs TRUST-1's mutual TLS; it goes in with OPENBAO-2 once TRUST-1 is in dev.

Choices (to resolve before ready):
- Significant, OPENBAO-P1: Entra checks a federated token against the issuer's discovery and key documents, read from the internet, and takes RS256 only (the identity home signs ES256). Built: the members issuer has its own RSA key and writes the two documents for the administrator to publish on a static site (an Azure storage static web site), so the console's address stays private. Other options: serve them from the console (needs the console reachable from the internet), or skip federation and use client secrets.
- A server finds vault connections in `vaults/` of its directory; the console in its Connections; the Runner also in the console's copies (docs/vaults.md, "Where a service finds its vault connections").
- Sync and the Workspace are not wired: Sync resolves secret names only, and the Workspace's only secret is its state login, which stays local.
- The Store's suite now builds the HTTP client (scripts/tests/test_affected.py updated).
