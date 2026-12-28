# OPENBAO-6 work in progress

Built so far:
- The node's listener takes only a caller with a certificate under the suite's root (`tls_require_and_verify_client_cert = true`), at every
  stage, not only before the set-up; the configuration is part of the container's fingerprint, so a running node is made again with it.
- The signer call `seal-state` and the console route `/api/v1/trust/vault/seal/state`: any host of a zone asks whether the first node's host
  recorded the set-up.
- The first node's host refuses a cluster found initialised with no recovery key kept and no record of a set-up (error in its log); every host's
  reconciler writes rules only once the set-up is recorded, and fails `vault-rules` as an error at once for a refused cluster.

Not yet: Docker runs of the real-node tests, the console build and test, docs, release note, removing the row.

Choices:
- Client certificate always required, not only until set-up: a person who calls the node's API from outside now needs a suite certificate; the
  host, the joining nodes and the services all present one. Example: `bao operator generate-root` run from an administrator's laptop against
  `https://runner-1.example.com:8200` fails at TLS; run inside the node's container it presents the node's certificate.
