# DbDataKit.Secrets.Vault

The provider of `vault:<connection>/<path>[@<version>][#<field>]` references ([docs/vaults.md](../../../docs/vaults.md)): it finds the vault
connection by name, signs in to the vault as the member itself, reads the secret (at the pinned version, if any) and keeps what it read in memory for
the connection's `vault.cache` time. No secret is kept for a vault's sign-in.

- `VaultSecretProvider(connections, options)`: a link of a member's chain. `VaultChains.With(providers, directory, options)` adds it after a member's
  providers, over the folder `vaults/`.
- `VaultMemberTrust` (`VaultProviderOptions.Member`): the member's suite certificate, which signs it in to OpenBao and HashiCorp Vault, and its check
  that a node it reached is a vault node of the connection's zone. A member with none reaches no OpenBao or HashiCorp Vault connection, and says so.
- `IVaultConnections`: where a member finds its vault connections. `VaultConnectionFolder` (a folder of `connection/2` files), `VaultConnectionLookup`
  (a lookup such as the Runner's copies), `LayeredVaultConnections` (the first that has the name), `InMemoryVaultConnections`.
- One client per connection: `OpenBaoClient` for OpenBao and HashiCorp Vault (key-value engine version 2; sign-in `client_certificate` with the
  member's certificate), `AzureKeyVaultClient` for Azure Key Vault (`workload_identity`, `integrated`: the managed identity). The TLS side is the
  shared HTTP client's (`DbDataKit.Connections.Http`), given the member's certificate and node check.
- `IVaultCache`: where what was read is kept. `FreshAsync` answers a read before the vault is asked; `FallbackAsync` answers one the vault could not
  (not reached, 5xx, 429). The default, `MemoryVaultCache`, keeps values in memory for the cache time and has no fallback. `LastReadVaultCache`
  also keeps the last value of each secret in the member's own encrypted store, with an age limit per secret under `VaultCacheLimits.Ceiling`.
- `IWorkloadIdentity`, `WorkloadTokenIssuer`: the token a member signs in to Azure Key Vault with (`workload_identity`), and the members issuer that
  signs it (RS256) and writes its discovery and key set documents.
- `VaultReadException` (a `SecretNotFoundException`): names the connection and the path, says whether trying again may help (`IsTemporary`) and
  whether the vault was reached (`Reached`); never a value.
- `VaultSecretProvider.TestAsync`: a member's check of its link to a vault: sign in and ask the vault one question that needs the sign-in.

Tests: `Shared/tests/DbDataKit.Secrets.Vault.Tests`, against the fake in `DbDataKit.Testing.Vault`.
