# KERBEROS-2: work in progress

## Built so far

- `Shared/src/DbDataKit.Kerberos`: AES keys from a password (moved from the spike), AES-CTS-HMAC-SHA1-96, MIT's keytab format (moved), the AS
  exchange with the KDC (salt from ETYPE-INFO2, key version from the AS reply, password expiry), KDCs by DNS SRV (moved from the spike), the
  account kept as two secrets (`...:kerberos:<name>:keytab` and `:account`), audited reads, files in memory-backed storage only, the HTTP-agnostic
  calls `/api/v1/kerberos/accounts`.
- Tests: RFC 3961/3962 vectors, a fake KDC, the test domain (kinit -k accepts the keytab).

## Not built yet

- The Runner's and the Gateway's routes; the console screen; the CI job; docs, formats.json, ui-editors.md, release notes; planning updates.

## Choices (each with an example)

- The key version and salt come from the suite's own AS exchange, not MIT's `kvno`: an administrator adds the person-like account `etl-svc`, which has
  no SPN; `kvno etl-svc@CORP` fails ("Server not found"), the AS exchange answers version 3.
