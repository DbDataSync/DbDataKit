# OPENBAO-3: work in progress

Branch `backup/openbao-3`. The task is split into steps, each merged into `dev` on its own and leaving it green.

## Steps

1. **A service presents its issuing certificate when it signs in** (this step). `SuiteCredential.ClientContext` in `DbDataKit.Trust` replaces
   `HostVaultSetUp.ClientContext`; the vault provider's OpenBao client presents the service's certificate with its issuing certificate
   (`HttpConnectionOptions.ClientCertificateContext`). Docker test: a Runner's certificate signs in to a real node at a role that trusts only the
   suite's root, reads what the role's policy grants and is refused another secret; another group is refused the sign-in.
2. The reconciler: the kind `reconciler` issued by the signer to the hosts of a zone's node machines, the zone's part of the policy, and the
   rules written from it.
3. Secret writes from the console through the signer, the browser's encryption to the zone's transit key.
4. The logins move: Runner group logins, the ODBC proxy's logins, the Gateway's group secrets, the other protocol secrets.
5. Expiry dates on secrets and on a service's start-up secrets.

## Built so far

Step 1 (not yet pushed when this line was written).
