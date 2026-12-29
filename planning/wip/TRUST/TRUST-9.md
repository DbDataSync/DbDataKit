# TRUST-9: replaced keys are retired (work in progress)

## Built so far

- `key-list/1` (`SuiteKeyList`): the root signs a numbered list of the issuing key, the policy key and the publisher key, at the signer's first start
  and at each `replace-keys`. Every policy carries it; a peer keeps the highest number in `keys.json` and refuses a policy, a management key, a version
  or a certificate made with a key not on it, the console's included. A policy with no key list is refused, naming the signer's `replace-keys`.
- The console serves the key list to anyone on its listener for peers (`GET /api/v1/trust/keys`); each keeper reads it before it renews.
- The zone's reconciler sets every certificate role (read roles, `dbdatakit-nodes`, `dbdatakit-reconciler`) to the listed issuing certificate each
  pass, the reconciler's own role last; the host then renews the reconciler's certificate and looks again.

## Not built yet

- Tests (Trust, Signer, Host Docker), docs, formats.json, ui-editors, release notes, TRUST.md row.

## Choices

- The console's renewal route still takes a certificate made with a replaced issuing key, so a peer can renew after `replace-keys`. Example: an
  administrator runs `replace-keys`; a Runner's next keeper pass reads key list 2, renews with its old certificate, and calls with the new one.
