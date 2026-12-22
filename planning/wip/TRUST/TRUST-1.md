# TRUST-1 work in progress

## Built so far

- `Shared/src/DbDataKit.Trust`: names, authority, credential, peer check, policy (trust-policy/1), signed bundle (trust-bundle/1), the part's trust folder, the calls that carry their own proof and the keeper; tests in `Shared/tests/DbDataKit.Trust.Tests`.

## Not built yet

- the console's authority, issue at join and host join, renew and bundle routes, revocation on forget, policy from the configuration repository
- the parts keeping their certificate and running the keeper; the host
- docs, formats.json, ui-editors.md

## Choices

- Renewal and bundle fetch are calls that carry their own proof (the current certificate and a signature with its key), not mutual TLS: the Windows front ends the console's TLS for parts on other machines. Example: a Runner on srv-2 reaches the console through the front on the Windows machine; its renewal still proves its key. (significant: TRUST-P1)
- Revocation is by serial number; forgetting an instance revokes every certificate the console issued for it.
