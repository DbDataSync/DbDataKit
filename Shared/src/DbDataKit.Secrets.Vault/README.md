# DbDataKit.Secrets.Vault

The provider of `vault:<connection>/<path>[#<field>]` references ([docs/vaults.md](../../../docs/vaults.md)): it finds the vault connection by
name, signs in to the vault as the connection says, reads the secret and keeps what it read in memory for the connection's `vault.cache` time.

- `VaultSecretProvider(connections, signInSecrets, options)`: a link of a member's chain. `signInSecrets` are the member's other providers; a vault's
  own sign-in is never read from a vault. `VaultChains.With(providers, directory)` adds it after a member's providers, over the folder `vaults/`.
- `IVaultConnections`: where a member finds its vault connections. `VaultConnectionFolder` (a folder of `connection/2` files), `VaultConnectionLookup`
  (a lookup such as the Runner's copies), `LayeredVaultConnections` (the first that has the name), `InMemoryVaultConnections`.
- One client per connection: `OpenBaoClient` for OpenBao and HashiCorp Vault (key-value engine version 2; sign-in `token`, `approle`,
  `client_certificate`), `AzureKeyVaultClient` for Azure Key Vault (`oauth2_client_credentials`, `integrated`: the managed identity). The TLS rules,
  the client certificate and OAuth 2 client credentials are the shared HTTP client's (`DbDataKit.Connections.Http`).
- `IVaultCache`: where what was read is kept. `FreshAsync` answers a read before the vault is asked; `FallbackAsync` answers one the vault could not
  (not reached, 5xx, 429). The default, `MemoryVaultCache`, keeps values in memory for the cache time and has no fallback. `LastReadVaultCache`
  also keeps the last value of each secret in the member's own encrypted store, with an age limit per secret under `VaultCacheLimits.Ceiling`.
- `IWorkloadIdentity`, `WorkloadTokenIssuer`: the token a member signs in to Azure Key Vault with (`workload_identity`), and the members issuer that
  signs it (RS256) and writes its discovery and key set documents.
- `VaultReadException` (a `SecretNotFoundException`): names the connection and the path, says whether trying again may help (`IsTemporary`) and
  whether the vault was reached (`Reached`); never a value.
- `VaultSecretProvider.TestAsync`: the Test of a vault connection: sign in and ask the vault one question that needs the sign-in.

Tests: `Shared/tests/DbDataKit.Secrets.Vault.Tests`, against the fake in `DbDataKit.Testing.Vault`.
