# REPORTCATALOGS: outside report servers' catalogs inside the suite

## Goal

People find reports in one list and in search: the suite's own dashboards and reports, and those on outside report servers (SQL Server Reporting
Services, Power BI Report Server). Each person sees only the reports they may open, and each entry opens the report where it is rendered.

## What exists today

- `DbDataKit.ReportCatalogs`: the SSRS and PBIRS provider, the `report-catalog` connection kind, the snapshot, the merge, the knowledge items, the report
  browser; no host wires them: the catalog read task was to run on the console's embedded runner, which was deleted.
- The SSRS and PBIRS answers the tests replay are written by hand from the servers' documentation; no real report server has been recorded.

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| REPORTCATALOGS-2 | The catalog read task on any Runner: the package `report-catalogs` with its task `read`, slots resolved by `RunnerSlotResolver` for the kind `report-catalog` and bound in the Runner's `bindings.yaml` like any package's slots (`docs/channel-bindings.md`), the snapshot published over TRUSTZONES-9. The snapshot carries the report server's address (not a secret: the person's own browser signs in to the report server), so the Gateway builds each entry's link without a connection of its own | TRUSTZONES-9 | M | a Runner task reads a recorded SSRS catalog and the linked Gateway shows its list; each entry's link is built from the address in the snapshot with no connection on the Gateway; "read now" is the Runner's run-now |
| REPORTCATALOGS-3 | The Gateway's half of the catalog host: the Gateway shows the list (each report opens on its own server, which renders it and checks the person's sign-in): a provider per catalog from the snapshots its channel holds, the merged view per person, the console's relay of `/api/v1/catalog...`; the app manifest's `catalogs` and the instance's `frame` origins reach the merge | REPORTCATALOGS-2 | M | `DbDataGateway.Tests`: an item the person may see is listed, one they may not is not; the console's Catalog tab lists both providers |
| REPORTCATALOGS-4 | A real report server: record the SSRS and PBIRS answers the tests replay, and the Windows sign-in of the `report-catalog` connection | REPORTCATALOGS-2 | S | checked by hand on a Windows host with a report server (none in CI); the recordings replace the hand-written fixtures |

## Needs from other subjects

- The Windows sign-in of a `report-catalog` connection from a Runner in a Linux container is HTTP Negotiate with a Kerberos account
  (`sign_in: { method: integrated, kerberos_account: <name> }`, `docs/kerberos.md`, "Connections that sign in with an account");
  NTLM from a container is added only if a report server needs it (KERBEROS, "Later"). REPORTCATALOGS-4's check by hand can run in the spike's
  test domain, the lab in `testenv/windows-domain/`.

- TRUSTZONES-9: publishing from a Runner task to the linked Gateway group.

## Proposed decisions

None.

## Open designs

### Per-report access

- Who may see a report is decided by row rules, like any row a Gateway serves (`docs/serving-layer.md`).
- A rules table may be a Store entity of the same model, marked as rules (owner, 2026-12-27). That lifts today's rule that a model's own entities are
  never its rules table. Three things come with it:
  - only each row's current version is read, so an effective-dated rules entity never matches an expired permission;
  - a write to it marks the rules changed through the rules ledger, as `POST /api/v1/cache/changed` does today, so a new permission takes effect at
    once;
  - its columns are checked when the model is published, against the rule's `subject`, `subject_kind` and `columns`.
- The caller's names include the identity home's groups and the Windows groups recorded at sign-in (owner, 2026-12-27). Today row rules use only the
  identity home's groups.
- The names go to the database as one parameter, not one parameter per name (owner, 2026-12-27).
- Before that, the names are narrowed to those that appear in the rules table (built: `NamesIn`). A further limit is still to be decided, so a
  person in many groups doesn't produce a long list.

## Shared areas touched

- `DbDataKit.ReportCatalogs`, `DbDataKit.Jobs` (slot resolver), the Gateway's catalog routes.
- `docs/ui-editors.md`, `docs/views.md`.
