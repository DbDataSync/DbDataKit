# Secrets in a vault

A connection can read a secret from a vault instead of from the service's own store. The secret is written in the connection's file as a
reference that names a vault connection and the secret's place in that vault, and the service reads the value from the vault when it needs it.
The suite reads three kinds of vault:

- **OpenBao.**
- **HashiCorp Vault**, which speaks the same API as OpenBao. The suite reads a vault your organisation already runs; it never ships HashiCorp's programs.
- **Azure Key Vault.**

## The vault reference

A secret in a vault is written `vault:<connection>/<path>[@<version>][#<field>]`:

```yaml
# connections/crm.yml, sent by the console to the Runners that call the API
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
  `db/orders`). In Azure Key Vault it is the secret's name (`orders-password`).
- `@<version>` reads one version of the secret and no other: a number in OpenBao and HashiCorp Vault (`vault:corp/db/orders@3#password`), the
  version's id in Azure Key Vault (`vault:cloud/orders-password@0123abcd`). Left out, the newest version is read. A copy written into another
  vault is read at the version that was written, so a change made in the target vault by hand is not picked up.
- `#<field>` is one field of an OpenBao or HashiCorp Vault secret, such as `#password`. A secret that has one field can leave it out. An Azure Key
  Vault secret has one value, so its reference has no field (or `#value`).

A reference can stand wherever the file takes a secret reference: a login's `password_secret`, a sign-in's `key_secret`, a password inside a
connection string (`Password=vault:corp/db/erp#password`).

The reference holds names only. A path is letters, digits, `.`, `_` and `-` in segments separated by `/`; a `..` segment is refused. A version
is letters and digits.

## A vault connection

A vault connection is a `connection/2` file of kind `openbao`, `hashicorp-vault` or `azure-key-vault`. Its `endpoint` is the vault's address,
`sign_in` says how a member signs in to the vault, and the optional `vault:` section says the rest:

```yaml
schema: connection/2
kind: openbao
name: corp
endpoint: https://vault.example.com:8200
vault:
  zone: main           # the zone whose nodes answer at the address
  mount: secret        # the key-value engine (version 2) the paths are in; secret when left out
  cache: 5m            # how long a value read is kept in memory
sign_in:
  method: client_certificate   # the member's own suite certificate
```

No vault connection holds a secret. Each member signs in as itself: with its suite certificate in OpenBao and HashiCorp Vault, and with a token the
suite issues for its group, or the machine's managed identity, in Azure Key Vault. A file that names a vault token, an AppRole secret id or an
application's client secret is refused, so no such secret is kept on a machine or sent to a Runner.

The rules the loader checks:

- The address is https. Plain http is taken only on the machine's loopback address (`http://127.0.0.1:8200`).
- `openbao` signs in with `client_certificate` and names its `zone`. `hashicorp-vault` signs in with `client_certificate`. `azure-key-vault` signs in
  with `workload_identity` or `integrated`.
- `client_certificate` on a vault connection names no certificate file or secret: the certificate is the member's own.
- `mount`, `namespace`, `auth_mount` and `role` belong to OpenBao and HashiCorp Vault; `zone` belongs to OpenBao.

### OpenBao

The suite runs OpenBao itself, one cluster per zone. The member reads the key-value engine, version 2 (`GET /v1/<mount>/data/<path>`, with
`?version=<n>` for a pinned version), after signing in with its suite certificate through OpenBao's certificate method (`auth/cert/login`).
`vault.role` names the role when the method has several; `vault.auth_mount` names the method's mount when it is not `cert`.

Before it signs in, the member checks the node it reached: the node's certificate must be a suite certificate of the kind `vault` that names the
connection's zone. A node of another zone, or a server with any other certificate, is not signed in to, and the read fails with words that say so.
The member's certificate is offered to that node only.

A token got by signing in is kept in memory until shortly before its lease ends. When the vault refuses it earlier, the member signs in again once.

### HashiCorp Vault

A HashiCorp Vault your organisation runs is read the same way. Its certificate method trusts the suite's members authority, and a role there maps a
member's certificate to the rules of what it may read. The member checks the vault's certificate with the machine's trusted authorities, or with
`tls.ca_file` for this connection only.

### Azure Key Vault

The member reads `GET /secrets/<name>[/<version>]` of the vault's address (`https://myvault.vault.azure.net`). It signs in with one of these:

- `workload_identity`: the member signs in as its group's own application of Microsoft Entra ID with a token the suite issues for the group, and no
  secret is kept for the sign-in. `token_url` is the tenant's token address and `client_id` the group's application. The token's issuer is the
  suite's members issuer, its subject is `dbdatakit:<kind>:<group>` (`dbdatakit:gateway:cloud`) and its audience `api://AzureADTokenExchange`; write
  the same three into the application's federated credential. Give each group its own application and its own key vault, so a group reads only its
  own secrets.
  Give the application the role "Key Vault Secrets User" on its key vault.
- `integrated`: the managed identity of the machine the service runs on, with no secret in the file. Use it on an Azure virtual machine that has
  a managed identity with access to the vault.

```yaml
schema: connection/2
kind: azure-key-vault
name: cloud
endpoint: https://dbdatakit-cloud.vault.azure.net
sign_in:
  method: workload_identity
  token_url: https://login.microsoftonline.com/<tenant id>/oauth2/v2.0/token
  client_id: 6b1f0e9a-...      # the group's application
```

### The members issuer

Microsoft Entra ID checks a member's token against the issuer's two published documents: the discovery document at
`<issuer>/.well-known/openid-configuration` and the key set at `<issuer>/openid/v1/jwks`. Entra reads them from the internet, so the issuer's
address is a place of its own that serves two static files, such as a static web site in an Azure storage account. The console's own address stays
private. The issuer signs with an RSA key (RS256), because Entra takes no other algorithm, and the key is its own: it is neither a key of the
identity home nor the suite's issuing key. A token is good for 10 minutes.

## Where a service finds its vault connections

- **The console** keeps vault connections on its Connections page, beside the other connections it keeps (`connections/<name>.yml`), and sends
  them to the members that read from them. The page has a form for each vault kind. The console itself reads no value from a vault and does not
  sign in to one: Test of a vault connection says so, and Monitoring shows whether each member reaches the vault. A connection the console uses
  itself (mail, a webhook, a model provider) keeps its secret in the console's store, and a `vault:` reference in one fails with words that say so.
- **A Runner** reads the files in the `vaults/` folder of its directory, then the copies the console handed it. When the console sends a Runner a
  connection whose secrets are in a vault, it sends the vault connection first, so the Runner can read the secret as soon as it has the copy. A file
  in `vaults/` wins over a copy of the same name.
- **A Gateway** reads the files in the `vaults/` folder of its data directory.
- **A model folder of the Store** reads the files in its own `vaults/` folder.

For example, a Runner with this file reads `vault:corp/db/orders#password` in a slot's login:

```
<runner directory>/vaults/corp.yaml
```

A secret a member needs before it can reach a vault is kept in the member's own store: its state login, its certificate's key and password, the host's
master key, the console's authority key and the group keys.

## How long a value is kept

A value read from a vault is kept in the reading service's memory for the connection's `vault.cache` time: `90s`, `5m` (the default), `2h`, up to
`24h`. `off` reads the vault every time. A value is never written to disk by the service. A changed connection file is read again on the next use,
and the values kept for the old file are not used.

## When the vault does not answer

A member can keep the last value it read of each secret in its own encrypted store and run on it while its vault does not answer: the vault is not
reached, or it answers 5xx or 429. Each secret has an age limit, 24 hours unless its rule names another, and no rule may name more than 72 hours. A
rule can also turn the copy off for a secret, and the member then deletes what it kept at the next read. Past its limit, the read fails:

```
The vault connection 'corp' did not answer, and the last value of 'db/orders' this member read (2026-12-22 10:00:00Z) is older than its limit of 2h.
```

The copy is one entry of the member's store per secret (`dbdatakit:server:vault-cache:<hash>`), encrypted like every other entry. The vault provider
writes nothing to disk itself; the member decides whether it keeps a copy.

## When a read fails

The error names the vault connection and the path, never a value:

| What happened | The message says |
| --- | --- |
| Nothing answers at the vault's address | "The vault connection 'corp' (https://vault.example.com:8200) could not be reached to read 'db/orders': the connection was refused" |
| The node's certificate is not a vault node's of the connection's zone | "The vault connection 'corp' (https://vault.example.com:8200) reached a server whose certificate is not a vault node's of the zone 'main', so the member did not sign in there." |
| The vault does not take the member's certificate | "The vault connection 'corp' was refused signing in with this member's certificate (at auth/cert; HTTP 400)." |
| The member holds no suite certificate | "The vault connection 'corp' signs in with this member's suite certificate, and this member holds none." |
| The vault's rules do not let the member read the secret | "The vault connection 'corp' was refused reading 'db/orders' (HTTP 403)" |
| There is no secret at that path, or no such version | "The vault connection 'corp' has no secret at 'db/orders'." |
| The secret has no such field | "The secret 'db/orders' in the vault connection 'corp' has no field 'pwd' (its fields: password, user)." |
| The service has no vault connection of that name | "This member has no vault connection 'corp'." |
| The vault answers 5xx or 429 (sealed, busy, no leader) | "... did not answer reading 'db/orders' (HTTP 503); it may be sealed, busy or without a leader." |

A failure to reach the vault, and a 5xx or 429 answer, may pass when the service tries again later. The others need a person to fix the vault,
its rules or the connection.

## How an OpenBao cluster answers when nodes stop

A cluster of three or five nodes keeps one leader, chosen by the Raft voters, and the other nodes are standbys. Checked with OpenBao 2.7.4, three
nodes, each unsealed with the same static seal key:

| What stops | A read with a token the member holds | A sign-in with the member's certificate |
| --- | --- | --- |
| Nothing | Any node answers, standbys too, from their own copy | Any node |
| The leader | The others choose a new leader within seconds; any node answers | Any node that is up |
| Two of three nodes (no majority) | The node that is up answers from its own copy | Refused with HTTP 500, "active cluster node not found" |
| Every node, then one starts again | The node unseals from its seal key file with no person, and answers | Refused until a majority is up |

A sign-in writes a token into the cluster, so it needs the leader; a read does not. A member therefore keeps its token and uses it until shortly
before it ends, and a sign-in refused with HTTP 500 counts as the vault not answering: the member reads the last value it kept
([When the vault does not answer](#when-the-vault-does-not-answer)) until a majority is back.

## Testing without a vault

`DbDataKit.Testing.Vault` is a fake vault for tests: it answers the calls of OpenBao's and Azure Key Vault's APIs that the suite makes, on the
loopback address, with what the test puts in it (`Shared/src/DbDataKit.Testing.Vault/README.md`).
