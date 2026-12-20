# DbDataKit.Kerberos

Kerberos accounts for the Runner, the Gateway and a service's state login: the AES keys of a domain account made from its password, the keytab that holds them, and the
sign-in to a KDC that proves the password. How an administrator uses it: [docs/kerberos.md](../../../docs/kerberos.md).

## What it holds

- `KerberosKeys`: the string-to-key of RFC 3962 (PBKDF2-HMAC-SHA1, 4096 rounds, then the derivation of RFC 3961) and Active Directory's salt
  (the realm in capitals followed by the account's name). Checked against the test vectors of RFC 3961 and RFC 3962.
- `EncryptionTypes`: the two types the suite keeps, AES-256 (18) and AES-128 (17). `arcfour-hmac` (23) is known by name only, to say that
  an account has nothing else.
- `Keytab`: MIT's keytab file (version 0x502), written and read. MIT's `ktutil` and `klist` read what it writes (a test compares them).
- `KdcClient`: an AS exchange over TCP with a KDC. `SignInWithPasswordAsync` asks the account's salt, makes the keys, signs in with an encrypted
  timestamp and returns the key version and the password's expiry from the KDC's answer. `SignInWithKeyAsync` signs in with a stored key. A KDC's
  refusal is a `KerberosException` with the Kerberos error code and a sentence that says what to do.
- `KdcLocator` and `DnsSrv`: the KDCs of a domain from its `_kerberos._tcp` SRV records.
- `KerberosAccount`: the description stored beside a keytab, in the format `kerberos-account/1`.
- `KerberosAccounts`: a service's accounts in its secret store (`dbdatakit:<service>:kerberos:<name>:keytab` and `...:account`): make, replace,
  list, check, delete, and `OpenFilesAsync`, which writes the keytab and a `krb5.conf` to memory-backed storage for one sign-in. Each change and each
  read of a keytab is passed to the service's audit.
- `KerberosAccountsApi`: the calls under `/api/v1/kerberos/accounts` that the Runner and the Gateway answer for an administrator.
- `KerberosFiles` and `MemoryBackedStorage`: the folder of one sign-in, on tmpfs only, removed with its keytab overwritten.
- `KerberosProcessAccount`: the one account a process signs in as. `KerberosProcessAccount.Current.Use(name, usedBy)` signs the process in with
  `kinit` the first time and refuses a second account, naming both. The connection composers call it for a login with a Kerberos account.
- `KerberosTicket`: the ticket of a child process: a ticket cache and a `krb5.conf` in a folder of their own, with no keytab, renewed by
  `RefreshAsync`. The Runner gives one to each task whose connections name an account.
- `KerberosConnectionString`: the key `Kerberos Account=<name>` that names the account in a connection string, taken out before a driver reads it.
- `KerberosAccounts.Own`: the accounts in a service's own store (service part `server`), where the state login's account is kept.
- `NegotiateTokens`: reads a browser's first Negotiate token without accepting it: NTLM, or a Kerberos ticket's service and encryption type (raw,
  in GSS framing or inside SPNEGO). The identity home's Windows sign-in on Linux refuses NTLM and arcfour-hmac tickets with it.
- `DomainDirectory`: an LDAP bind to the domain's controllers with the process's ticket (GSSAPI, through `System.DirectoryServices.Protocols`).
  `FindAsync` reads a person by Kerberos name: SID, `DOMAIN\name`, UPN, and the SIDs and names of every group in `tokenGroups`.
  `SupportedEncryptionTypesAsync` reads an account's `msDS-SupportedEncryptionTypes`. `Sids` converts a binary SID to its text and back.

`DbDataKit.Testing.Kerberos` holds `FakeKdc`, a KDC on a local port for one account, and `MemorySecrets`, a secret store in memory. The tests of the
library, the Runner, the Gateway and the secrets command line use them in place of a domain.

## Example

```csharp
var accounts = new KerberosAccounts("runner", store, store);
var account = await accounts.SetAsync(
    new KerberosAccountRequest("etl", "svc-etl", "corp.example.com", Kdcs: [], Spns: []),
    password, new KerberosActor("person", "ada"), entry => audit.Add(entry), ct);
using var files = await accounts.OpenFilesAsync("etl", MemoryBackedStorage.DefaultRoot, KerberosActor.System("runner"), "sign-in", entry => audit.Add(entry), ct);
// files.Environment holds KRB5_CONFIG, KRB5_KTNAME, KRB5_CLIENT_KTNAME and KRB5CCNAME for the program that signs in
```
