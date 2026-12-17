# IDENTITY-1 work in progress

## Built so far

- Gateway: the identity home is on in every Gateway that serves https; `identity.enabled` is refused with a message naming the setting.
  `GET /api/v1/identity/home` on the management API gives the issuer, the home's port and the certificate fingerprint.
- Home invitations carry grants (app and server roles), applied when the invitation is redeemed.
- Console: federation always registered; the home is the first Gateway that joins (`ConsoleHome`), its OpenID client created over the join and the
  client secret kept in the console's encrypted secret store (`dbdatakit:server:identity-home:client-secret`). Federated people live in the
  federation module's own tables; the console's account table keeps only local (break-glass) accounts.
- Removed: `--identity-home*` flags, `IdentityHomeSettings`, `HomeTrust`.

## Not built yet

- Compile and tests; break-glass-only role rule for console invitations; Users screen editing the home; trust pass calling the home setup;
  host default publish 7820; container end-to-end test and CI step; docs; release notes.

## Choices

- The home is the first Gateway joined. Example: an administrator joins gateway-a then gateway-b; people sign in through gateway-a's home.
- A Gateway with `tls.mode: none` has no home (it serves no management API either).
