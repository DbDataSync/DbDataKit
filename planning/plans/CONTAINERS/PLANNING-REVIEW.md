# CONTAINERS: review of the other planning subjects

Two independent reviews (2026-12-06) read every subject and plan outside the CONTAINERS subjects, INSTALLER, SANDBOX and CERTIFICATES, against the
CONTAINERS direction and for their own quality. For each subject they report the impact of CONTAINERS and the work that needs review, could be
removed or could be improved. Confidence is H (high), M (medium) or L (low). The clone they read was shallow, so "merged" is inferred from the files.

What the session applied from this review in the CONTAINERS rewrite is marked **applied**. Everything else is a recommendation, applied only on the
owner's word. [PHASES.md](PHASES.md) has the summary.

## The most valuable findings

1. **SSAS is Windows-only, and CONTAINERS did not mention it.** The SSAS executor runs only on Windows (`DbDataKit.Semantic.Ssas.csproj`: "The
   ADOMD.NET client runs only on Windows"; the CI job `semantic-ssas` runs on `windows-2022`). A Gateway in a Linux container cannot reach SSAS.
   SEMANTICS-6, -8 and -9 depend on it. **Applied:** the proposed decision ODBCPROXY-P1 (carry SSAS through the Windows proxy).
2. **Half of CI's flake backlog goes with CONTAINERS.** CI-21, -22, -24, -27, -44, most of CI-45 and the SQLite write-ahead log setting are Windows or SQLite work that
   CTRIMAGE-4 and -5 delete; 30 of the 58 rows of `docs/ci-flakes.md` name Windows or SQLite. Keep CI-28 (the wslc probe hanging under a service
   account), which becomes the production path. **Applied:** noted in CI; the rows are retired when CTRIMAGE-4 and -5 land.
3. **SQLite is used for more than the suite's state.** SAMPLEDATA-4 runs Sync's `RunExecutor` with a SQLite state in a temporary folder, and
   `DbDataSync.State` uses SQLite in tests. **Applied:** CTRIMAGE-4 removes SQLite as an engine of the suite's state library
   (`DbDataKit.State*`) only; Sync's own run state is left as it is and named.
4. **The development path needs an owning task for PostgreSQL** in `scripts/dev-instance.sh` and cloud sessions before CTRIMAGE-4. **Applied:** CLOUDDEV-8.
5. **Windows sign-in and client addresses span three subjects.** APPHOSTING-8 splits into KERBEROS and the front. APPHOSTING-5 (trusted proxies)
   is a prerequisite of the front, since behind HTTP.sys every request arrives from the host. APPHOSTING-2 (health paths, install scripts, Compose)
   should land before the images' health probes are written. **Applied:** APPHOSTING-8 rewritten; CTRHOST-8 depends on APPHOSTING-5.
6. **BACKUPRESTORE-1 to -3 change with CTRHOST-3 and -4.** The set must include the volumes, the key backup must cover the host's master key, and
   the restore drill and the upgrade rollback share a test. **Applied.**
7. **PAGEFORMAT-12 is built on the old install model** (release zips, an `-export` image, a Windows leg, Windows fonts). With one base image it
   shrinks to Chromium and fonts in the image. **Applied:** a need noted; the row is the owner's to rewrite with PAGEFORMAT.
8. **Plans that are finished or mostly finished:** CIFLOW (all its tasks gone from subjects), AGENTDEV (17 of 22), SEEDSANDSAMPLES (11 of 14).
   Several subjects carry long "what exists" text or stale counts. Pruning them before DOCSREVIEW-8 and -9 avoids approving text CONTAINERS is
   about to rewrite.
9. **Stale or mis-sized rows that cost little to fix:** REPORTCATALOGS-2 (the package is already built), MASTERDATA-1 and -9 (the trigger is
   already built, and both have the same test), SYNCAUTHORING (one task left: delete the subject), RUNNER's goal, PUBLISHING-6 waiting behind an L
   chain, and CODECLEANUP-7 to -11 after the CONTAINERS deletions.

## Per subject

### CI and the plan CIFLOW

- **CONTAINERS impact:**
  - Void or shrunk:
    - CI-21 (SQLite, Windows);
    - CI-22 and CI-27 (the Gateway suite on Windows);
    - CI-24 (the story writes the Runner's SQLite `state.db`);
    - CI-44 (a Windows loop over suites that lose their Windows leg);
    - CI-45: groups 2, 3 and 4, and the Windows half of 6;
    - the SQLite write-ahead log setting (`Shared/src/DbDataKit.State/README.md`);
    - the open design "Windows legs for projects with Windows-only code paths".
  - CI-28 becomes more important; move it beside CTRIMAGE-1.
  - The "Three tiers" text names SQLite, the MSI and the 32-bit worker.
- **Review:**
  - The subject is still headed "Draft" although the tiers, the promotion and the status page are built. Move the built parts to docs (H).
  - CI-45 is one L task of 21 entries. Split it by cause after pruning (H).
  - CI-32 (schedules not firing) is operational, not a test. Keep it at the top, since the promotion depends on it (H).
  - CI-4 overlaps CTRHOST-5 (an image against the previous host version) (M).
  - CIFLOW: all 11 tasks have left CI.md. Remove the plan as finished (M).

### CLI

- **CONTAINERS impact:**
  - "The commands" list changes: the `service` verbs go to the host service only, and the program names change (CTRIMAGE-6).
  - `dbdata-updater` is superseded by CTRHOST-4, and `dbdatagateway-worker` becomes the proxy.
  - The open design "One program for every service, or one per service" is settled the other way; its two identity-home items move.
  - The open design "Framework-dependent or self-contained" is mostly settled by the image.
  - CLI-6 gets easier, and CLI-17 drops Windows.
- **Review:**
  - The need "AGENTTOOLS-7: the identity home's administration" is stale (H).
  - CLI-7's Done-when is "each task" (M).
  - CLI-4 (L) bundles three things (M).
- **Applied:** the open design is settled.

### CLOUDDEV and the plan AGENTDEV

- **CONTAINERS impact:**
  - The development instance on PostgreSQL. `docs/cloud-dev.md` still says SQLite. **Applied:** CLOUDDEV-8.
  - The development flag's refusal under a unit or a service needs a container equivalent.
- **Review:**
  - About 100 lines of built behaviour, with stale lines ("there is no `.mcp.json`"). Move them to `docs/cloud-dev.md` (H).
  - Only CLOUDDEV-4, a check by hand, remains. Do it and close the subject (H).
  - AGENTDEV: 17 of 22 tasks are in no subject. Trim it to AGENTTOOLS-7, -8, -9, -12, -33 and CLOUDDEV-4 (H).

### AGENTTOOLS

- **CONTAINERS impact:**
  - AGENTTOOLS-7's state wizard loses SQLite.
  - The servers' configuration in the console's repository (`DbDataKit/README.md`, "The servers' configuration") must fit configuration on a host folder, and should cover the host service's and the proxy's files.
- **Review:**
  - The open design on which verbs an agent is offered is overtaken by `OfferedCommands.cs` and AGENTTOOLS-33 (M).
  - AGENTTOOLS-7, -8 and -9 are L rows of 2 to 3 KB each. Split them by area (H).
  - "What exists today" runs 120 lines (M).

### SAMPLEDATA, SEEDS and the plan SEEDSANDSAMPLES

- **CONTAINERS impact:** Sync's SQLite run state, as above.
- **Review:**
  - SAMPLEDATA-13 (L, moves Sync's engine to `Shared`) belongs in SYNC or CLI (M).
  - SEEDS-8 and -9 are "Later"; make them open designs (M).
  - The plan has 11 of 14 tasks gone, and BUILD-2 and SEMANTICS-12 exist nowhere. Trim it (H).

### SYNC and the plan SYNCDONE

- **CONTAINERS impact:**
  - SYNC-4 (replication on a Windows Runner, through INSTALLER-22) is superseded.
  - SYNC-2 (a package per Runner platform) shrinks to deleting the setting.
  - Sync targets through Windows-only ODBC drivers go.
  - **Applied:** SYNC-4 retired, SYNC-2 noted, SYNCDONE updated.
- **Review:**
  - The index's RUNNER goal names "Sync state on the target", which is SYNC-5 (H).
  - SYNC-3 is paused by the owner; make it an open design (M).

### TESTING

- **CONTAINERS impact:** TESTING-4's fixture becomes the host service and the images (CTRHOST-1's install test). TESTING-5 and -6 get easier.
  **Applied.**

### CONNECTIONS

- **CONTAINERS impact:** CONNECTIONS-3 is voided by KERBEROS-4 (later). CONNECTIONS-1 needs the Kerberos account picker and the proxy's
  connection kind. **Applied.**

### ERRORDETAILS

- **CONTAINERS impact:**
  - ERRORDETAILS-11's example names `dbdatakit-sandbox`.
  - ERRORDETAILS-3 and -5 must carry failure detail across the proxy.
- **Review:** stale counts in ERRORDETAILS-8 (says 23 and 21; the baseline has 14 and 4) and -9 (says 26; there are 12, plus 6 in `Shared/`) (H).

### WORKSPACEISOLATION

- **CONTAINERS impact:** the `bun` child program runs through the host service.
- **Review:**
  - It says the Workspace starts `dbdatabuild` and `dbdatasync`; the code starts only `dbdatarunner`, `dotnet` and `bun` (H).
  - One task is left. Finish it, move the inventory to docs and delete the subject (M).

### DOCSREVIEW

- **CONTAINERS impact:** DOCSREVIEW-8 and -9 would approve the install, security and state docs that CONTAINERS rewrites. Run them after
  CODECLEANUP-12 (H).

### PLUGINS

- **CONTAINERS impact:** its needs from INSTALLER and CLOUDDEV are void, "the four programs are deleted" contradicts CTRIMAGE-6, and a feed must
  fit images pinned by digest (H).

### ACTIONS, AGENTS, INTEGRATIONS, LINEAGE, BUILD

- **CONTAINERS impact:** none direct.
- **Review:**
  - LINEAGE-1 is three deliveries in one L task (H).
  - ACTIONS-3 waits on the permissions model without naming it (M).
  - AGENTS-2 bundles four things (M).
  - BUILD-1 is vague (M).

### PARKED

- **CONTAINERS impact:**
  - "Upgrading an MSI-installed service" goes.
  - "The Store's other engines (SQLite…)" is about the Store, not state.
  - MDX/XMLA and WebDAV sign-in by Windows depend on the keytab or the front.
  - "The Windows access list on the statement log" is void.
  - RDL renders on Linux only.
  - "Creating a service's login and database on request" overlaps CTRHOST-1.
  - **Applied:** notes added.

### TRUSTZONES

- **CONTAINERS impact:** TRUSTZONES-17 names `dbdatakit outbound set`, whose program name changes. TRUSTZONES-16 was dropped: the host uses the `install` layout.
- **Review:**
  - TRUSTZONES-9 names `DefinitionsClientSnapshotSink`; the code has `DefinitionStoreSnapshotSink` (M).
  - TRUSTZONES-6 (deferred) belongs in PARKED (H).
  - TRUSTZONES-17 should be split (M); TRUSTZONES-12 went to OPENBAO-3.

### ALERTING

- **CONTAINERS impact:** ALERTING-4 should take the host service's events (container crash, image change; CTRHOST-6). "Three engines" becomes two.
- **Review:**
  - The goal calls where alerts are raised a proposed decision that does not exist, and ALERTING-2 and -3 already decide it (H).
  - ALERTING-4's Done-when tests one of its four conditions (H).

### DATAQUALITY

- **CONTAINERS impact:** none.
- **Review:** DATAQUALITY-3's test covers one of its two parts (H). A requirement of DATAQUALITY-5 appears only in its Done-when (M).

### AUTHORING

- **CONTAINERS impact:** `WorkspaceSettings.SyncPlatform` loses its reason.
- **Review:**
  - AUTHORING-6 is mostly built; reduce it to the two things left (H).
  - AUTHORING-32 overlaps PLUGINS (M).
  - Problems in "What exists" have no task (M).

### SYNCAUTHORING

- **Review:** one task left and about 3,000 words of built history. Finish SYNCAUTHORING-6 and delete the subject (H).

### PAGEFORMAT

- **CONTAINERS impact:** PAGEFORMAT-12, as above.
- **Review:**
  - PAGEFORMAT-13 and REPORTCATALOGS-4 are both checks by hand on a Windows host with a report server; do them in the spike's domain (M).
  - PAGEFORMAT-1, -2, -4, -7 and -16 should be split (M).

### PUBLISHING

- **CONTAINERS impact:** PUBLISHING-1's disk cache belongs on a volume.
- **Review:**
  - PUBLISHING-6 (S) waits on KNOWLEDGE-4 and an L chain, but needs only the `build-metadata` publish. Split KNOWLEDGE-4 (H).
  - PUBLISHING-2 could move most of its callers first (M).

### SUBSCRIPTIONS

- **CONTAINERS impact:** SUBSCRIPTIONS-1 gets easier (Chromium in the image).

### REPORTCATALOGS

- **CONTAINERS impact:** REPORTCATALOGS-4's Windows sign-in from a Linux container is KERBEROS-3 (HTTP Negotiate), with NTLM only if needed.
  **Applied:** a need noted.
- **Review:** REPORTCATALOGS-2 is stale. The package, its task and `CatalogReadTaskRunner` exist; what is left is wiring them into the Runner host (H).

### APPHOSTING

- **CONTAINERS impact:**
  - APPHOSTING-8 splits.
  - APPHOSTING-5 becomes a prerequisite of the front.
  - APPHOSTING-2 should come before the images' health probes.
  - APPHOSTING-7 (app code in child processes) should be settled against CTRSANDBOX.
  - APPHOSTING-P1 to -P5: answered by the owner (as built), 2026-12-10.
  - **Applied:** APPHOSTING-8 and the front's need.
- **Review:** the open design cites ENDPOINTS, which is gone (L).

### BACKUPRESTORE

- **CONTAINERS impact:** as above; `docs/backup-and-recovery.md` still has the SQLite row. **Applied.**
- **Review:** BACKUPRESTORE-4 and -6 (git remotes) are a separate matter and could be split; BACKUPRESTORE-5 could sit in TRUSTZONES (M, L).

### KNOWLEDGE

- **CONTAINERS impact:** the ONNX embedding model is a native part of the image; add it to CTRIMAGE-2's licence and size list. **Applied.**
- **Review:**
  - The goal and needs name work other subjects own (H).
  - Half the file is open designs that read as design behind tasks (M).
  - KNOWLEDGE-2 and -10 should be split (M).

### CHANNELS

- **CONTAINERS impact:** none.
- **Review:** CHANNELS-2 (L) holds three deliveries (H). CHANNELS-6 belongs with TESTING (L).

### SEMANTICS

- **CONTAINERS impact:** SSAS, as above. **Applied:** ODBCPROXY-P1.
- **Review:** SEMANTICS-10 says low priority in its text (M).

### MASTERDATA

- **CONTAINERS impact:** none.
- **Review:** merge MASTERDATA-1 and -9 (H). Split MASTERDATA-4 (H).

### RUNNER

- **CONTAINERS impact:**
  - The need on INSTALLER-22 is superseded.
  - RUNNER-3 (accounts per task, with a `setuid` helper) conflicts with a non-root service image; containers per run give the same result.
  - RUNNER-2 (cgroup limits) becomes the containers' limits, set by the host service.
  - **Applied:** the need removed; RUNNER-2 and -3 marked for rewriting against CTRSANDBOX.
- **Review:**
  - The goal names work no task covers (H).
  - RUNNER-13, a fix for a credential leak, sits last in an order-18 subject; raise it (H).

### CODECLEANUP

- **CONTAINERS impact:** run CODECLEANUP-1 after or with CTRIMAGE-4, and CODECLEANUP-7 to -11 after the CONTAINERS deletions.
- **Review:** CODECLEANUP-2 is S but touches 36 and 20 files; re-size it M (M).

### FABRICSERVING

- **CONTAINERS impact:** none.
- **Review:** an open design with low priority and no tenant; move it to PARKED (M).
