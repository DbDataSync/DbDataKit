# TRUST-2 (work in progress)

Every call between trusted suite peers on the standard, and the schemes it replaces removed.

## Order (adapter first)

1. Servers' management listeners (Runner, Workspace, Gateway, ODBC proxy) present their suite certificate and take a peer's client
   certificate; the console's token is checked against the console key of the policy, with the server's own certificate's ceiling,
   and only from a connection whose certificate is the console's.
2. The console calls each server over mutual TLS, expecting the server's kind, group and instance; the trust list and its rollover go.
3. The host's calls to the console use its suite certificate on the console's listener for peers; the signed requests go.
4. The Runner's calls to a Gateway (data changes, lineage) use the standard and the policy; the code pairing goes.
5. The ODBC proxy takes only suite certificates and decides each source read by the policy; the grant goes.
6. The command lines that used codes use a person's access token.
7. Pairing codes, announcements, the bundle, the removed commands and screens go; the console's policy screen; the docs.

## Built so far

Nothing yet.

## Choices made

## Open questions
