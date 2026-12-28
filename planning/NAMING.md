# NAMING: clear names for the suite's services

<!-- reviewed: 2026-12-24 -->

## Goal

Each service has a name a reader understands without a definition, and every doc, screen, program and code name uses it. The owner finds
several of today's names ambiguous: the host service, the console and the control service (one program, `dbdatakit-console`, serves the console's
screens and is called the control service), the Gateway, and the signer, which is the suite's certificate authority and signs the trust policy.
This is not urgent.

## What exists today

The names and what each service does are in `docs/architecture.md`, "Terms" and "The application services". The `writing` skill says a term
carries its meaning on its own.

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| NAMING-1 | **Choose the names with the owner** (owner, 2026-12-24): for each service, its role in a sentence, the names it is known by today (programs, images, screens, docs), and two or three candidates, brought to the owner as one proposal per service. | | S | Checked by hand: the owner has answered each proposal. |
| NAMING-2 | **Apply the chosen names** (owner, 2026-12-24): programs, images, containers, screens, docs and code names, with no old names kept working; the release notes say so. | NAMING-1 | L | The suites pass, and a repository check that lists the old names (as exact program, image and code names) fails if one comes back. |

## Proposed decisions

None.
