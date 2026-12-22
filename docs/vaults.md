# Secrets in a vault

A connection can read a secret from a vault instead of from the service's own store. The secret is written in the connection's file as a
reference that names a vault connection and the secret's place in that vault, and the service reads the value from the vault when it needs it.
The suite reads three kinds of vault:

- **OpenBao.**
- **HashiCorp Vault**, which speaks the same API as OpenBao. The suite reads a vault your organisation already runs; it never ships HashiCorp's programs.
- **Azure Key Vault.**

## The vault reference

A secret in a vault is written `vault:<connection>/<path>#<field>`:

```yaml
# connections/crm.yml on the console
schema: connection/2
kind: http
name: crm
endpoint: https://crm.example.com/api
sign_in:
  method: api_key
  key_secret: vault:corp/apis/crm#key
```

- `<connection>` is the name of a vault connection (below).
- `<path>` is where the secret is in the vault. In OpenBao and HashiCorp Vault it is the secret's path in the key-value engine (`apis/crm`,
  `db/orders`). In Azure Key Vault it is the secret's name, and optionally its version (`orders-password`, `orders-password/0123abcd`).
- `#<field>` is one field of an OpenBao or HashiCorp Vault secret, such as `#password`. A secret that has one field can leave it out. An Azure Key
  Vault secret has one value, so its reference has no field (or `#value`).

A reference can stand wherever the file takes a secret reference: a login's `password_secret`, a sign-in's `key_secret`, a password inside a
connection string (`Password=vault:corp/db/erp#password`).

The reference holds names only. A path is letters, digits, `.`, `_`, `@` and `-` in segments separated by `/`; a `..` segment is refused.

## A vault connection

A vault connection is a `connection/2` file of kind `openbao`, `hashicorp-vault` or `azure-key-vault`. Its `endpoint` is the vault's address,
`sign_in` says how the service signs in to the vault, and the optional `vault:` section says the rest:

```yaml
schema: connection/2
kind: openbao
name: corp
endpoint: https://vault.example.com:8200
vault:
  mount: secret        # the key-value engine (version 2) the paths are in; secret when left out
  namespace: team-a    # only when the vault uses namespaces
  cache: 5m            # how long a value read is kept in memory
sign_in:
  method: approle
  client_id: 3f6c1d2e-...          # the role id
  client_secret_secret: secret:dbdatakit:server:connection:corp:client_secret
```

The rules the loader checks:

- The address is https. Plain http is taken only on the machine's loopback address (`http://127.0.0.1:8200`).
- The sign-in's own secrets are references to the service's store, the environment or a file. A vault's sign-in is never read from a vault,
  because the service needs it before it can reach one.
- `mount`, `namespace`, `auth_mount` and `role` belong to OpenBao and HashiCorp Vault.

### OpenBao and HashiCorp Vault

The service reads the key-value engine, version 2 (`GET /v1/<mount>/data/<path>`). It signs in with one of these:

- `approle`: `client_id` is the role id and `client_secret_secret` the secret id. Use it for a service that has no certificate the vault trusts.
- `client_certificate`: the service presents a client certificate over TLS (`certificate_file`, or `certificate_secret` holding the PKCS#12 file
  as Base64, and `certificate_password_secret`) and signs in with the vault's certificate method. `vault.role` names the role when the vault has
  several; `vault.auth_mount` names the method's mount when it is not `cert`.
- `token`: `key_secret` holds a vault token. Use it for a test or a short-lived setup, because a token has to be replaced by hand when it ends.

A token got by signing in is kept in memory until shortly before its lease ends. When the vault refuses it earlier, the service signs in again once.

`tls.ca_file` trusts the vault's own authority for this connection only.

### Azure Key Vault

The service reads `GET /secrets/<name>` of the vault's address (`https://myvault.vault.azure.net`). It signs in with one of these:

- `oauth2_client_credentials`: an application of Microsoft Entra ID. `token_url` is the tenant's token address
  (`https://login.microsoftonline.com/<tenant id>/oauth2/v2.0/token`), `client_id` the application's id and `client_secret_secret` its secret.
  Give the application the role "Key Vault Secrets User" on the vault.
- `integrated`: the managed identity of the machine the service runs on, with no secret in the file. Use it on an Azure virtual machine that has
  a managed identity with access to the vault.

## Where a service finds its vault connections

- **The console** keeps vault connections on its Connections page, beside the other connections it keeps (`connections/<name>.yml`). The page has a
  form for each vault kind, and Test signs in to the vault and says whether the vault was reached and accepted the sign-in.
- **A Runner** reads the files in the `vaults/` folder of its directory, then the copies the console handed it. When the console sends a Runner a
  connection whose secrets are in a vault, it sends the vault connection first, so the Runner can read the secret as soon as it has the copy. A file
  in `vaults/` wins over a copy of the same name.
- **A Gateway** reads the files in the `vaults/` folder of its data directory.
- **A model folder of the Store** reads the files in its own `vaults/` folder.

For example, a Runner with this file reads `vault:corp/db/orders#password` in a slot's login:

```
<runner directory>/vaults/corp.yaml
```

A secret a part needs before it can reach a vault is kept in the part's own store: its state login, its certificate's key and password, the host's
master key, the console's authority key and the group keys.

## How long a value is kept

A value read from a vault is kept in the reading service's memory for the connection's `vault.cache` time: `90s`, `5m` (the default), `2h`, up to
`24h`. `off` reads the vault every time. A value is never written to disk by the service. A changed connection file is read again on the next use,
and the values kept for the old file are not used.

## When a read fails

The error names the vault connection and the path, never a value:

| What happened | The message says |
| --- | --- |
| Nothing answers at the vault's address | "The vault connection 'corp' (https://vault.example.com:8200) could not be reached to read 'db/orders': the connection was refused" |
| The sign-in is refused, or the vault's rules do not let it read the secret | "The vault connection 'corp' was refused reading 'db/orders' (HTTP 403)" |
| There is no secret at that path | "The vault connection 'corp' has no secret at 'db/orders'." |
| The secret has no such field | "The secret 'db/orders' in the vault connection 'corp' has no field 'pwd' (its fields: password, user)." |
| The service has no vault connection of that name | "This part has no vault connection 'corp'." |
| The vault answers 5xx or 429 (sealed, busy, no leader) | "... did not answer reading 'db/orders' (HTTP 503); it may be sealed, busy or without a leader." |

A failure to reach the vault, and a 5xx or 429 answer, may pass when the service tries again later. The others need a person to fix the vault,
its rules or the connection.

## Testing without a vault

`DbDataKit.Testing.Vault` is a fake vault for tests: it answers the calls of OpenBao's and Azure Key Vault's APIs that the suite makes, on the
loopback address, with what the test puts in it (`Shared/src/DbDataKit.Testing.Vault/README.md`).
