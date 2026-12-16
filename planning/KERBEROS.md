# KERBEROS: Kerberos from the containers

## Goal

The suite in its Linux containers signs in to SQL Server, PostgreSQL and HTTP as a domain service account, from a keytab of AES keys made from the
account's password, and on Linux the console and the Gateway accept people's Windows sign-in with the same keytab. The overall design is the plan
[CONTAINERS](plans/CONTAINERS.md) and its [direction](plans/CONTAINERS/DIRECTION.md).

## What exists today

- Kerberos accounts (`docs/kerberos.md`): an administrator enters a domain account and its password once on the Runner's or the Gateway's screen
  (`/api/v1/kerberos/accounts`); the service keeps a keytab of the account's AES keys in its secret store, records the key version and the
  password's expiry the KDC reports, audits each read of a keytab, and writes a keytab only to memory-backed storage with a `krb5.conf` beside it
  (`KerberosAccounts.OpenFilesAsync` in `Shared/src/DbDataKit.Kerberos`). No connection signs in with an account yet.
- Windows sign-in to databases works only for a service running on Windows as a Windows account.
- `Identity.Windows` has a Kerberos path with a keytab on Linux for people signing in; it was never run (`DbDataGateway/README.md`). The Gateway's and
  the console's Windows sign-in (Negotiate) maps roles from group SIDs (`docs/suite-listeners-and-auth.md`, "Windows sign-in").
- The `smb` connection kind (`Shared/src/DbDataKit.Connections.Files/Smb.cs`) reaches a share by its UNC path as the Windows account the service runs
  as; it works only on Windows.
- Whether Kerberos works inside a container is checked by the spike in CI, against testenv's Samba AD domain (the job `spike-images` of
  `sandbox-wslc.yml`), and in the test-domain lab against a real domain controller and wslc (`planning/plans/CONTAINERS/SPIKE.md`, "What the lab
  found (domain)"). In the lab, inside wslc: a keytab made from the service account's password gives an AES-256 ticket with `kinit -k`; SQL Server on
  another machine accepts the account's login with that ticket, and IIS answers 200 to a Negotiate sign-in; the LDAP sign-in fails with `A local error
  occurred`; and the container's Negotiate endpoint answers 500 to a person's ticket, which the KDC issued for the SPN on the service account. The 500 is
  a `NullReferenceException` in ASP.NET Core's `LdapAdapter.RetrieveClaimsAsync`, the step that reads the person's groups from LDAP, a known problem of
  recent ASP.NET Core releases that needs a shim in the suite's own code or a patch from Microsoft (KERBEROS-5). The same package under Docker against the
  same domain controller passes when the LDAP server named is the controller's own name (`dc1.lab.test`) and fails when it is the domain's name
  (`lab.test`); the spike had no setting for the LDAP server and most likely used the domain's name under wslc, which is not yet tested (KERBEROS-3
  reads LDAP from a domain controller's name). A container cannot reach SQL Server or IIS on the machine it runs on by that machine's name.

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| KERBEROS-3 | SQL Server, PostgreSQL and HTTP connections, and the state database's login, sign in with a Kerberos account; a process signs in as one account and refuses a second, naming both; the Runner runs `kinit` and gives each task process only the ticket cache of the account its connections name, never the keytab | none | M | a test signs in to PostgreSQL with GSSAPI against a test domain in `testenv`; the second-account refusal has a test; a test checks that a task process gets a ticket cache and no keytab |
| KERBEROS-5 | Windows sign-in for people on Linux: the console and the Gateway accept Kerberos tickets for an SPN registered on a Kerberos account (`HTTP/<name>`, registered once by a domain administrator), from the keytab with an entry per SPN; the person's groups are read with an LDAP (GSSAPI) bind, so roles map from group SIDs as on Windows; a service behind the Windows front takes the front's signed identity through the same path; the account's AES setting (`msDS-SupportedEncryptionTypes`) is checked and named when it is missing. NTLM is not offered on Linux. ASP.NET Core's Negotiate handler fails with a `NullReferenceException` in `LdapAdapter.RetrieveClaimsAsync` (an answer of 500) for a person in no group but their primary one (found by the spike against Samba AD), so the groups are read by the suite's own LDAP call or the case is guarded | none | M | a test against testenv's `samba-ad` domain controller signs a person in with a Kerberos ticket and maps a role from a group, and signs in a person in no group but their primary one; a ticket encrypted with RC4 is refused naming the account setting |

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

- `testenv`'s `samba-ad` profile (`docs/testing-environment.md`, "The test domain (Samba AD)"): the test domain for KERBEROS-3 and KERBEROS-5.
- TRUSTZONES-12: the keytab secret (`dbdatakit:<service>:kerberos:<name>:keytab`) gets the expiry every secret gets, set to the password's expiry
  that the account's description already records (`password_expires`), so the warning before it expires covers Kerberos accounts.
- CTRHOST-2: the host service on Windows gives a service the machine's domain, which the Kerberos accounts card then fills in; today the
  administrator enters it.

## Proposed decisions

## Shared areas touched

- `DbDataKit.Connections*`, `DbDataKit.Secrets*`, `DbDataKit.Runner`, `DbDataKit.Identity`, `DbDataKit.Web` (sign-in), `testenv/`,
  `docs/ui-editors.md`.
