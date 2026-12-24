# OPENBAO-2, step 3: each node's vault certificate from the signer

Built: the signer's call `vault`, the console's route `POST /api/v1/trust/vault`, `SuiteTrustKeeper.VaultCertificateAsync`, `HostVaultCertificate`,
the renewed certificate written into the running node with SIGHUP, revocation with the host and by a policy that drops the node, the host's
suite name in its config report, `check_conflict_markers.py`.

Choices (written into docs/vaults.md "The node's certificate"):
- The console knows the host of its own machine by the host's report (`machine.host`); a zone that names no machine has its node there.
- The host asks again with its own certificate for a renewal (no second renewal path).
- The certificate names the machine only.
