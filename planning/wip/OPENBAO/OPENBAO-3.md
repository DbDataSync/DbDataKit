# OPENBAO-3: work in progress

Branch `backup/openbao-3`. The task is split into steps, each merged into `dev` on its own and leaving it green.

## Steps

1. Done, merged (#831): a service presents its issuing certificate when it signs in.
2. **The reconciler** (this step): the kind `reconciler`, issued by the signer to the host of each machine that holds a node of the zone (the same
   checks as a node's certificate, revoked with the host or when the policy drops the node); the zone's part of the policy (`reconciler/<zone>`);
   the host writes each reading group's ACL policy and certificate role from that part (`HostVaultReconciler`, `HostVaultRules`); the set-up mounts
   the key-value engine `secret`. A refused sign-in names the secret it was for.
3. Secret writes from the console through the signer, the browser's encryption to the zone's transit key.
4. The logins move: Runner group logins, the ODBC proxy's logins, the Gateway's group secrets, the other protocol secrets.
5. Expiry dates on secrets and on a service's start-up secrets.

## Choices made in step 2 (to go into docs/vaults.md)

- Names: each reading group's ACL policy and role is `dbdatakit-read-<kind>-<group>` (`dbdatakit-read-gateway` for a rule on every group of a
  kind). The reconciler removes only names with that prefix, so it never touches `dbdatakit-nodes` or `dbdatakit-reconciler`.
- A secret the policy names is the path of the same name in the zone's key-value engine `secret` (`connections/erp/login`).
- Every host that holds a node of the zone runs the reconciler, every 10 minutes and at once after the set-up or a new reconciler certificate.
- The reconciler does not keep the part; it fetches it each pass. Through a console outage the cluster keeps the rules written last.
- The copy rules into a zone are not in the zone's part yet: the policy has no per-secret copy rules until OPENBAO-4 defines them.
