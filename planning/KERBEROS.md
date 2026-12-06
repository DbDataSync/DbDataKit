# KERBEROS: Kerberos and SMB from the containers

## Goal

The suite in its Linux containers signs in to SQL Server, PostgreSQL, HTTP and SMB as a domain service account, from a keytab of AES keys made from
the account's password. The overall design is the plan [CONTAINERS](plans/CONTAINERS.md) and its [direction](plans/CONTAINERS/DIRECTION.md).

## What exists today

- Windows sign-in to databases works only for a service running on Windows as a Windows account.
- `Identity.Windows` has a Kerberos path with a keytab on Linux for people signing in; it was never run (`DbDataGateway/README.md`).
- File connections reach local paths; there is no SMB client.

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| KERBEROS-1 | Check Kerberos from a keytab in a Linux container: a keytab made from a password, `kinit -k`, then SqlClient integrated security, Npgsql GSSAPI, `HttpClient` Negotiate and `libsmbclient`, against a domain controller. The findings go into the plan's direction file | none | S | checked by hand against a test domain, since CI has no domain yet; the result and the steps are in the direction file |
| KERBEROS-2 | A Kerberos account: an administrator enters the account, its domain and its password once; the suite derives the AES keys (no RC4 key), stores the keytab as a secret and discards the password; the domain comes from the host service on Windows or is entered, and its controllers are found by DNS; a console screen edits it | KERBEROS-1 | M | tests derive the keys against RFC 3962's test vectors, and `kinit -k` accepts the keytab in a test |
| KERBEROS-3 | SQL Server, PostgreSQL and HTTP connections sign in with a Kerberos account; a process signs in as one account and refuses a second, naming both; the Runner gives each task process the account its connections name | KERBEROS-2 | M | a test signs in to PostgreSQL with GSSAPI against a test domain in `testenv`; the second-account refusal has a test |
| KERBEROS-4 | SMB file connections through `libsmbclient`, signed in with a Kerberos account, with no mount and no added capability | KERBEROS-2 | M | tests read, write and list a share of a Samba container in `testenv` |

## Open designs

- gMSA accounts: the host service on Windows reads the managed password from the domain and refreshes the keytab before it changes.

## Needs from other subjects

## Proposed decisions

## Shared areas touched

- `DbDataKit.Connections*`, `DbDataKit.Secrets*`, `DbDataKit.Runner`, `testenv/`, `docs/ui-editors.md`.
