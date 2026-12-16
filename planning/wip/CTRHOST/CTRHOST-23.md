# CTRHOST-23: signed releases, checked before anything runs

## Built so far

- Nothing yet: the design below is what is being built.

## Design being built

- The release job (`suite-release.yml`, job `host`) makes one GitHub artifact attestation (`actions/attest-build-provenance`) whose subjects are the
  host's zip, `images.json`, `SHA256SUMS` and every image of `images.json` by its digest, and attaches its Sigstore bundle to the release as
  `release.sigstore.json`. A dry run makes none.
- The trust is one file, `dist/release-trust.json`: the signer (repository, workflow, ref, issuer) and Sigstore's trusted root. The host program
  embeds it; `dist.py` binds it into `install.sh`.
- The host verifies the bundle itself (no `gh`, no `cosign`): the certificate chains to Fulcio's root at the time the log gives, names the
  repository's release workflow on `main`, the DSSE signature checks, and the log's signed entry timestamp (or a timestamp authority's token and an
  inclusion proof) checks; then each file and image must be a subject.
- `install.sh` checks the same with `openssl` before it copies anything.

## Choices made (with examples)

## Open questions
