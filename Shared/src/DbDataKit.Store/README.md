# DbDataKit.Store

The write path of master data models (Z04, plan 15 section 5), on the tables `DbDataKit.DataModel.Storage` creates (SQL Server and PostgreSQL).

`ModelWriter` applies a batch of `RowChange`s (insert, update, delete) in one transaction (`ValidateAsync` runs the same checks and always rolls back, to answer what `ApplyAsync` would: a change request is checked with it when it is proposed):

- **Values** are read the way the attribute's type holds them (a number, text, a date, a UUID, a JSON element); one that does not fit is a `type`, `length` or `precision` violation.
- **Rules of a value**: `required`, `pattern`, `min`, `max`, `allowed`, `unique`, and a `reference` that must exist in the entity it points at (inside the model; a reference to another model is not checked here). A `default` fills an insert.
- **Rules across rows**: `sum_equals` and `no_cycle`, checked once after the whole batch on the groups it touched, so a batch can move a total from one row to another. `no_overlap` is about periods and needs `history: effective_dated`; a model that has one on an entity without history cannot be written (`StoreNotSupportedException`), so a rule is never silently unchecked.
- **History** (`history: effective_dated`, app-managed): each version of a row is a row of the table with `_valid_from` and `_valid_to` (null while it holds). An insert starts the first version at `EffectiveFrom` (now when none); an update **from a date** closes the open version at it and starts the next with the version one higher; an update **with no date** is a correction of the open version in place; a delete **ends** the row at a date and removes nothing. `GetAsync` reads the open version, `GetAsOfAsync` the one that held at a moment, `HistoryAsync` every version. A change cannot start at or before the version it changes, and a key cannot begin again before it ended (`effective`). Unique values, references, `sum_equals` and `no_cycle` are judged against the open versions. `no_overlap` (group_by) refuses two different keys of a group that hold for overlapping periods; one that ends when the next begins is fine. Native temporal tables (SQL Server system-versioned) are the other design the plan allows and are not built.
- **Concurrency**: an update or delete names the version it read; a row that changed is a `VersionConflictException` with the current version. The key does not change (`key_immutable`).
- **A delete** that leaves a row pointing at it is `referenced`.
- **Every rule broken is reported** in one `WriteRefusedException` (`RuleViolation`: rule, entity, attribute, key, a sentence), and then nothing is written.
- **Audit**: each change writes a record in the model's `_audit` table in the same transaction: id (UUID v7), time, who, the entity and key, the action, the versions, and the row before and after as JSON.

`RowJson` is the JSON of rows, changes and refusals on the wire, and `ChangeApproval` says whose writes wait and who decides: the serving layer's `store` module (plan 20 O08) uses them.

**Drafts** (plan 21 CH01): `new ModelWriter(..., draft: "<id>")` works in a draft layer, the writes of a preview or channel kept apart from the data. A write is checked by every rule on top of the draft and kept in the table `_draft` (made on first use, `DraftStorage`; never in the entity tables or `_audit`). Reads replay the draft in a transaction that is rolled back, so they show the draft on top of the data and nothing is touched; a write the data moved away from is marked `applies: false` with its reason and left out. `DiscardDraftAsync`, `DraftsAsync`, `DraftEntriesAsync`; submitting (the server's part) proposes every write as one change request and removes the draft. Over HTTP: `?draft=<id>` on rows and changes, `GET/DELETE /drafts/{id}`, `POST /drafts/{id}/submit`, on the Gateway's store module.

## Lineage

`EntityModelLineage` draws a model in the suite's lineage graph: each entity as a table with its columns, and the model as the node they serve.
`Design` names the model's node in the deployment that serves it (the Gateway's graph); `Packaged` names it as a package does, and a model's deploy
package carries that graph (`docs/lineage.md`, "The node description").

## Row rules limit reads only

A model with an `access` section (plan 22a) has its row rules applied to reads. Writes keep the Store's own roles and approvals: a person may still change a row they cannot read. The publish answer carries this as a warning.

The reads of `ModelWriter` (`GetAsync`, `GetAsOfAsync`, `HistoryAsync`, `ListAsync`, `CountAsync`) apply `ModelWriter.ReadAccess` when a host sets it: per entity, the `RowPredicate` that `DbDataKit.Access` resolved for the caller, rendered as a semi-join (`EXISTS`) to the rules table of the model's own connection with the caller's names as parameters (portable between SQL Server and PostgreSQL; a NULL matches only a NULL). A row the caller may not read is not there (a get answers null, a history is empty); an entity whose rules cannot be applied throws `StoreReadRefusedException`. A writer with no `ReadAccess` (a runner landing rows, the Store's own server) reads everything, and no write path ever asks it. The Gateway sets it (`StoreEntityAccess`), so the group's reads are filtered; `docs/serving-layer.md` ("Row rules in the serving core") has the rules.
