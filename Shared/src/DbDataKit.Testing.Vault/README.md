# DbDataKit.Testing.Vault

A fake vault for the suites that test `vault:` references (`docs/vaults.md`), so no test needs a live OpenBao, HashiCorp Vault or Azure Key Vault.
`FakeVault.StartAsync()` starts it on the loopback address (plain http, or https with its own certificate and client certificates accepted:
`StartAsync(https: true)`, with `CaFile` the certificate to trust).

What it answers, as the real services do for the calls the suite makes:

- OpenBao and HashiCorp Vault: the key-value engine version 2 (`GET`, with `?version=<n>`, `POST` and `DELETE` of `/v1/<mount>/data/<path>`,
  `X-Vault-Token`, `X-Vault-Namespace`) and the certificate sign-in (`/v1/auth/<mount>/login` with the client certificate the TLS connection
  presented, when it is one `TrustCertificate` named; a token may be limited to one mount).
- Azure Key Vault: `GET` (with `/<version>`) and `PUT` of `/secrets/<name>` with a bearer token, the Microsoft Entra ID token address of a federated
  credential (`/<tenant>/oauth2/v2.0/token` with a client assertion) and the managed identity's address (`/metadata/identity/oauth2/token` with
  `Metadata: true`).

A test sets what the vault holds (`Put` and `PutAzure` add a version each, `TrustCertificate`, `AddFederatedClient`), counts what it was asked
(`Requests`) and stops it (`DisposeAsync`) to see a member meet a vault that is down. `NodeProblem` is a member's check of a node with the fake as the
vault node of the zone `main` (`StartAsync(https: true)`).
