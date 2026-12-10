# KERBEROS: Kerberos from the containers

## Goal

The suite in its Linux containers signs in to SQL Server, PostgreSQL and HTTP as a domain service account, from a keytab of AES keys made from the
account's password, and on Linux the console and the Gateway accept people's Windows sign-in with the same keytab. The overall design is the plan
[CONTAINERS](plans/CONTAINERS.md) and its [direction](plans/CONTAINERS/DIRECTION.md).

## What exists today

- Windows sign-in to databases works only for a service running on Windows as a Windows account.
- `Identity.Windows` has a Kerberos path with a keytab on Linux for people signing in; it was never run (`DbDataGateway/README.md`). The Gateway's and
  the console's Windows sign-in (Negotiate) maps roles from group SIDs (`docs/suite-listeners-and-auth.md`, "Windows sign-in").
- The `smb` connection kind (`Shared/src/DbDataKit.Connections.Files/Smb.cs`) reaches a share by its UNC path as the Windows account the service runs
  as; it works only on Windows.
- Whether Kerberos works inside a container is checked by the spike in CI, against testenv's Samba AD domain (the job `spike-images` of
  `sandbox-wslc.yml`); inside wslc on a domain-joined host, by the owner's run of the spike (CTRIMAGE-12).

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| KERBEROS-2 | A Kerberos account: an administrator enters the account, its domain and its password once; the suite derives the AES keys (no RC4 key), stores the keytab as a secret in the Runner's or the Gateway's store (never the console's or the Workspace's) and discards the password; each read of the keytab is audited; when used it is written only to memory-backed storage; it has an expiry like any secret (TRUSTZONES-12); the domain comes from the host service on Windows or is entered, and its controllers are found by DNS; a console screen edits it | CTRIMAGE-12 | M | tests derive the keys against RFC 3962's test vectors; `kinit -k` accepts the keytab in a test; a read of the keytab writes an audit entry |
| KERBEROS-3 | SQL Server, PostgreSQL and HTTP connections, and the state database's login, sign in with a Kerberos account; a process signs in as one account and refuses a second, naming both; the Runner runs `kinit` and gives each task process only the ticket cache of the account its connections name, never the keytab | KERBEROS-2 | M | a test signs in to PostgreSQL with GSSAPI against a test domain in `testenv`; the second-account refusal has a test; a test checks that a task process gets a ticket cache and no keytab |
| KERBEROS-5 | Windows sign-in for people on Linux: the console and the Gateway accept Kerberos tickets for an SPN registered on a Kerberos account (`HTTP/<name>`, registered once by a domain administrator), from the keytab with an entry per SPN; the person's groups are read with an LDAP (GSSAPI) bind, so roles map from group SIDs as on Windows; a service behind the Windows front takes the front's signed identity through the same path; the account's AES setting (`msDS-SupportedEncryptionTypes`) is checked and named when it is missing. NTLM is not offered on Linux. ASP.NET Core's Negotiate handler fails with a `NullReferenceException` in `LdapAdapter.RetrieveClaimsAsync` (an answer of 500) for a person in no group but their primary one (found by the spike against Samba AD), so the groups are read by the suite's own LDAP call or the case is guarded | KERBEROS-2 | M | a test against testenv's `samba-ad` domain controller signs a person in with a Kerberos ticket and maps a role from a group, and signs in a person in no group but their primary one; a ticket encrypted with RC4 is refused naming the account setting |

## Open designs

### SMB from the containers

SMB file connections through `libsmbclient`, signed in with a Kerberos account, with no mount and no added capability, replacing the `smb` kind's
Windows implementation and keeping the kind, its format and its failure classes (`SmbFailures`). Later: the owner accepts less SMB support while the
containers land (2026-12-06). Its test would read, write and list a share of a Samba container in `testenv`.

### Later

- gMSA accounts: the host service on Windows reads the managed password from the domain and refreshes the keytab before it changes.
- Kerberos constrained delegation (S4U) from a keytab, so a BI tool's reads run as the person.
- NTLM from a container (`gss-ntlmssp`), for an HTTP system that offers no Kerberos (a report server), if one needs it.

## Needs from other subjects

- CTRIMAGE-12: the spike's Kerberos checks (a keytab made from a password, `kinit -k`, SQL Server, PostgreSQL, HTTP and LDAP sign-in, a ticket
  accepted for an SPN) inside wslc on a domain-joined host; on Linux they run in CI against testenv's Samba AD domain.
- `testenv`'s `samba-ad` profile (`docs/testing-environment.md`, "The test domain (Samba AD)"): the test domain for KERBEROS-3 and KERBEROS-5.

## Proposed decisions

## Shared areas touched

- `DbDataKit.Connections*`, `DbDataKit.Secrets*`, `DbDataKit.Runner`, `DbDataKit.Identity`, `DbDataKit.Web` (sign-in), `testenv/`,
  `docs/ui-editors.md`.
