# TRUST-6 (work in progress on backup/trust-9)

Built so far: nothing yet. TRUST-5 is done on this branch; TRUST-6 and TRUST-7 follow on the same branch.

Choices so far:
- A held number at or above the signer's own is taken only with a proof signed by the peer's certificate key; one without it, or far above the
  time, is not taken, and the policy is still signed (so a peer after replace-keys is not cut off from its next policy).
