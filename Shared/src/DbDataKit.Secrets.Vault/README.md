# DbDataKit.Secrets.Vault

The provider of `vault:<connection>/<path>[@<version>][#<field>]` references ([docs/vaults.md](../../../docs/vaults.md)): it finds the vault
connection by name, signs in to the vault as the DbDataKit service itself, reads the secret (at the pinned version, if any) and keeps what it read in
memory for the connection's `vault.cache` time. No secret is kept for a vault's sign-in.

- `VaultSecretProvider(connections, options)`: a link of a service's chain. `VaultChains.With(providers, directory, options)` adds it after the
  service's providers, over the folder `vaults/`.
- `VaultPeerTrust` (`VaultProviderOptions.Peer`, `VaultPeerTrust.Of(SuiteTrustFolder)`): the service's suite certificate, which signs it in to
  OpenBao and HashiCorp Vault, its check that a node it reached holds a suite certificate of the kind `vault` for the connection's zone, and its
  policy's age: a service whose policy is past the staleness ceiling reads no secret, cached or not. A service with no certificate reaches no
  OpenBao or HashiCorp Vault connection, and says so.
- `VaultProviderOptions.Links`: the service's `LinkBook`. Each time a vault is asked, the link `vault` to that connection records a success or a
  classified failure; while a value read before an outage is used, the link's deadline is when that value becomes too old.
- `IVaultConnections`: where a service finds its vault connections. `VaultConnectionFolder` (a folder of `connection/2` files), `VaultConnectionLookup`
  (a lookup such as the Runner's copies), `LayeredVaultConnections` (the first that has the name), `InMemoryVaultConnections`.
- One client per connection, made again every hour so a renewed certificate is used: `OpenBaoClient` for OpenBao and HashiCorp Vault (key-value
  engine version 2; sign-in `client_certificate` with the service's suite certificate), `AzureKeyVaultClient` for Azure Key Vault (`integrated`: the
  managed identity of the Azure machine). The TLS side is the shared HTTP client's (`DbDataKit.Connections.Http`), given the certificate and the
  node check.
- `IVaultCache`: where what was read is kept. `FreshAsync` answers a read before the vault is asked; `FallbackAsync` answers one the vault could not
  (not reached, 5xx, 429) with the value and the time it becomes too old. The default, `MemoryVaultCache`, keeps values in memory for the cache time
  and has no fallback. `LastReadVaultCache` also keeps the last value of each secret in the service's own encrypted store, with an age limit per
  secret under `VaultCacheLimits.Ceiling`.
- `VaultReadException` (a `SecretNotFoundException`): names the connection and the path, says whether trying again may help (`IsTemporary`) and
  whether the vault was reached (`Reached`); never a value.
- `VaultSecretProvider.TestAsync`: a service's check of its link to a vault: sign in and ask the vault one question that needs the sign-in.

Tests: `Shared/tests/DbDataKit.Secrets.Vault.Tests`, against the fake in `DbDataKit.Testing.Vault`.
