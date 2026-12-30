# Kerberos

The Runner and the Gateway sign in to a Windows domain as a service account. An administrator enters the account and its password once. The
service keeps the account's keys as a keytab in its secret store and uses them to get Kerberos tickets. A connection to SQL Server, PostgreSQL or an
HTTP service names the account it signs in as, and so can a service's own state database.

## Kerberos accounts

A Kerberos account is a domain account that a service signs in as, kept under a name of the service's choosing (`etl`, `reports`). The Runner and
the Gateway each keep their own accounts for their connections. Any service, the console and the Workspace included, can keep the one account its
state login signs in as ([The state login](#the-state-login)).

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
`KRB5_KTNAME`, `KRB5_CLIENT_KTNAME` and `KRB5CCNAME` for the program that signs in. The files are overwritten with zeros and deleted:

- after a check, when the check is done;
- after a process signs in as the account, when the process ends ([One account per process](#one-account-per-process));
- for a task's ticket, as soon as `kinit` has the ticket ([The ticket of a task](#the-ticket-of-a-task)).

The service refuses to write a keytab to a folder on disk, and refuses to write one on Windows.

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
signs in with the keytab the service made, and the key version the service read is the one the domain's own service ticket carries. A PostgreSQL
server that takes GSSAPI sign-ins only (`testenv/samba-ad/postgres-gss.sh`) checks that a connection with `kerberos_account` opens as the account's
role.

## Signing in with an account

### Connections that sign in with an account

A connection signs in with a Kerberos account when its login is `integrated` and names the account in `kerberos_account`:

```yaml
schema: connection/2
name: warehouse
engine: postgres
address: { host: pg.corp.example.com, database: dw }
auth: { mode: integrated, kerberos_account: etl }
```

- SQL Server and PostgreSQL logins take `kerberos_account`. The service opens the connection with the account's ticket (GSSAPI) and sends no
  password.
- On PostgreSQL the connection signs in as the role written in `user`. Without `user`, the role is the account's `sAMAccountName` (`svc-etl`).
- An `http` or `report-catalog` connection names the account in its sign-in: `sign_in: { method: integrated, kerberos_account: etl }`. The service
  answers the server's `Negotiate` challenge with the account's ticket. The server's name needs an SPN (`HTTP/<name>`) in the domain.
- A login with `kerberos_account` cannot have `connection_string_secret`, because a whole connection string brings its own login.
- Without `kerberos_account`, an `integrated` login signs in as the account the service runs as (Windows), or with a ticket that account already
  holds (Linux).

The account is one of the service's Kerberos accounts ([Making an account](#making-an-account)). On the Runner, a task's connections use the Runner's
accounts. On the Gateway, a data source uses the Gateway's accounts. A connection that names an account the service does not hold fails when it opens,
and the message names the account.

A connection string can name the account too, with the key `Kerberos Account`: `Host=pg.corp.example.com;Database=dw;Kerberos Account=etl`. The
service takes the key out before the database driver reads the string.

### One account per process

A process signs in to the domain as one Kerberos account. The Kerberos library keeps one ticket cache per process, so a second account would replace
the first account's tickets under connections that are open.

- The first connection that names an account signs the process in: the service writes the account's keytab and a `krb5.conf` to memory-backed
  storage, gets a ticket with `kinit`, and points the Kerberos library at them. The files stay there while the process runs, so the library renews
  the ticket from the keytab.
- A later connection that names the same account, or another name of the same principal, uses that sign-in.
- A connection that names a second account is refused, and the message names both. For example:

  ```
  The connection 'crm' signs in with the Kerberos account 'reports' (svc-reports@CORP.EXAMPLE.COM), and this process already signs in as
  'etl' (svc-etl@CORP.EXAMPLE.COM) for The connection 'warehouse'.
  ```

  Bind the connections of one process to the same account, or run the work that needs the other account in a process of its own (on the Runner,
  a task of its own).

### The ticket of a task

The Runner runs each task in a process of its own. A task whose connections name a Kerberos account gets a ticket of that account, and never its keytab:

1. Before the task's process starts, the Runner reads the account's keytab into a folder of its own on memory-backed storage and runs `kinit` into a
   ticket cache in a second folder, beside a `krb5.conf`.
2. The Runner deletes the keytab's folder.
3. The task's process starts with `KRB5CCNAME` and `KRB5_CONFIG` pointing at the second folder, and `DBDATAKIT_KERBEROS_ACCOUNT` naming the account.
   The Runner never passes `KRB5_KTNAME` or `KRB5_CLIENT_KTNAME` to a task, even when its own process has them.
4. Every hour while the task runs, the Runner reads the keytab again and replaces the ticket cache with a new ticket. A renewal that fails is a
   warning in the run's log, and the task keeps the ticket it has.
5. When the task ends, the Runner deletes the folder.

Each read of the keytab is a `kerberos.keytab.read` line on the Runner's audit, with the task as its purpose.

A task whose connections name two accounts does not start. The run fails before a process exists, and the message names each account and the slots
and connections that name it. Two names of the same principal are one account.

### The state login

A service's state database on SQL Server or PostgreSQL can sign in with a Kerberos account. The connection names the account with `Kerberos Account`:

```yaml
state:
  engine: postgres
  connection: Host=pg.corp.example.com;Database=dbdatakit_runner;Kerberos Account=state
```

The service opens its state before it can read its other secrets, so the state login's account is kept in the service's own secret store, under the
service part `server`:

- `dbdatakit:server:kerberos:<name>:keytab`
- `dbdatakit:server:kerberos:<name>:account`

An administrator makes it on the service's machine with the program's `secret kerberos` command. The command asks for the account's password without echo,
signs in to prove it and stores the keytab:

```
$ sudo dbdatakit runner secret kerberos state --account svc-dbdatakit --domain corp.example.com
Password of svc-dbdatakit@CORP.EXAMPLE.COM:
made the keytab of svc-dbdatakit@CORP.EXAMPLE.COM (key version 2) as dbdatakit:server:kerberos:state:keytab; the state login names it with 'Kerberos Account=state'
```

A script pipes the password in instead of typing it. `--kdc <host[:port]>` names a domain controller to ask, once for each, when the domain's DNS records cannot be found from the machine.

The state login is the service's one account: the service's process signs in as it ([One account per process](#one-account-per-process)). On the
Runner and the Gateway, a connection that names another account is then refused. Use the state login's account for those connections too, or give
the state a login of its own (a password).

## Windows sign-in on Linux

People sign in at the identity home, the Gateway's identity module, with their Windows account: the browser sends a Kerberos ticket for the home's
address, and the home finds the person in the domain. On Windows the Gateway takes the ticket as the account it runs as. On Linux it takes the ticket
with one of its Kerberos accounts, and reads the person's groups from the domain's directory over LDAP.

### Setting it up on Linux

1. Pick the domain account the home takes tickets as (`svc-dbdatakit-web`). Register the SPN of the address people open, and allow AES only:

   ```
   setspn -S HTTP/identity.corp.example.com svc-dbdatakit-web
   Set-ADUser svc-dbdatakit-web -Replace @{'msDS-SupportedEncryptionTypes'=24}
   ```

   Set the account's password after changing `msDS-SupportedEncryptionTypes`, so the domain makes its AES keys.
2. Make it one of the Gateway's Kerberos accounts ([Making an account](#making-an-account)), with `HTTP/identity.corp.example.com` among its
   service names.
3. Name it in the Gateway's `server.yaml`:

   ```yaml
   identity:
     windows:
       enabled: true
       kerberosAccount: web
       ldap: [dc1.corp.example.com]
   ```

   `ldap` lists the domain controllers to read groups from, by the names their SPNs carry (`dc1.corp.example.com`, or `host:port`). Without it, the
   Gateway asks the account's KDCs, else the domain's name.
4. People's browsers must send tickets to the address: in Chrome and Edge, the policy `AuthServerAllowlist` lists it; in Firefox,
   `network.negotiate-auth.trusted-uris`.

The Gateway's machine needs MIT Kerberos, OpenLDAP's library and Cyrus SASL's GSSAPI module (Debian and Ubuntu: `krb5-user`, `ldap-utils`, which brings the library, and
`libsasl2-modules-gssapi-mit`). The suite's container images include them.

On Windows, `kerberosAccount` and `ldap` are refused, because the Gateway takes tickets as the account it runs as and reads groups from Windows.
On Linux, `identity.windows.enabled` without `kerberosAccount` is refused, and the message names the setting.
The card **Signing in from outside** of the Gateway's **Identity home** page sets all three.

### What happens at a sign-in

1. The person clicks **Sign in with Windows**. The home answers `401` with `WWW-Authenticate: Negotiate`, and the browser sends a ticket.
2. At the first sign-in, the Gateway signs in to the domain as the account. It checks over LDAP that the account's `msDS-SupportedEncryptionTypes`
   allows AES, and that the account holds the SPN `HTTP/<the home's host>`. A problem is logged at start and shown at every sign-in until it is
   fixed.
3. The home reads the browser's token before taking it:
   - An NTLM token is refused. A browser sends NTLM when it gets no Kerberos ticket for the address: the page says to check the SPN and the
     browser's setting for the site.
   - A ticket encrypted with arcfour-hmac is refused. The page names the account and says to set `msDS-SupportedEncryptionTypes` to 24.
4. The home takes the ticket with the account's keytab. A ticket the keytab cannot open (another SPN, an old key version) is refused, and the page
   gives the reason.
5. The home reads the person from the directory, signed in as the account: the SID, `sAMAccountName`, `userPrincipalName`, and the groups in
   `tokenGroups`. The groups are nested groups too, and the primary group (`Domain Users`). Each group is recorded twice, as its SID and as
   `DOMAIN\name`, so `identity map-group --source windows` can name it either way.
6. The SID is the person's credential at the home, and the UPN is their address.

Example: Ana is in `CORP\dw-readers`, mapped to the role `operator` on the server `build-1`:

```
sudo dbdatakit gateway identity map-group --source windows --group 'CORP\dw-readers' --server build-1 --roles operator
```

She opens `https://identity.corp.example.com`, clicks **Sign in with Windows**, and reaches the console with `operator` on `build-1`.

### The account is the Gateway's one account

The Windows sign-in signs the Gateway's process in as its account when the Gateway starts ([One account per process](#one-account-per-process)),
because the home reads people's groups over LDAP with the process's ticket. A data source that names
another Kerberos account is then refused, and the message names both. Bind the data sources that sign in with a Kerberos account to the same account,
or give them a password login.
