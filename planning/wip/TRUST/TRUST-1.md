# TRUST-1: the signer (work in progress), step 2

Branch `backup/trust-1-2`, from `backup/trust-1` (step 1, PR #710). Each step merges into `dev` on its own pull request; the console works at
every step.

## Step 2: the signer in its own container

- The program `dbdatakit-signer` (`SuiteSigner` behind the relay's second socket) and its image, released with the services (TRUST-P8).
- The host starts it on the console's machine with no network, a host folder of its own and its own key from the host; the host API call
  `signer`, which only the console's container may make, carries one `signer/1` line to the signer's socket and its answer back.
- The console uses `HostSignerChannel` where its host runs a signer, and the signer in its own process otherwise (a console outside a host).
- The keys and the records move once from the console's store and volume to the signer's folder, by the host on the machine (TRUST-P7).
- `dbdatakit signer export-root`, `replace-keys`, `confirm-restore` and `revoke-console` on the signer's machine; setup does not finish until
  the root is exported.
- An upgrade's way back leaves the signer's folder alone; the host writes a sealed copy of the records each day (TRUST-P9).

## Built so far

Nothing in code yet: the proposals and the owner-only text below.

## Choices made

## Open questions

- Text for owner-only files, sent to the session: the `DbDataSigner/` row of CLAUDE.md's folder table and the line in docs/architecture.md,
  "How our code calls our code".
