# CTRIMAGE-1: a Samba AD domain controller in CI for the spike's Kerberos checks (work in progress)

## Built so far

- testenv profile `samba-ad` (`testenv/samba-ad`): Ubuntu 24.04's Samba as an AD DC, realm DBKIT.TEST, provisioned at the first start with
  svc-dbdatakit (AES only, SPN HTTP/app.dbkit.test, in dbkit-services) and ana in dbkit-readers; `testenv.sh env` prints its variables.
- The probe: `kerberos as-user`, `negotiate-serve --ldap-server`, LDAPSASL_NOCANON for LDAP's GSSAPI bind, the body in `kerberos http`.
- `linux-check.sh` runs without questions against a Docker network (`--network`, `--kdc`, `--ldap-server`, `--password-file`, `--user`), and
  `linux-results.py` writes the records S11, S19, S20, S21 and S23 (source `linux`).
- CI: the `spike-images` job starts the DC and runs `linux-check.sh` against it.
- Run here: S19, S20 (LDAP tokenGroups, HTTP Negotiate) and S21 pass against the testenv DC.

## Not built yet

- The CI run of the Samba steps; the docs of the profile; SPIKE.md's table and the task's Done-when.
- PostgreSQL with GSSAPI and SQL Server with AD sign-in against the DC.

## Defaults taken

- The DC image is built from Ubuntu's own image and Samba packages (no maintained public Samba AD DC image exists).
