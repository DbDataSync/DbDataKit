# TRUST-1: the signer (work in progress)

Branch `backup/trust-1` (later steps `backup/trust-1-2`, `-3`, ...). Each step merges into `dev` on its own pull request; the console works at every step.

## Steps

1. **The signer's rules, in the console's process** (this branch): `Shared/src/DbDataKit.Signer` holds the issuing and policy keys and its own
   records (join tokens it recorded, certificates it issued, the policy's number), and decides by them: a certificate only for a token it recorded,
   with the token's proof checked by the signer; renewals against the peer's signed request and its own list; the policy numbered and signed
   only when it reads. The console calls it through the signer's protocol (`signer/1`, one JSON object per line) on an in-process channel.
2. The signer's container: a program and image, started by the host with no network, reached by the host API call `signer` from the console's
   container only; keys and records moved there; `trust export-root` and `trust replace-keys` on the signer's machine; setup waits for the root's export.
3. Approvers and approvals: the signer's approver list, passkey assertions over a change's digest, widening policy changes needing a second
   administrator, the journal on the signer's host; a fresh passkey sign-in for the sensitive actions.
4. The management key (an hour) and the publisher key in the signer; the identity home's signed sign-in checked by servers.
5. Joins through the machine's host signed with the machine key; zones' parts of the policy; the stale ceiling per group and a policy imported from a file;
   `dbdatakit status` links and the console's record of each peer's last fetch.

## Built so far

(nothing yet)

## Choices made

## Open questions
