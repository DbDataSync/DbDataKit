# Kerberos

The Runner and the Gateway sign in to a Windows domain as a service account. An administrator enters the account and its password once. The
service keeps the account's keys as a keytab in its secret store and uses them to get Kerberos tickets.

## Kerberos accounts

A Kerberos account is a domain account that a service signs in as, kept under a name of the service's choosing (`etl`, `reports`). The Runner and
the Gateway each keep their own accounts. The console and the Workspace never hold one.

### Making an account

An administrator makes an account on the service's screen in the console:

- the Runner: the page **Packages**, card **Kerberos accounts**;
- the Gateway: the page **Secrets**, card **Kerberos accounts**.

The card asks for:

- **Name**: what connections will call the account, such as `etl`: up to 64 letters, digits, `.`, `_` and `-`, starting with a letter or a digit.
  The service keeps it in lower case.
- **Account**: the account's `sAMAccountName`, such as `svc-etl`, without the domain.
- **Domain**: the domain's DNS name, such as `corp.example.com`. The realm is the same name in capitals (`CORP.EXAMPLE.COM`).
- **Password**: the account's current password.
- **KDCs** (optional): the domain controllers to ask, as `host` or `host:port`. Leave it empty to find them in DNS (the `_kerberos._tcp.<domain>`
  records).
- **Service names** (optional): SPNs registered on the account, such as `HTTP/app.corp.example.com`, that people's tickets will be issued for.

**Make the keytab** sends the form once and clears the password from the page, whether the service takes it or not. The same call on the management
API of the service:

```
PUT /api/v1/kerberos/accounts/etl
{"account": "svc-etl", "domain": "corp.example.com", "password": "...", "kdcs": [], "spns": ["HTTP/app.corp.example.com"]}
```

The service then:

1. finds the domain's KDCs (the ones entered, or the DNS records);
2. asks a KDC how the account's keys are made (the salt and the AES types the account has);
3. makes the AES-256 and AES-128 keys from the password, and signs in with them, which proves the password;
4. reads from the KDC's answer the version of the account's key and when its password expires;
5. writes a keytab with an entry for the account and for each service name, and stores it with the account's description;
6. forgets the password.

The keytab holds AES keys only. An account whose keys the domain makes with the older `arcfour-hmac` type only is refused: set the account's `msDS-SupportedEncryptionTypes`
to 24 (AES-128 and AES-256) in Active Directory, then set its password again so the domain makes the AES keys.

Entering an account again under the same name replaces it. That is how a new password is entered after the domain changed it: **New password**
fills the form with the account's other fields.

### What the service stores

Two secrets in the service's own store, encrypted like its other secrets:

- `dbdatakit:<service>:kerberos:<name>:keytab`: the keytab, in MIT's file format, as base64;
- `dbdatakit:<service>:kerberos:<name>:account`: the description, a JSON document in the format `kerberos-account/1`.

The description names the account and never holds a key:

```json
{
  "format": "kerberos-account/1",
  "name": "etl",
  "account": "svc-etl",
  "principal": "svc-etl@CORP.EXAMPLE.COM",
  "realm": "CORP.EXAMPLE.COM",
  "domain": "corp.example.com",
  "kdcs": [],
  "key_version": 3,
  "encryption_types": ["aes256-cts-hmac-sha1-96", "aes128-cts-hmac-sha1-96"],
  "spns": ["HTTP/app.corp.example.com"],
  "created": "2026-12-16T09:12:40.0000000+00:00",
  "created_by": "ada",
  "password_expires": null
}
```

The service's secrets list does not show these two names, and the secrets calls (`/api/v1/secrets`) cannot change them. They change only through
the Kerberos accounts card or its API. In a Gateway group that shares its state, the keytab is kept in the group's store, so every instance
signs in as an account entered once. On a Runner it is kept in the group's secret store like the Runner's other secrets.

A description in another version of the format cannot be read. The service then says to enter the account's password again, which makes the account
anew.

### Checking an account

**Check** on the card (`POST /api/v1/kerberos/accounts/<name>/check`) signs in to the domain with the stored key and says what it found:

- The domain signs the account in with the keytab's key: the account works.
- The domain signs the account in, but its key has a newer version: the password was set again with the same value, so the keytab's version is
  stale. Enter the password again.
- The domain refuses the key: the password was changed after the keytab was made. Enter the new password.

The card also shows when the account's password expires, as the domain reported it when the keytab was made. An account whose password never
expires shows `does not expire`.

### When a keytab is used

Each read of a keytab writes a line on the service's audit, with the account's name as its target and the purpose of the read (`check`, or the sign-in
that needed it). The account's own changes are on the audit too:

| Audit command | When |
| --- | --- |
| `kerberos.account.set` | an account is made or replaced (`ok`, or `failed` with the domain's reason) |
| `kerberos.account.delete` | an account is deleted |
| `kerberos.keytab.read` | a keytab is read from the store |

A keytab leaves the store only as a file on memory-backed storage (tmpfs, such as `/dev/shm` on Linux). The service writes it into a new folder
`dbdatakit-kerberos-<random>` that only the service's user can open, with a `krb5.conf` for the account's realm beside it, and sets `KRB5_CONFIG`,
`KRB5_KTNAME`, `KRB5_CLIENT_KTNAME` and `KRB5CCNAME` for the program that signs in. The files are overwritten with zeros and deleted when the sign-in
is done. The service refuses to write a keytab to a folder on disk, and refuses to write one on Windows.

The `krb5.conf` allows the AES types only, so no ticket is asked for or accepted with the older `arcfour-hmac` type. It names the KDCs entered, or lets the Kerberos library
find them in DNS.

### Errors and what to do

| The service says | What to do |
| --- | --- |
| The domain has no account `svc-etl` | Name the account by its `sAMAccountName`, without the domain. |
| The password of `svc-etl@CORP.EXAMPLE.COM` is not right | Enter the account's current password. |
| The account is disabled or locked out | Enable or unlock it in Active Directory. |
| The password has expired | Set a new password in the domain, then enter it here. |
| The account has no AES key | Set `msDS-SupportedEncryptionTypes` to 24, then set the password again in the domain. |
| This machine's clock and the KDC's differ | Set the machine's clock from the domain's time. |
| No KDC of `CORP.EXAMPLE.COM` answered | Check that the service's machine reaches the domain controllers on port 88 (TCP), or name a KDC on the card. |
| No KDC is known | Name a KDC on the card, or add the domain's `_kerberos._tcp` DNS records to the DNS server the service uses. |

### Testing against a domain

The library's tests (`Shared/tests/DbDataKit.Kerberos.Tests`) run against a fake KDC (`DbDataKit.Testing.Kerberos`) everywhere, and against
testenv's Samba AD domain controller when it is running (`docs/testing-environment.md`, "The test domain (Samba AD)"). There, MIT's `kinit -k`
signs in with the keytab the service made, and the key version the service read is the one the domain's own service ticket carries.
