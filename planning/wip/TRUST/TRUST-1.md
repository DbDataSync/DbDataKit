# TRUST-1: the signer (work in progress), step 2

Branch `backup/trust-1-2`, from `backup/trust-1` (step 1, PR #710). Each step merges into `dev` on its own pull request; the console works at
every step.

## Step 2: the signer in its own container

What this step builds (the design, as it stands):

- **The program.** The host's own program runs the signer: `dbdatakit signer serve` in a container made from the host's image (TRUST-P8, now
  recommending B). It opens its secret store in `/data/secrets` with the key the host gives its container through its endpoint (`key`, as every
  service container gets its key), keeps its records in `/data/records`, and answers `signer/1` on the socket
  `/tmp/dbdatakit-host/signer.sock` in its container.
- **The container.** `dbdatakit-signer`, on the machine whose host runs the console and runs from its image: the host's image, account 10105,
  no network (`NetworkMode: none`), read-only root, in-memory `/tmp`, every capability dropped, `no-new-privileges`, the host folder
  `<folders>/signer` at `/data` and the relay folder read-only. No published port, no volume, no other mount.
- **The way in.** The host's relay in the signer's container carries the host's connections to `signer.sock` (the relay's second socket, as for
  runs). The console's container asks the host API `{"api":2,"call":"signer"}`; the host answers `{"signer":true}` and from then on pipes that
  connection to the signer. No other container may make the call; the signer's container may ask `key` only.
- **The console.** It uses the signer through its host when its host answers the call `signer`, and the signer in its own process otherwise (a
  console outside a host, or a host that does not run from its image). `trust status` names which.
- **The hand-over (TRUST-P7, now recommending C).** A console that finds its host runs a signer and still holds the signer's keys and records in
  its own volume hands them to the signer with the call `hand-over`, then deletes its copies. The signer takes them only while it has issued no
  certificate and signed no policy; once it has, it refuses, so a console can never replace the signer's keys.
- **The way back** of an upgrade copies the services' host folders, and the signer's is not one of them, so it is never rolled back.

Later steps: the root ceremonies and `confirm-restore` and `revoke-console` as `dbdatakit signer ...` on the signer's machine and setup waiting for
the root export (step 3); the daily sealed copy of the records (TRUST-P9, step 4); approvals, passkeys, the publisher keys in the policy (step 5 on).

## Built so far

Nothing in code yet.

## Choices made

- The signer's protocol takes lines of up to 4 MiB: the hand-over carries the whole records file.

## Open questions

- Text for owner-only files: with TRUST-P8 B there is no `DbDataSigner/` folder; the DbDataHost row of CLAUDE.md's table would read "the host's
  program, its relay, the signer it runs and its command line", and docs/architecture.md, "How our code calls our code", gets the line about the
  signer holding the keys in its own container.
