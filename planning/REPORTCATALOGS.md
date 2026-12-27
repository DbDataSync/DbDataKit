# REPORTCATALOGS: reports in one list, ours and outside report servers'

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

### Where entries come from

- Every source of reports stays an `IReportCatalogProvider`, and `ReportCatalogs` merges them into one list; an entry's key names its provider
  (`views:dashboard/sales`, `ssrs:{guid}`), so the list and search tell our documents from an outside server's (owner, 2026-12-27, for now; to be
  reviewed again).
- Our own dashboards and reports stay the provider `ViewsCatalog`, which reads them where they are published; no row is written for them.
- An outside report server's catalog becomes rows of a Store entity, with row rules for per-report access, in place of the `report-catalog`
  snapshot.

### Per-report access

- Who may see a report is decided by row rules, like any row a Gateway serves (`docs/serving-layer.md`).
- A rules table may be a Store entity of the same model, marked as rules in the model file (a new field of the open `model` format, changed in
  place; the Workspace's Store model form gains it) (owner, 2026-12-27). That lifts today's rule that a model's own entities are
  never its rules table. Three things come with it:
  - only the version that holds now is read (`_valid_from` at or before now, `_valid_to` empty or later), not the Store's open-version filter
    (`_valid_to IS NULL`), which would grant a permission dated for next month today;
  - a write to it through the Gateway's Store write path (`GroupStoreApi`) marks the rules changed through the rules ledger, as `POST /api/v1/cache/changed` does today, so a new permission takes effect at
    once;
  - the Gateway's publish checks its columns, against the rule's `subject`, `subject_kind` and `columns`.
- The caller's names include the identity home's groups and the Windows groups recorded at sign-in (owner, 2026-12-27). Today row rules use only the
  identity home's groups.
- The names go to the database as one parameter, not one parameter per name (owner, 2026-12-27).
- Before that, the Gateway's resolver narrows the names to those that appear in the rules table (built: `AccessResolver.NamesIn`). A further limit is still to be decided, so a
  person in many groups doesn't produce a long list.
- A person removed from a Windows group keeps what that group's rules let them see until their next Windows sign-in, when the recorded groups are
  replaced.

Still open in this design:
- A version that starts or ends at a set time changes the rules with no write, so nothing marks them changed: either the Gateway marks the change
  at that time, or the rules table's `max_age` bounds the delay.
- What a Runner task that loads seed rows into a rules entity does to mark the change (it does not go through `GroupStoreApi`).
- Who may read a rules entity: `docs/serving-layer.md` says nobody learns the rules rows of another, but a Store entity is readable through the
  `store` module and the `mcp` entity tools (administrators only, or a row rule of its own on `subject`).
- How each engine takes the names as one parameter (`SqlEmitter` and `ModelWriter.ReadAccess` send one parameter per name today).
- Whether the caller's names replace `ReportCatalogNames.For`, which builds the same names for the snapshot today, and whether row rules replace
  the report server's own policies (`ReportCatalogAccess.Filter`) or add to them.
- Which entity holds an outside server's entries, and how search (`ReportCatalogKnowledge.MayRead`) moves to the same rules. REPORTCATALOGS-2 and -3 and
  TRUSTZONES-9 describe the snapshot today and change with that answer.

When this design is built, these change with it: PUBLISHING-6 (it refuses a rules table no published Build model produces), `docs/serving-layer.md`
("rules tables that a Build model builds"), `docs/ui-editors.md` (the access row), and `ModelAccessTarget`.

## Shared areas touched

- `DbDataKit.ReportCatalogs`, `DbDataKit.Jobs` (slot resolver), the Gateway's catalog routes.
- `docs/ui-editors.md`, `docs/views.md`.
