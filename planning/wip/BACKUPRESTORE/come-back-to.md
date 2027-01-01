# Where we paused (2026-12-24)

The owner paused the review of the recovery and backup design and will say when to resume. This is what is left, in order.

1. **The recovery and backup design** (`recovery-design-draft.md` beside this file, reviewed twice by the plan-reviewer). Go through it with the
   owner in batches: batch 1 is "What a service keeps, and how each kind is backed up". Then the backup set, the backup file, the suite's recovery
   key, recovery mode, command forwarding, new commands. Then its proposals BACKUPRESTORE-P1 to P13 (P1, where the recovery passkeys are used,
   is decided only after the whole review; do not ask it before). Then: apply it to `planning/BACKUPRESTORE.md` (an open design and proposals),
   the task-row changes listed in the draft (the signer's records go in the key backup beside its keys: BACKUPRESTORE-7's worker asked
   this as a proposal on PR #778 and it moved into this design; raise it in batch 1), and P12's change to `docs/architecture.md` ("the control service backs up the keys once").
2. **SECURITYREVIEW** (Fable model) starts once the owner approves the design section "The suite's recovery key". It includes the condition on
   OPENBAO-P4's answer A (the reconciler's certificate kind holds only if the review passes it).
3. **Proposals waiting for the owner**, after the design: OPENBAO-P3 (PR #768, being brought up to date and its tests fixed, left open for
   the answer) and CODECLEANUP-P12 (the owner wants more context on each overturned decision before answering). Answered 2026-12-24:
   INTEGRATIONS-P1/P2 (A, renamed `downloaded-dependencies.yaml` with `source_path`/`target_path`; worker merging #755), CODECLEANUP-P13 (A;
   worker applying it). SANDBOX-7 started by a worker.
4. **Open questions to the owner** (2026-12-25): inside a `.deb` only, may a link with an absolute target name a file of the same package
   (built in #777)? Clear the ~7,200 old plan references in the check's baseline now, or let it shrink as files are touched?
5. **The stale-text trial** (DOCSREVIEW-10): the twice-daily scheduled check now runs `scripts/stale_text.py`. Report how it goes; the owner
   decides whether it stays.
6. **NAMING**: service names chosen with the owner, not urgent.
7. **Parked or held by the owner** (do not raise until the owner does): gVisor in the VM (CTRHOST-40, PR #747), the snapshot release
   (CTRHOST-37), the VM slow to stop (CTRHOST-29, -31).
8. **Optional**: the 52 MB binary removed from dev's history is still reachable on GitHub through merged pull request refs (#748 and later);
   only GitHub Support can purge it.
9. **TRUST-P2 and TRUST-P3, explained** (owner, 2026-12-26): answered A as built (the peers' own listener on 7802; the joining peer reads the root
   first and checks its fingerprint), and the owner wants to talk them through to understand them better. Where they are now: `docs/suite-trust.md`,
   "Joining" and "The console's listener for trusted suite peers".
10. **Report catalog design, review again** (owner, 2026-12-27): "we definitely need a review of this later. The publishing option has a smell to
    it, and this version has a different smell to it." Today's answer (B, for now): every source is an `IReportCatalogProvider` merged into one list;
    our documents stay `ViewsCatalog`; an outside server's catalog becomes a Store entity with row rules. The rejected option copied our documents
    into a catalog entity at publish. `planning/REPORTCATALOGS.md`, "Open designs".
11. **The host's suite key in the recovery design.** Since TRUST-4 (PR #843) the host keeps its suite key wrapped under its master key in
    `host-keys/suite/key.json`; `suite/key.pem` is refused. The draft still calls it a plain PEM file (lines 43–44) and lists it as a gap (650–651),
    and `planning/BACKUPRESTORE.md:27` puts the "suite certificate key" in the key backup opened. Decide: the key backup holds it opened and a
    restore writes `key.json`, or the wrapped `key.json` travels in the copy of the folder, as the services' key rings do. Also: on the console's
    machine the upgrade forgets nothing, so the old certificate whose key was a plain file stays valid until it ends (up to 30 days); should the
    release note tell people to forget the console's own machine?
12. **Six questions from the publishing faults fix (PR #900).** (1) A Runner's own publish into production and its automatic activation of a
    staged version skip `require_trial_run`; should they check it? (2) A trial run counts only in the target group, so a promotion into a
    production-only group that requires one is refused until a trial runs there; should the source group's trial count? (3) A release cannot
    confirm preflight warnings; an administrator activates the held version on the Runner and resumes the release. Intended? (4) The Gateway
    serves models, dashboards and reports from production only; should it serve other channels? (5) Deleting a Store row checks no rows in other
    models that point at it; build that check? (6) A cross-model reference is refused when the Gateway cannot read the other model; refuse or
    warn? Questions 1 to 4 belong with RELEASES' `requires` conditions (decisions 3 and 6) and serving by channel.
