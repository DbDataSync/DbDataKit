# DbDataKit.Testing.Vault

A fake vault for the suites that test `vault:` references (`docs/vaults.md`), so no test needs a live OpenBao, HashiCorp Vault or Azure Key Vault.
`FakeVault.StartAsync()` starts it on the loopback address (plain http, or https with its own certificate and client certificates accepted:
`StartAsync(https: true)`, with `CaFile` the certificate to trust).

What it answers, as the real services do for the calls the suite makes:

- OpenBao and HashiCorp Vault: the key-value engine version 2 (`GET`, `POST` and `DELETE` of `/v1/<mount>/data/<path>`, `X-Vault-Token`,
  `X-Vault-Namespace`), the AppRole sign-in (`/v1/auth/<mount>/login` with `role_id` and `secret_id`) and the certificate sign-in (the same with
  the client certificate the TLS connection presented, when it is one `TrustCertificate` named).
- Azure Key Vault: `GET` and `PUT` of `/secrets/<name>` with a bearer token, the Microsoft Entra ID token address of client credentials
  (`/<tenant>/oauth2/v2.0/token`) and the managed identity's address (`/metadata/identity/oauth2/token` with `Metadata: true`).

A test sets what the vault holds (`Put`, `PutAzure`, `AddToken`, `AddAppRole`, `AddAzureClient`), counts what it was asked (`Requests`) and
stops it (`DisposeAsync`) to see a part meet a vault that is down.
