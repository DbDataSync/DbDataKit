# OPENBAO-2, step 4: the seal key

Built: `VaultSealKey` (ECDH P-256, HKDF, AES-GCM), the signer's call `seal` and its `seals` records, the console's three seal routes with an
in-memory queue, `HostVaultSealKey` (ask, give), wired in `ServiceHost` and `HostProgram`.

Choices (written into docs/vaults.md, "The seal key"):
- Host to host goes through the console's listener for peers, never a new listener on hosts; the giving host checks the request itself.
- The first node is the zone's first voter, or its node on the console's machine.
- Until the cluster is set up the first host may get a new key again (lost answer); the set-up mark comes with the cluster's initialisation.
