# TRUST-6 and TRUST-7 (work in progress on backup/trust-9)

Built: TRUST-5 (fingerprints in the issued list), TRUST-7 (a proof names its call and name; nonces kept in the signer's records; the answering
host checks a seal request's time). Left: TRUST-6 (the held number proved by the peer), the console suite's run, the checks.

Choices so far:
- TRUST-7 was built before TRUST-6, because TRUST-6's proof is a proof of the call `held`.
- A held number at or above the signer's own is taken only with a proof signed by the peer's certificate key; one without it, or far above the
  time, is not taken, and the policy is still signed (so a peer after replace-keys is not cut off from its next policy).
