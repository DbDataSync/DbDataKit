# SANDBOX batch 2: SANDBOX-7, -8, -13, -31, -33

## Built

- SANDBOX-31: address patterns and checked redirects (docs/integrations.md, "Which hosts an HTTP connection may reach").
- SANDBOX-33: the record of an open connection given to an unsandboxed task (same section).

## Left

- SANDBOX-13, SANDBOX-7, SANDBOX-8.

## Choices (written into the docs)

- An entry with no port covers the scheme's default port only; `/` and `/*` mean every path; `*` alone covers any https address.
- The endpoint's host outside its path is reached when an entry of `extra` lists it.
- A client certificate follows only `sign_in` entries with no path (it is offered per host).
