# KERBEROS-3 (work in progress)

## Built

- `KerberosProcessAccount` (one account per process, refuses a second naming both; same principal under two names is one account),
  `KerberosTicket` (a child's ticket cache + krb5.conf, no keytab; kinit; renewal), `KerberosConnectionString` (`Kerberos Account=` key).
- Connection format: `kerberos_account` on a login (`mode: integrated`, SQL Server and PostgreSQL) and on `sign_in` (`method: integrated`, http
  and report-catalog; `integrated` now also for `http`). The composer signs the process in; PostgreSQL's role defaults to the sAMAccountName.
- Runner: a task whose slots' connections name an account gets its ticket cache; two accounts refused before a process exists; KRB5_KTNAME never
  passed to a task; ticket renewed hourly. Runner process (hosted connections, binding test) signs in from the group's accounts.
- Gateway: data sources with an account (`Kerberos Account=` in the composed string), the process signs in from the Gateway's accounts.
- State login: `Kerberos Account=<name>` in the state connection; the account in the service's own store (`dbdatakit:server:kerberos:...`),
  made with `<program> secret kerberos <name> --account --domain [--kdc] [--stdin]`.

## Left

- tests: runner execution test (task env), loader tests, composer tests; help snapshots; docs; CI job (postgres-gss, hosts line).

## Choices

- Significant: the state login's account kept in each service's own store, the console and the Workspace included (proposal KERBEROS-P1).
