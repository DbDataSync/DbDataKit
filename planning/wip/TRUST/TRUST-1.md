# TRUST-1 follow-up (parts A and B review)

Built so far: the proxy's part limited to read-through-any-proxy rules of callers in its zones (test), call rules across zones documented,
docs fixed (suite-trust, Web README, backup-and-recovery with RecoveryFiles, host-service), planning (TRUST, OPENBAO, BACKUPRESTORE).

Not built: checks and suites not yet run.

Choices:
- The console's `trust/` row does not list `links.json`: the console keeps its book at the volume's root, which has its own row.
