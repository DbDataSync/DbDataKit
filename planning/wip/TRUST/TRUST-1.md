# TRUST-1 part A: keys out of the console (work in progress)

## Built so far

Nothing yet.

## Plan

- The signer holds the publisher key and signs a one-hour management key for the console (`management-key/1`), over a request signed with the
  key of the console's own certificate; the console keeps its Ed25519 key in memory only and sends the grant in each token's header.
- The published policy names the publisher keys (`publishers`), the signer's current one and those it replaced; a group takes a version signed
  by a key the policy names; the trust store (`definition_publisher_key`) and `ConsoleTrust` go; the Publishers screens show the policy's keys.
- `dbdatakit signer revoke-console` revokes the console's own certificate, so a console that lost its key is issued a new one.

## Choices

(filled in as they are made)

## Open questions

(none yet)
