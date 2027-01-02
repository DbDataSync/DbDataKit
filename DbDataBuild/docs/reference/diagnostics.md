# Diagnostic codes

<!-- Generated from Build's catalogs by ReferencePagesTests; change the catalog and run the test with UPDATE_GOLDEN=1. -->

Build reports each problem it finds in a project with a code, such as `DDB-104`. Each code has its section below.

Each severity means:

- **error**: the project is not valid, and nothing is compiled, published or applied until it is fixed.
- **warning**: the project is valid. A command run with `--strict` fails on a warning too.
- **note**: information about the project. A note never fails a command.

## DDB-101

**YAML syntax error** (error)

The file could not be parsed as YAML, so nothing in it could be validated.

- Supported: Well-formed YAML in the strict subset (see DESIGN.md section 6.3).
- Fix: Correct the syntax at the reported position.

## DDB-102

**Duplicate key** (error)

Duplicate keys are ambiguous (parsers disagree on which wins), so they are always errors.

- Supported: Each key at most once per mapping.
- Fix: Remove or merge the duplicate key.

## DDB-103

**Unsupported YAML feature** (error)

The loader accepts a strict YAML subset so definitions mean the same thing in every editor and parser.

- Supported: Plain mappings, sequences, and scalars. No anchors, aliases, merge keys, or custom tags.
- Fix: Write the value out in full.

## DDB-104

**Unknown key** (error)

Unknown keys are errors, never ignored, so a typo cannot silently drop a setting.

- Supported: Only the documented keys for this section.
- Fix: Remove the key, or correct its spelling.

## DDB-105

**Missing required key** (error)

A required key is absent from the definition.

- Supported: All required keys for this section.
- Fix: Add the missing key.

## DDB-106

**Invalid value** (error)

All scalars are read as strings and validated against the documented shape. Nothing is coerced by YAML type rules.

- Supported: A value of the documented shape and enumeration.
- Fix: Use one of the supported values.

## DDB-107

**Model name does not match path** (error)

The explicit name and the path convention must agree.

- Supported: name equals the path under models/ with '/' replaced by '.' (models/marts/fct_orders.yml is marts.fct_orders).
- Fix: Change `name:` or move the file.

## DDB-108

**Orphan model file** (error)

A model is a pair of files. One without the other cannot be built.

- Supported: Every .sql has a .yml with the same base name, and vice versa.
- Fix: Run `dbdatabuild project model update <path>` to create the missing definition, or remove the orphan.

## DDB-109

**Project configuration file not found** (warning)

Without a configuration file the built-in defaults apply. They are printed in every command header so they are never hidden.

- Supported: A dbdatabuild.yml at the project root.
- Fix: Create dbdatabuild.yml (see schemas/config.schema.json), or accept the built-in defaults printed in the command header.

## DDB-214

**Missing unique_key** (error)

Kind incremental_by_unique_key upserts by key and cannot run without one.

- Supported: unique_key: [<column>, ...]
- Fix: Add `unique_key:` under the kind (`kind: {incremental_by_unique_key: {unique_key: [order_id]}}`).

## DDB-215

**Missing time_column** (error)

Kind incremental_by_time_range derives its range from MAX(time_column) in the target.

- Supported: time_column: <column>
- Fix: Add `time_column:` under the kind (`kind: {incremental_by_time_range: {time_column: ordered_on}}`).

## DDB-216

**Grain missing or inconsistent** (error)

Grain documents row identity and is checked against the declared key.

- Supported: grain is required for incremental kinds, and must equal unique_key for incremental_by_unique_key.
- Fix: Set `grain:` to the columns that uniquely identify a row.

## DDB-217

**Reference to undeclared column** (error)

Declared columns are the model's output schema. Everything else must refer to it.

- Supported: Columns named in grain, unique_key, time_column, and renames must be declared in `columns`.
- Fix: Declare the column, or correct the reference.

## DDB-218

**Upstream table not found** (error)

A model's declared schema is checked against an empty DuckDB schema built from its upstream tables' declared columns, so each one must be declared somewhere.

- Supported: Every table a model queries is another model, built or declared (mapped or native), named schema_name.table_name.
- Fix: Add a mapped model models/<schema name>/<table>.yml for it, or define the model that produces it.

## DDB-219

**DuckDB cannot describe the model query** (error)

`project model update` asks DuckDB to describe the query (it is never run) to learn its output columns and types.

- Supported: A query DuckDB can bind against the declared upstream columns.
- Fix: Fix the query, or the declared columns of the upstream tables it uses.

## DDB-220

**Output column cannot be declared** (error)

Declared columns are matched to the query's output by name, so each name must be present and unique.

- Supported: Every output column has a name (an alias for expressions) that no other column shares.
- Fix: Add an alias to the expression, or rename the duplicate.

## DDB-221

**Models depend on each other in a cycle** (error)

Models are defined and built in dependency order, which needs an acyclic graph.

- Supported: A model graph without cycles.
- Fix: Break the cycle: one of the models must not query another in the cycle.

## DDB-222

**Resolver returned an unusable result** (error)

A resolver supplies a load parameter from the target (DESIGN.md 6.6). Any other shape of result stops that load: the tool never guesses a value.

- Supported: A resolver that returns exactly one row and one column, of the parameter's type.
- Fix: Fix the committed resolver query in the model's `loads:` block, then run `project compile`.

## DDB-223

**A key-based load has no index on its key** (warning)

A merge or delete-and-insert by key looks every incoming row up in the target. Without an index that leads with the key, each load scans the table. The tool never creates an index you did not declare, and does not infer one from `unique_key`; whether the key is also enforced as unique is your choice. This is advice only and never blocks a plan.

- Supported: an index whose leading columns are the load's key, declared under `indexes:`
- Fix: Declare the index shown, or silence the advice with `lint_ignore: [DDB-223]` in the model (or `lint: { indexes: false }` in dbdatabuild.yml).

## DDB-224

**A load's column has no leading index** (note)

Loads that read MAX(watermark column) or delete a time range, and key loads whose key is indexed but not declared unique, are served better by an index that leads with that column. Nothing is created for you; this is advice only.

- Supported: an index whose first column is the load's watermark, time or range column, or (for a key) a unique one
- Fix: Declare the index shown, or silence the advice with `lint_ignore: [DDB-224]` in the model (or `lint: { indexes: false }` in dbdatabuild.yml).

## DDB-225

**A load's slice cannot be applied below part of the query** (warning)

`watermark_append` and `delete_insert_by_range` select from the finished query where the slice column is at or after the start: SELECT ... FROM (<your query>) WHERE slice_column >= @watermark. That is always correct, and it is cheap when the engine can apply the filter before the expensive part of the query. It cannot when the column is the result of an aggregate or a window function, when a window is not partitioned by it, or when the query has a LIMIT or DISTINCT ON (applying it early would change the rows), so every load does the work for the whole history and keeps a few rows. The tool does not rewrite your query to avoid this; it tells you, so you can pick a different column or strategy, or accept the cost.

- Supported: a slice column that is a plain column of the query, a grouping key of its aggregate, and the partition key of its windows, in a query without LIMIT or DISTINCT ON
- Fix: Slice by a column that is a grouping or partition key, or choose a strategy that does not slice the finished result (for example filter the source inside the query yourself and reload with full_replace or a key-based load). If the cost is acceptable, silence it with `lint_ignore: [DDB-225]` in the model (or `lint: { slices: false }` in dbdatabuild.yml).

## DDB-226

**A mapped model's column has no logical type** (warning)

A mapped model describes a table to DuckDB so models over it can be bound offline. A column whose native type has no representation as a logical type (geography, intervals, arrays, user types) is left out of the generated mapped model rather than guessed at: a wrong type would flow into every model that selects it. Unlimited text is not one of them: it is a bare VARCHAR. A column you declared yourself in the mapped model is kept as written.

- Supported: a column whose native type maps to a logical type: integers, DECIMAL(p, s), DOUBLE and FLOAT, BOOLEAN, DATE, TIME, TIMESTAMP, TIMESTAMP WITH TIME ZONE, UUID, BLOB, text (VARCHAR(n), or a bare VARCHAR for unlimited text), and xml and json read as text
- Fix: Declare the column by hand in the mapped model with the type a model should see (`VARCHAR` for text), and `project import` keeps it. Or leave it out if no model reads it.

## DDB-227

**A mapped model differs from the table it describes** (warning)

A mapped model is an export of a table the models read. When the table changes (a column added, a type widened, a NOT NULL added) the mapped model is stale until it is refreshed, and models are defined against the stale shape. `project import --check` makes the difference a finding for CI; it needs the read login.

- Supported: a committed mapped model `models/<schema name>/<table>.yml` with the columns, types and nullability the table has now
- Fix: Run `dbdatabuild project import --write` to refresh the mapped models, review the diff, and run `dbdatabuild project model update --check` to see which models are affected.

## DDB-228

**A table cannot be imported as a mapped model** (warning)

A mapped model's name is its path under `models/` with `/` replaced by `.`, so a dot, slash or backslash in a schema name or table name cannot be represented. A committed mapped model whose table is not found under its schema name is reported and left alone: the tool never deletes a file you may still need.

- Supported: a table or view whose schema name and table name can be a path (`models/<schema name>/<table>.yml`), or a mapped model whose table exists
- Fix: Rename the object, or write the mapped model by hand under a name the project can use. If a mapped model names a table that no longer exists, delete the file or restore the table.

## DDB-229

**A rewrite cannot be turned off** (error)

Some rewrites are what makes a query valid on an engine (SQL Server has no LPAD, PostgreSQL's round takes no double). Turning one off would send the engine a statement it rejects, so the tool refuses before it renders. The rewrites that only keep an engine's answer equal to DuckDB's (a trailing space counted, a week counted) can be turned off.

- Supported: `rewrites.disable` names only rewrites that reproduce DuckDB's behavior; a rewrite a target cannot do without is not one of them
- Fix: Remove the name from `disable`, or take the target out of the model's `targets`. `dbdatabuild help matrix --rewrites` lists every rewrite and where each is required.

## DDB-230

**A copy's origin differs from its declaration** (error)

A copy reads each origin with the declared columns. When one system of an application is on another version, its table may have lost a column or changed a type, and reading it would fail or load the wrong thing. The apply of a deploy compares each origin's live table with the declaration just before that origin's own transfer and names the origin that differs; `on_mismatch` says whether that stops the apply there (`fail`; the origins before it stay loaded) or leaves that origin out (`skip`). A refresh does not make this comparison. An origin whose login is not in the environment cannot be compared, and its transfer fails.

- Supported: an origin whose table still has the columns and types the mapped model declares (an added column is fine)
- Fix: Bring the origin's table back to the declaration, update the mapped model (`dbdatabuild project import`), or set `on_mismatch: skip` on the copy to leave that origin out until it is fixed.

## DDB-231

**A model reads a table that is not on its connection** (error)

A query runs on one connection and never reaches across to another; moving rows between connections is a copy. A model that reads a table declared (or built) only on other connections would fail when it runs, so it is refused when the project is checked.

- Supported: every table a query reads exists on the connection the model is built on: a mapped model or a model built there, or a copy of the table to that connection
- Fix: Copy the table to the model's connection (`kind: {copy: {from: ...}}`) and read the copy, or build the model on the connection where the table is.

## DDB-232

**Nothing is tracked for a connection** (warning)

Without tracking the tool keeps no records: a change made outside it is indistinguishable from a model change (plans are made from the declared shape against the live one, and every change to an existing object is marked risky), an incremental model is not blocked when its query changes, `--ack`, the column history, `connection monitor` and `connection publish` have nothing to work with, and an interrupted apply cannot be resumed. Planning and applying still work. `tracking: none` is the explicit choice and does not warn.

- Supported: a `tracking:` section naming the connection that keeps the records (`tracking: { connection: audit }`), or `tracking: none` to choose not to track
- Fix: Add `tracking: { connection: <name> }` to dbdatabuild.yml (a connection of the project; `dbdatabuild connection init <name> --apply` creates the tables there), or `tracking: none` if the connection is not to be tracked. A connection can say its own under `connections.<name>.tracking`.

## DDB-233

**A native model does not say what it reads** (note)

The text of a native model is the engine's own and the tool does not parse it, so without `reads:` the model has no ancestors: `project show graph` and `--column` impact stop at it, a selector such as `+model` does not reach what it is made from, and a model that reads it is not ordered after those tables.

- Supported: a `reads:` list on the native model naming the tables its text reads (`reads: [dbo.orders, dbo.customers]`)
- Fix: Add `reads:` to the model's definition, listing the models or mapped tables the native text reads. It is not checked against the text; it only places the model in the graph.

## DDB-234

**A routine a native model uses has changed** (warning)

A native model's text is the engine's own, often only a call; the logic is in a function or procedure that lives in the database, where a change reaches no file of the project. `track_definition` names those routines; each apply records a hash of their definitions in the tracking tables, and `plan` compares the live definitions with the last record, so a change made in the database is seen before the table is loaded from it. The first plan after the list is added has nothing to compare with and says nothing.

- Supported: the definition of every routine a native model lists under `track_definition` is the one recorded at the last apply
- Fix: Look at the change (the routine is named, with the recorded and the current hash). If it is intended, apply: the new definition is recorded and the warning goes. `policy.severity.native_definition_changed: error` makes it stop the plan.

## DDB-235

**A routine definition could not be checked** (note)

`track_definition` compares a routine's live definition with the one recorded at the last apply. Without tracking there is nowhere to keep the record; without permission, or with a name that matches no routine (or several), the engine returns no definition. The routine is then not checked, and nothing is recorded for it.

- Supported: tracking configured for the connection, and a read login that can see the routine's definition (VIEW DEFINITION on SQL Server)
- Fix: Configure `tracking:` for the connection, grant the read login permission to see the routine, or correct the name in `track_definition` (on PostgreSQL an overloaded function needs its argument types).

## DDB-236

**A model compares strings on connections that compare them differently** (warning)

SQL Server ignores trailing spaces in a comparison and PostgreSQL keeps them, and a collation can ignore case or accents on one connection and not on another. A model that compares, joins, groups, partitions or deduplicates strings, and is built on connections that disagree, can return different rows on each with no error. Only what the model does to string columns is looked at (the lowered query's column uses and their declared types); a comparison inside an expression is seen as a use of the columns it names.

- Supported: a model whose connections agree on how strings compare (the project's `string_semantics`, or a connection's own), or whose string comparisons are on columns declared `trimmed: true` when only trailing spaces differ
- Fix: Make the connections' `string_semantics` agree for what this model compares, declare the columns it compares `trimmed: true` when they never end in a space (`connection status` counts the rows that break it), or silence this with `lint_ignore: [DDB-236]` on the model.

## DDB-237

**A column declared trimmed has values that end in a space** (error)

`trimmed: true` is the declaration that makes trailing spaces, the difference SQL Server and PostgreSQL disagree on, irrelevant for a column. `connection status` counts the rows whose value ends in a space (no value is read or shown); one is enough to make the declaration untrue.

- Supported: every value of a column declared `trimmed: true` ends in a non-space
- Fix: Trim the values (at the source, or in the model that builds the column), or remove `trimmed: true` and let the connections' string semantics decide.

## DDB-238

**A model's query file has a head that cannot be read** (error)

A query file may start with a head that says what it builds: a table or a view, its name, and the reload options of its kind. The head is read by the tool itself (it is not SQL that DuckDB or an engine runs); the query after `AS` is passed on as written. The name must be the definition file's `name:` when that says one, and the kind must be said in one place: the head or the definition file, not both.

- Supported: a head of the form `CREATE TABLE schema_name.object_name [WITH (kind = '...', unique_key = (...), time_column = ..., lookback = '...')] AS` (or `CREATE VIEW schema_name.object_name AS`) followed by the query, naming the same model as the definition file and not repeating its kind
- Fix: Correct the head at the reported line and column, or remove it and keep `name:` and `kind:` in the definition file.

## DDB-239

**A load's slice column is read from a source column that no index leads** (warning)

A load that reads only the rows after its watermark, or in its range, is cheap when the engine can seek to them, which needs an index on the source whose first column is the one the slice filters. The advice follows the slice column through the query to the source column it is read from (by lineage) and looks at what the project declares for that source: its `indexes:` and its `grain` (the primary key's index leads with the first grain column). A source with neither declared is not judged, because nothing is known about it. A column that is computed (an expression, an aggregate) is not traced. Advice only; the tool never creates an index on a source.

- Supported: a slice column (a watermark, time or range column) that comes from a source column an index of the source leads with, or from a source the project declares no indexes or grain for
- Fix: If the source table has an index that leads with the column, add it to the source's declaration (`dbdatabuild project import` exports it); otherwise ask the table's owner for one, or silence the advice with `lint_ignore: [DDB-239]` in the model (or `lint: { slices: false }` in dbdatabuild.yml).

## DDB-240

**A model reads a column whose history is inconsistent** (warning)

When a column is added to a model, the plan asks what to do about the rows already loaded, and the answer is recorded (DDB-443 when a backfill was chosen for later and none has been recorded since). A model built from such a column, directly or through other models, carries the NULLs of the missing history into its own rows. The plan follows column lineage from each unacknowledged inconsistency to the models it is about to load, so the concern is raised where the numbers are made, not only where the column was added.

- Supported: a model whose upstream columns have recorded history that agrees with the decisions made when they were added, or whose inconsistency an operator has acknowledged
- Fix: Run the backfill that was requested (`connection deploy --backfill <model>=<operation>`), or accept the inconsistency with `connection deploy --ack history:<model>.<column> --reason <why>`. `policy.severity.history_inconsistency: error` makes this refuse the plan; `warning` (the default) reports it.

## DDB-241

**A name is longer than an engine allows** (error)

PostgreSQL cuts an identifier longer than 63 bytes without saying so, so a column the model declares as `a_very_long_name...` exists in the database under a shorter name, the shape the plan expects is never found, and the step fails after it ran. SQL Server refuses a name over 128 characters. The check is made for every connection the model is built on, with the limit of its engine, before anything is planned.

- Supported: schema names, object names, column names and index names of at most 128 characters on SQL Server and Fabric and 63 bytes on PostgreSQL (the lengths of the connections the model is built on)
- Fix: Shorten the name, or build the model only on the connections whose engine accepts it (`connections=:`).

## DDB-242

**The database refused or lost a command and the tool had no more to say** (error)

A database exception that no command handled itself. The tool shows its type and its error number and never the driver's message, because a message can quote a server name, a login or a value from the data (DESIGN.md 14.2). It is not a defect of the tool: the command stopped because the database did not do what was asked, and everything that had been sent is in the statement log.

- Supported: a login the server accepts, a server that stays reachable and statements it can run
- Fix: Read the error number: 18456 (SQL Server) and 28P01 (PostgreSQL) are a refused login (check the connection string in DBDATAKIT_BUILD_<CONNECTION>_READ and _WRITE); 53300 and 53200 are too many connections or no memory; a number of 40000 or more on SQL Server is a connection the server closed. The statement log under .dbdatabuild/statement-log/ says what had run.

## DDB-243

**A title, description, tag or property is outside its limits** (error)

A person writes a title, a description, tags and properties on the project, a connection, a model, a column and an index (DESIGN.md 6.5.8). They are kept in the metadata documents and in the tracking tables, where a column has a length, so the limits are checked when the file is read and not when it is stored. The key shape keeps `properties-: [key]` and `properties=` unambiguous when files above a model give it properties too.

- Supported: a title of one line and at most 200 characters; a description of at most 4000; tags of at most 128 characters made of letters, digits, `_`, `-`, `.` and `:`; property keys of at most 128 characters of the same kind that start with a letter or `_` and do not end in `-`; property values of at most 4000 characters
- Fix: Shorten the text, or move the long part into the description. A property key that ends in `-`, `=` or `+` cannot be used because those suffixes change how a layer is merged.

## DDB-244

**A model is in a refresh plan the project does not declare** (error)

The project lists its refresh plans (`hourly`, `daily`) so that a typo in a model's plan name is an error and not a plan nobody runs. A project that declares no plans at all accepts any name; `default` is always valid, because a model with a default load and no `refresh:` is in it.

- Supported: a plan name that `refresh.plans` in dbdatabuild.yml declares (or `default`), when the project declares any plans
- Fix: Declare the plan under `refresh: { plans: ... }` in dbdatabuild.yml, or correct the name in the model's `refresh:`.

## DDB-245

**A load is in a refresh plan twice under the same name** (error)

A plan names each place a load of a model appears in it. The name is the load's name unless `as:` gives another, and it must be unique for the model within the plan, because the event, the monitor and `--input` refer to a membership by that name. The same load can be in one plan twice, with different inputs, by naming each place.

- Supported: a membership name (the load's name, or `as:`) that is used once for a model within one plan
- Fix: Give one of the memberships another name with `as:`, for example `{ load: backfill, as: last_year, inputs: { ... } }`.

## DDB-246

**A refresh plan membership names a load or an input the model does not have** (error)

A membership says which load runs in a plan and may give values for its inputs for that plan. A load the model does not declare, an input the load does not take, or a value that does not fit the input's type would fail only when the plan ran; the project refuses it when it is compiled.

- Supported: a load of the model (or `default` when the model declares none) and, under `inputs:`, the names and values the load takes
- Fix: Use a load name from the model's `loads:`, an input the load takes (`start` and `end` of a range load, `watermark` of a watermark load, or a parameter the load's query uses) and a value of that input's type.

## DDB-247

**Retired: a model kind written in the old form** (warning)

While the old form still loaded, this warning named the files that wrote it and `project model update` rewrote them. The form was removed (nothing had been released with only the new one), so there is no warning and no rewrite: the old form is DDB-248. The code is kept so that it is never given another meaning.

- Supported: (retired) `kind` keyed by the kind's name: `kind: {copy: {from: pos.orders}}`, or `kind: view` for a kind with no settings
- Fix: Nothing raises this code any more. The old form `kind: {type: copy, from: pos.orders}` is an error, DDB-248, that says what to write.

## DDB-248

**A model kind is not written as one kind** (error)

The kind of a model is said by the shape of the file: one key, the kind, with its settings under it (the earlier form, `kind: {type: copy, from: pos.orders}`, is refused with this code and the message says how to write it now), so a setting that belongs to another kind is an unknown key and a model cannot have two kinds. A kind with no settings may be written as a plain value. A key such as `kind.copy:` is an ordinary key with a dot in it, not a nested one.

- Supported: `kind` is the name of one kind (`kind: full`), or a mapping with exactly one key, the kind's name, whose value is a mapping of that kind's settings (`kind: {incremental_by_unique_key: {unique_key: [order_id]}}`)
- Fix: Name one kind: view, full, incremental_by_unique_key, incremental_by_time_range, copy, mapped or native, and put its settings beneath its name.

## DDB-301

**Construct unsupported on a declared target** (error)

The support matrix marks this construct `unsupported` for a target the model declares, so the build would fail or give wrong results there.

- Supported: Constructs whose matrix status for every declared target is native, translated, emulated, approximated or unverified.
- Fix: Rewrite the model without the construct, or remove the target from `connections:`.

## DDB-302

**Construct approximated on a declared target** (warning)

The construct is rewritten for the target, but the result can differ from DuckDB. The matrix note says how.

- Supported: A rewrite with a documented semantic difference (see the note).
- Fix: Check that the documented difference is acceptable for this model, or avoid the construct.

## DDB-303

**Construct emulated on a declared target** (note)

The target has no native equivalent; the rewrite emulates it. Check atomicity and performance notes.

- Supported: A multi-statement or helper rewrite (see the note).
- Fix: No action needed unless the note describes a concern for this model.

## DDB-304

**Construct unverified on a declared target** (warning)

A rewrite exists, but no conformance test has passed for it on this target.

- Supported: A construct with a passing conformance test for the target.
- Fix: Add a conformance case and a matrix test reference, or avoid the construct.

## DDB-305

**Construct not covered by the support matrix** (warning)

The linter never assumes an unknown construct is safe. It was not exercised by any passing conformance case.

- Supported: Nodes, functions and clauses listed in matrix/covered.yml or matrix/constructs.yml.
- Fix: Add a conformance case for the construct and extend the matrix, or avoid it.

## DDB-306

**Model query could not be parsed** (error)

The query body could not be parsed as DuckDB SQL. There is no best-effort fallback.

- Supported: A single SELECT in DuckDB dialect.
- Fix: Correct the SQL so that it runs in DuckDB.

## DDB-307

**Model query is not a single SELECT** (error)

A model body is a single query that load strategies can wrap.

- Supported: Exactly one SELECT (or set operation) statement.
- Fix: Keep one query in the .sql file, with no other statements.

## DDB-308

**Construct needs a minimum target version** (warning)

The construct is supported only from a certain engine version. Target versions are not configured yet, so this cannot be checked offline.

- Supported: Target versions at or above the matrix min_version.
- Fix: Confirm the target version, or avoid the construct.

## DDB-310

**Collation cannot satisfy the string comparison profile** (error)

The configured collation is known not to behave as the project's profile requires, so string comparisons would silently differ from the canonical DuckDB run.

- Supported: For each engine in use, a collation whose case, accent and trailing-space behavior match string_semantics.
- Fix: Choose a collation with the required behavior, or change string_semantics.

## DDB-311

**Collation behavior cannot be verified offline** (warning)

The checker could not tell from the name whether the collation matches the profile. It is not assumed to.

- Supported: A collation name the checker understands, or behavior confirmed against the live catalog.
- Fix: Verify the collation's behavior manually or against the target, or use a collation the checker recognizes.

## DDB-312

**Collation not configured** (error)

Generated DDL always states collations explicitly, so each engine in use needs a collation name for every logical collation a model uses.

- Supported: string_semantics.collations.default with an entry for every engine in use, and every `collation:` on a column defined there.
- Fix: Add the missing entry under string_semantics.collations.

## DDB-317

**Load operation has no supported rendering** (error)

There are no silent gaps: a pair that cannot be rendered is reported by name, never skipped.

- Supported: Every declared model x target x operation pair renders: its strategy and every construct in the query are supported on the target.
- Fix: Change the strategy or the query, or remove the target from the model or from the operation's `connections:`.

## DDB-318

**Rendered script failed offline validation** (error)

Every rendered file is parsed offline as part of validation.

- Supported: A rendered script that the target's parser accepts (ScriptDOM for T-SQL, the polyglot parser for PostgreSQL).
- Fix: Report this: the renderer produced SQL the target's parser rejects, which is a bug in the tool or in a construct the matrix should mark unsupported.

## DDB-319

**Rendered script has an undeclared placeholder** (error)

Parameters are bound through the driver and never interpolated, so the executed text is exactly the committed text. Any other placeholder is rejected.

- Supported: Only the operation's declared value parameters (@name) appear as placeholders.
- Fix: Remove the placeholder from the query. Identifiers can never be parameters.

## DDB-320

**Key column is nullable** (warning)

A row whose key is NULL never matches in a key comparison, so it would be inserted again on every load.

- Supported: Key columns declared `nullable: false`.
- Fix: Declare the key columns NOT NULL.

## DDB-321

**Column type has no native mapping on a target** (error)

DDL needs an exact native type for every declared column. Types without a faithful equivalent (unsigned integers, HUGEINT, structs, lists) are refused rather than guessed. A bare VARCHAR is unlimited text: nvarchar(max) on SQL Server, varchar(max) on Fabric, text on PostgreSQL.

- Supported: A logical type from the mapping table (BIGINT, INTEGER, SMALLINT, TINYINT, DOUBLE, FLOAT, BOOLEAN, DATE, TIMESTAMP, TIME, TIMESTAMP WITH TIME ZONE, DECIMAL(p, s), VARCHAR(n), UUID, BLOB).
- Fix: Declare a supported type for the column (a cast in the query, then `project model update`), or remove the target from the model.

## DDB-322

**Index not supported on a target** (error)

Fabric Warehouse has no CREATE INDEX (its constraints are metadata only), so a declared index there is refused rather than skipped. Indexed views are out of scope.

- Supported: Declared indexes only for targets that create them: SQL Server and PostgreSQL.
- Fix: Remove the index, restrict it with `connections: [...]`, or remove the target from the model.

## DDB-323

**Hook script missing, invalid, or attached to an event the model cannot have** (error)

Hooks are native SQL run exactly as committed, so each script is read and parsed with the target's offline validator before anything is planned. A view has no load or backfill, so it has no hooks for them.

- Supported: For each hook of a model, on each target it applies to: an existing project-relative .sql file whose native SQL parses on that engine, attached to an event the model's kind has.
- Fix: Create or correct the script named in the message, or change the hook's event or targets.

## DDB-324

**Model query cannot be lowered** (error)

Every model query is bound by DuckDB and lowered to one explicit query (star, USING, GROUP BY ALL, macros and implicit casts expanded) before it is checked against the support matrix and transpiled. A construct with no lowering yet (UNNEST, sampling, DISTINCT ON, nested types, and `x op ANY/ALL (subquery)` in the CASE form DuckDB 2.0 plans it in, whose NULL result SQL Server and PostgreSQL cannot reproduce; `median`/`quantile_cont` over a DECIMAL, which 2.0 interpolates in a way no target reproduces to the last digit; and `getvariable`, `current_setting`, `current_schemas` and `getenv`, whose answer 2.0 folds into a constant) is an error, not a silent fallback.

- Supported: A query whose bound plan the lowerer knows: tables and views, joins, filters, aggregates, windows, set operations, CTEs, and the expressions in docs/research/duckdb-plan-lowering.
- Fix: Rewrite the construct the message names, or turn lowering off with `lowering: { enabled: false }` in dbdatabuild.yml.

## DDB-325

**Macro parameter defaults to a clock or session function** (error)

A macro's default is bound once, when the macro is created, so a clock function there would be read once and its answer kept: a lowered query would carry the day it was lowered. DuckDB 2.0 does exactly that without telling anyone (it folds the call into a constant, a 1.x release keeps the call). Models are planned with the clock functions kept as calls (docs/research/duckdb-2.0), and then DuckDB itself refuses the default ("not a constant expression", the same refusal as for `random()`), which this reports with the fix instead of the raw binder error. A call in the macro's body or in a query is unaffected, and so is a default that is an ordinary constant.

- Supported: A macro parameter whose default is a constant: a literal, or an expression of literals. The clock (`current_date`, `now()`, `today()`, `current_timestamp`, `localtimestamp`) and the session functions (`version()`, `current_schema()`) are not constants.
- Fix: Move the call into the macro's body or into the query that calls the macro: `CREATE MACRO m(d := NULL) AS coalesce(d, current_date)`, or pass the value as an argument at the call (`m(d := current_date)`).

## DDB-410

**Answer for a question that was not asked** (warning)

Question ids are deterministic, so an answers file can be reused. An answer with no matching question in this run is ignored.

- Supported: Answers whose id matches a question asked in this run.
- Fix: Remove the answer, or ignore this warning: answer files are reusable across runs and may carry extra answers.

## DDB-411

**Answer is not one of the question's options** (error)

An answer must pick an explicit option. Nothing is guessed or defaulted.

- Supported: `choice:` equal to one of the options listed for the question.
- Fix: Use one of the listed option keys.

## DDB-412

**Answer value does not fit the chosen option** (error)

Some options carry a value (for example the new column name for a rename). Others must not have one.

- Supported: `value:` present for options that take one, and absent for options that do not.
- Fix: Add or remove `value:` to match the option.

## DDB-413

**Nothing to accept for this question** (error)

Only questions with an inferred proposal can be answered by accepting it.

- Supported: `accept: inferred` only for questions that carry an inferred proposal.
- Fix: Answer with an explicit `choice:` instead.

## DDB-414

**Question is unanswered** (error)

In non-interactive mode every open question is listed at once with the YAML to add. No question is answered by default.

- Supported: An answer for every question, interactively or in the answers file.
- Fix: Add one of the listed answers to the answers file, or run interactively.

## DDB-420

**Definition is out of sync with its query** (error)

A model's declared columns are the output schema that drives DDL and hashing. Planning never proceeds from a stale declared schema.

- Supported: Declared columns that match the columns the query returns (name, type, nullability).
- Fix: Run `dbdatabuild project model update <model>` to update the definition.

## DDB-421

**Definition file changed while define was running** (error)

`project model update` checks the file's hash before writing and refuses if anything else touched it, so concurrent edits are never overwritten.

- Supported: The definition file unchanged between being read and being written.
- Fix: Run `dbdatabuild project model update` again.

## DDB-422

**Definition cannot be edited automatically** (error)

`project model update` edits definitions by minimal text splices located with the YAML parser's positions, which needs block style for the lists it changes.

- Supported: A `columns:` list written in block style.
- Fix: Rewrite the part named in the message in block style, or edit the definition by hand.

## DDB-424

**Committed rendered file is out of date** (error)

The rendered load operations are committed and executed exactly as written, so they must match what the current models render to. Planning is blocked for a model whose files differ.

- Supported: Files under rendered/ identical to a fresh render of the current models.
- Fix: Run `dbdatabuild project compile` and commit the result.

## DDB-430

**Object changed outside the tool** (error)

The target's catalog hash for this object differs from the last recorded one (DESIGN.md 12.2). Planning for the model and everything downstream of it is blocked until a person decides.

- Supported: A live shape equal to the last shape the tool recorded for the object.
- Fix: Review the change, then run `dbdatabuild connection deploy --ack drift:<object> --reason <why>` to accept the live shape as the new baseline, or restore the object.

## DDB-431

**Incremental model changed since its last load** (error)

Rows already loaded were produced by the old query. Loading more rows with a changed query would mix two definitions in one table, so planning is blocked until a person decides (DESIGN.md 11).

- Supported: An incremental model whose query is unchanged since the last load, or a change that a person has acknowledged.
- Fix: Review the difference, then run `dbdatabuild connection deploy --ack definition:<model> --reason <why>`, or request a backfill.

## DDB-432

**Existing object was not adopted** (error)

The tool does not take over an object it did not create without an explicit answer. Choosing `stop` stops planning for the model.

- Supported: An answer of `adopt` for objects that exist on the target but have no tool record.
- Fix: Answer the adoption question with `adopt`, or rename the model, or remove the existing object.

## DDB-433

**Model skipped because an upstream model is blocked** (warning)

A model is not planned while something it reads from is blocked or skipped (DESIGN.md 11).

- Supported: Every upstream model planned or unchanged.
- Fix: Resolve the block on the upstream model named in the message.

## DDB-434

**Model cannot be planned** (error)

Planning for this model stopped; the message says why.

- Supported: A model whose declared columns map to native types and whose query renders for the target.
- Fix: Fix the problem the message names.

## DDB-435

**Plan file is invalid or was edited** (error)

A plan records the exact statements applying it will run, and a content hash over all of it (DESIGN.md 10.3). A hand-edited or damaged plan is refused rather than applied.

- Supported: A plan file exactly as `connection deploy` wrote it: every key known, its content hash matching.
- Fix: Generate a new plan with `dbdatabuild connection deploy`. A plan is never edited by hand.

## DDB-436

**Plan step needs an explicit allowance** (error)

Risk classes are decided at plan time and enforced at apply time (DESIGN.md 10.4). No flag is implied by another, and destructive allowances name objects, never `all`.

- Supported: Risky steps with `--allow-risky`; destructive steps with `--allow-destructive <object>` naming each object they change.
- Fix: Review the plan report, then repeat the command with the allowance the message names. Nothing was executed.

## DDB-437

**Plan is stale** (error)

The plan was made against a different state of the target than the one that exists now (DESIGN.md 10.3). Applying it could do something its reviewer never saw, so it is refused.

- Supported: A live target whose hashes and resolver results equal the ones the plan recorded.
- Fix: Generate a new plan with `dbdatabuild connection deploy`. A stale plan is never applied or adjusted.

## DDB-438

**Plan was already applied or partly applied** (error)

Plans are single-use. A plan that completed is never run again. One that stopped part-way continues only when the live objects are exactly in the recorded intermediate state (DESIGN.md 10.3).

- Supported: A plan that was never applied, or a partly applied one resumed with `--resume`.
- Fix: Use `dbdatabuild connection deploy --apply-plan <plan>` for a plan that stopped part-way, or generate a new plan.

## DDB-439

**Another apply holds the application lock** (error)

Applies are mutually exclusive per target (`sp_getapplock` on SQL Server, an advisory lock on PostgreSQL). The tool does not wait or queue.

- Supported: No other apply running against this target.
- Fix: Wait for the other apply to finish, then run this one again.

## DDB-440

**A plan step failed** (error)

Steps stopped at the failure; later steps did not run. The step's status and the objects' hashes are recorded.

- Supported: Every step completing.
- Fix: Read the statement log named in the output, fix the cause, then `dbdatabuild connection deploy --apply-plan <plan>` or generate a new plan.

## DDB-441

**A step's result differs from the plan** (error)

After each DDL step the tool recomputes the object's shape hash and compares it with the plan's expected result (DESIGN.md 10.3). A mismatch stops the apply and blocks dependents.

- Supported: A shape hash after each DDL step equal to the one the plan promised.
- Fix: Inspect the object, then generate a new plan.

## DDB-442

**Working tree has uncommitted changes** (error)

Applies record the git commit; from a dirty tree that commit would not describe the code and plan that were used (DESIGN.md 10.3).

- Supported: A clean working tree, so the commit recorded with the apply identifies what ran.
- Fix: Commit or stash the changes, or pass `--allow-dirty` to apply anyway (the dirty flag is recorded).

## DDB-443

**A column's recorded history contradicts what was decided** (warning)

The warning is information, not a block: the operator decides what is a continuing concern. An acknowledgement is recorded with who made it and why, changes no data, and is tied to the one plan whose decision it is about.

- Supported: A recorded backfill after a `backfill_later` decision, or an operator's acknowledgement that none is wanted.
- Fix: Run the backfill (`dbdatabuild connection deploy --backfill <model>=<operation>`), or accept the situation with `dbdatabuild connection deploy --ack history:<model>.<column> --reason <why>`.

## DDB-444

**Another node reads a column the plan drops or retypes** (error)

The nodes every serving group the run is given serves are asked before a column goes (the compatibility check): the message names each reader, its channel and, for a page or an app, the model it reads the column through. The apply waits for the person's confirmation and goes ahead with it; nothing that can work is refused. A reader no group serves is not found. A run that is given no serving group's nodes asks nothing and says so.

- Supported: A plan whose drops and retypes touch no column that another node (a Build model, a replication, an entity model, a semantic model, an app or a page) reads in any channel the serving groups asked serve, or whose readers the person confirmed.
- Fix: Publish the readers without the column first, then apply (expand, then contract); or confirm each reader and apply anyway with `--allow-consumer <node id>` (or `<name>@<channel>`, or its name for every channel), which is recorded in the apply's document. A server that could not be asked is confirmed with `--allow-consumer server:<name>`. Nothing was executed.

## DDB-445

**Apply was stopped by the operator** (error)

The operator asked to stop (from the terminal interface). A step that had started finished; the next one never started, so nothing is half done, and the migration is recorded as failed so that --resume can pick it up.

- Supported: an apply that runs every step, or is stopped between two of them
- Fix: `dbdatabuild connection deploy --apply-plan <plan>` continues from the next step if the objects are still in the state the finished steps left them in.

## DDB-446

**There is no compiled refresh plan for the connection** (error)

A refresh runs the loads of a refresh plan that the project compiled for the connection. It reads the compiled files (every load of the connection in `loads.yml`, and the plan's own file), so it can run on a machine that only has the committed files and a login. They are written by `project compile`; a project that was never compiled, a connection no model declares, or a plan name no model's `refresh:` uses, has none.

- Supported: A `rendered/<connection>/loads.yml` and a `rendered/<connection>/refresh/<plan>.yml` that `project compile` wrote, committed with the project.
- Fix: Run `dbdatabuild project compile` and commit `rendered/`.

## DDB-447

**An object a refresh uses is not in the structure the project expects** (error)

A refresh never changes structure. When an object is behind (a column was added to the model and not yet deployed, a table was never created, or something changed it outside the tool), the loads would fail or load the wrong thing, so the refresh stops before it runs anything and says which objects, with the shape expected and the shape found.

- Supported: Every object the refresh uses has the shape the compiled project expects, as the check chosen for the refresh finds it (`refresh.check`).
- Fix: Deploy the project (`dbdatabuild connection deploy`), or compile again if the plan is out of date; `--check none` skips the check, `--on-fail warn` reports and runs.

## DDB-448

**A file a refresh plan names is not the one it was compiled from** (error)

The compiled files name each script a refresh runs by path and hash, and each member of a refresh plan names its load plan by hash. A script that is missing or has another content than when the project was compiled means the committed files disagree with each other; the refresh runs nothing rather than guess which one is right.

- Supported: Load scripts, resolvers and hook scripts with the hashes `loads.yml` recorded, and load plans with the hashes the refresh plan's file names.
- Fix: Run `dbdatabuild project compile` and commit the result.

## DDB-449

**A refresh plan runs a load that needs a value from a person and gives none** (error)

A scheduled refresh has nobody to ask. A load whose input has no default and no resolver (the `start` and `end` of a range load) can be in `loads.yml` and be run by a person who gives the values, but it can be in a plan only if the plan's membership supplies them; otherwise the plan could not run unattended, and the project refuses it when it is compiled.

- Supported: a membership that gives a value (`inputs: { start: 2024-01-01, end: 2024-02-01 }`) for every input of its load that has no default, or a load without such inputs
- Fix: Add `inputs:` with the missing values to the membership in the model's `refresh:`, or take the load out of the plan and give the values at the command (`--input name=value`).

## DDB-450

**There is no refresh plan of that name for the connection** (error)

A plan exists when some model's `refresh:` names it, or when a model with a default load says nothing (the plan `default`). The name given is none of the plans compiled for this connection.

- Supported: one of the plans compiled for the connection (`rendered/<connection>/refresh/<plan>.yml`)
- Fix: Run `dbdatabuild connection refresh` without a plan to list the plans, or `dbdatabuild project compile` if a model's `refresh:` was changed.

## DDB-451

**An input's resolver cannot be used** (error)

A resolver is checked when the project is compiled, so a typo is not found at two in the morning. An expression is evaluated by DuckDB in an empty sandbox: it can compute (dates, intervals, `date_trunc`, `last_day`, `strftime`, `coalesce`, a lookup in a literal list) and it can read nothing, so a table, a table function or a name that is not an input, a parameter or a run variable is refused. A name DuckDB reserves (an input called `end`) is written in double quotes in an expression: `"end" - 7`. A `target` or `source` resolver is written in DuckDB dialect over the project's models and lowered for the engine it runs on, like a model's query; a construct the engine cannot do refuses it, and the message says which.

- Supported: an `expression` resolver that DuckDB reads as one expression or one SELECT without FROM, naming only the load's other inputs, `${project.x}` and `${connection.x}` parameters and the run variables `run_started`, `plan` and `connection`; a `target` or `source` resolver that lowers and renders for the engine it runs on
- Fix: Correct the resolver in the load's `inputs:`; an expression that needs a table is a `target` resolver.

## DDB-452

**The inputs of a load depend on each other in a circle** (error)

An expression may name the load's other inputs (`start: current_date - days`), and the inputs are resolved in dependency order, so `days` is known before `start`. Two inputs that each need the other cannot be resolved in any order. The compile refuses them, naming the circle.

- Supported: inputs whose expressions name inputs that do not (directly or through others) name them back
- Fix: Take the name of one input out of the expression of the other, or give one of them a value that needs no other input.

## DDB-453

**An input has no usable value** (error)

The message names the input, the load and the resolver. A resolver that returns no row, more than one row, the wrong columns, or a value that does not fit the type (a time of day for a DATE, a fraction for an INTEGER, a text that is not a date) is an error: the value is never changed to make it fit. NULL is `on_null`: `fail` (the default) stops the load and asks for a value, `initial` uses the input's default, `skip_load` does not run the load (which is not a failure). In a refresh the load fails with `failed: input` and the plan's failure rules apply.

- Supported: a resolver that returns exactly one row (one column for one input, the named columns for `provides`) whose value fits the input's type, or NULL where `on_null` says what to do
- Fix: Fix the resolver, or give the value yourself: `--input <model>.<load>.<name>=<value>` replaces the resolver, which is then not run.

## DDB-454

**Computed inputs are not what the plan was made with** (error)

A deploy computes its inputs when it plans and shows them in the plan; `apply` computes them again. If any differs (a clock-based input moves at midnight, a maximum moves when data arrives) the deploy stops and shows each moved input with the planned and the new value, rather than load a range nobody looked at. An interactive apply lets the deployer approve and continue with the new values. A non-interactive apply exits 1 and prints each override as it would be typed (`--input orders.backfill.start=2026-03-01`); appending them to the same command is the explicit way to say yes with these values. `--yes` does not approve moved inputs. An input pinned with `--input` when planning is not computed, so it cannot move. Both values are recorded in the event.

- Supported: the same values at apply as at plan time, or the deployer's approval of the new ones
- Fix: Review the new values and approve them (an interactive apply asks), or run the same command again with the printed `--input` overrides, which pin each value.

## DDB-455

**A readonly connection cannot be written, built on or tracked on** (error)

`readonly` in a connection's `engine` is a promise the tool keeps in layers: no `_WRITE` login is ever read for the connection, and it is refused as `tracking.connection`, as a connection of a model (the destination of a build or a copy), and as the connection of `connection deploy`, `refresh`, `seed`, `publish` and `init`. The account's own rights on the system remain the real guarantee.

- Supported: a `readonly` connection as the origin of a copy, of a mapped model or of a native query, as a `source` resolver's connection, and as the subject of `connection inspect`, `compare`, `monitor` and `project import`
- Fix: Use the connection only as an origin, give the model or the tracking a connection that is not `readonly`, or take `readonly` out of the connection's `engine` if the tool should write there (it will then need a `_WRITE` login).

## DDB-456

**A dialect profile is not valid** (error)

A dialect profile is data: what an origin needs to know about the SQL a system takes (how to quote a name, how a parameter is written, what to send to see it answers). Every field left out is the base's, `ansi` unless `extends` says otherwise. A profile that cannot be built is refused when the project is loaded, so a typo is not found when a copy runs.

- Supported: a `dialects:` entry with a lower-case name that is not a keyword of `engine`, optionally `extends` a built-in (ansi, duckdb, sqlserver, postgres, fabric) or another profile, and the fields `quote`, `parameters` (named_at, positional, numbered), `ping` (one SELECT), `catalog` (information_schema, odbc, none), `identifier_case` (preserve, upper, lower), `limit` (limit, top, fetch) and `types`
- Fix: Correct the entry the message names. A name that collides with a keyword (readonly, odbc, postgres, ansi...) is renamed; a value outside the choices is one of them.

## DDB-457

**The committed dialects file cannot be used** (error)

The file records which dialect each `readonly flightsql` connection without a dialect keyword was found to have, so that `project compile` and the plans do not depend on a call to the server. A file that is damaged, has an unknown key or a value outside the choices, or whose `profile_hash` is not the hash of its `profile` (it was edited by hand) is refused, and the connection is read as `ansi` until it is repaired: the tool never guesses what a damaged file meant.

- Supported: `dialects.lock.yml` as `dbdatabuild project update` writes it: a `format: 1` mapping with one entry per connection, each with a built-in or declared `dialect`, a `profile` of valid fields and the `profile_hash` of those fields
- Fix: Run `dbdatabuild project update` to write the file again from the servers, or restore the committed copy. Do not edit the profile by hand: to choose a dialect yourself, name it in the connection's `engine`.

## DDB-458

**A flightsql connection has no committed dialect** (warning)

A copy that reads from a Flight SQL server writes its read in the server's dialect (how a name is quoted). With no keyword in `engine` the tool can ask the server, but a compile must not depend on a connection, so the answer is recorded by `dbdatabuild project update` in `dialects.lock.yml`. Without it the read is written for `ansi`: double-quoted names, which most systems take.

- Supported: a `readonly flightsql` connection whose `engine` names a dialect (`readonly flightsql postgres`), or has an entry in `dialects.lock.yml`
- Fix: Run `dbdatabuild project update` to ask the server and commit the answer, or name the dialect in the connection's `engine`. Until then the dialect is `ansi`.

## DDB-459

**The committed dialects file has an entry that is not used** (warning)

An explicit dialect keyword in `engine` always wins over the one found on the server, and a connection that is not a Flight SQL one, or is no longer in the project, has nothing to discover. The entry is ignored and the keyword (or `ansi`) is used.

- Supported: an entry in `dialects.lock.yml` only for a `readonly flightsql` connection of the project whose `engine` names no dialect
- Fix: Run `dbdatabuild project update`, which removes the entry, or delete it.

## DDB-460

**The server now reports a different dialect than the committed one** (error)

A copy's read is committed text in the origin's dialect. Asking the server again before the origin's turn and finding another dialect (a different system behind the proxy, or a changed identifier quote) means that text may no longer be right, so the origin fails (`failed: origin`) and the text is never changed silently.

- Supported: the dialect and profile recorded in `dialects.lock.yml`, which the committed plans were written for
- Fix: If the change is expected, run `dbdatabuild project update`, review the change to `dialects.lock.yml` and compile again; otherwise find out why the server behind the connection changed.

## DDB-461

**The project is not up to date with its connections** (error)

`dbdatabuild project update --check` writes nothing and fails when running it would change a file: a dialect found on a server, a mapped model whose table has changed, or a definition that is out of step with its query. Each difference is shown with the file and what would change.

- Supported: a project whose committed dialects file and mapped models say what the servers and tables say now
- Fix: Run `dbdatabuild project update` (add `--offline` to leave the connections alone), review the diff, and commit what it writes.

## DDB-470

**A path is outside what the project file commands may touch** (error)

`project file` is how a console or an agent edits a project, so it is confined to the project tree: a path that escapes it, an absolute path, a path through a link that leaves the tree, and the repository's own `.git` folder are refused before anything is read or written.

- Supported: a relative path inside the project, written with `/` or `\`, that does not climb out with `..`, is not absolute, goes through no symbolic link, and is not under `.git/`
- Fix: Name the file relative to the project root (`models/marts/fct_orders.sql`).

## DDB-471

**The file is not the version the change was based on** (error)

Every change names the version it was made from, so a second editor's work is never overwritten silently. The hash is the SHA-256 of the file's text with line endings read as LF, as `project file list` and `read` report it.

- Supported: a write, move or delete that carries the hash of the file's current content (`--expect-hash`), or `--create` for a file that must not exist yet
- Fix: Read the file again (`project file read`), apply the change to what is there, and send the new hash.

## DDB-472

**The file cannot be used as asked** (error)

The file is missing, is a directory, is not UTF-8 text, is larger than the limit, or the destination of a move already exists.

- Supported: an existing text file (UTF-8, at most 1 MiB) to read, move or delete; a destination that does not exist yet for a move or `--create`
- Fix: Check the path with `project file list`; binary or large files are not edited through these commands.

## DDB-501

**Login not configured** (error)

Credentials come from the runtime environment only (DESIGN.md 9.2). There is no fallback from one login to the other: a read-only command never silently uses the write login.

- Supported: A connection string in the environment variable named in the message, for the login this command needs.
- Fix: Set the variable in the runtime environment (never in the repo). Read-only commands use the read login, mutating commands the write login.

## DDB-502

**Statement refused by the mutation gate** (error)

Every write goes through one gate that checks the statement's origin and effect class against the command that is running (DESIGN.md 9.3). Nothing was executed.

- Supported: Only statements from a plan step or a tracking-table writer, of an effect class the running command permits.
- Fix: This is a bug in the tool if it was not caused by an edited plan. Report it with the command line used.

## DDB-503

**Statement log could not be written** (error)

A statement is recorded before it runs. If the record cannot be written the statement is not executed.

- Supported: A writable statement log directory.
- Fix: Make the log directory writable, or set it elsewhere in the project configuration.

## DDB-504

**Read statement refused** (error)

Read-only commands run catalog and tracking-table queries through a guard that refuses anything that could change data. The read login's permissions are the real enforcement; the guard is a second layer. Nothing was executed.

- Supported: A single SELECT (or WITH ... SELECT) statement with no data-changing keywords.
- Fix: This is a bug in the tool. Report it with the command line used.

## DDB-505

**Tracking tables are missing or have an unknown layout** (error)

Planning and applying need the tracking tables to compare hashes and to record what was done. The tool finds them in the engine's catalog with the read login, so a login that is denied the metadata of those tables sees none (checked on SQL Server 2022: with `DENY VIEW DEFINITION` the tables are reported as missing; with SELECT on the schema and no VIEW DEFINITION they are found, and only routine definitions are unreadable, DDB-235).

- Supported: The tracking tables created by `dbdatabuild connection init` (in the tracking schema name), at a layout version this tool knows.
- Fix: Run `dbdatabuild connection init` (review its script first), or use a newer tool if the layout is newer. If they exist, the read login cannot see them: it needs SELECT on the tracking schema name, and on SQL Server an explicit DENY VIEW DEFINITION hides them from the catalog.

## DDB-601

**A project test failed** (error)

A metadata rule is a DuckDB SELECT over the metadata views (`metadata_columns`, `metadata_models`, `metadata_lineage`, `metadata_indexes`, `metadata_foreign_keys`, `metadata_loads`, `metadata_hooks`, `metadata_native_types`, `metadata_index_advice`, `metadata_upstream`, `metadata_ancestors`, `metadata_dependency`, `metadata_info`, `metadata_current`) that returns the violations. Each returned row is one violation. An `error` rule makes `test` exit non-zero; a `warning` rule is reported with this code at warning severity and does not, unless `--strict` is given.

- Supported: a test that returns no violations: a metadata rule (`tests/metadata/<name>.sql`) whose SELECT returns no rows
- Fix: Read the violating rows (shown with the finding and in `dbdatabuild project tests run --format json`) and fix the models, or change the rule. A rule that should only advise says `-- severity: warning` at the top of the file.

## DDB-602

**A project test could not run** (error)

A rule that fails to run is an error whatever its severity: a rule nobody can run protects nothing. The metadata views are built from the same documents `project show metadata` prints, in an in-memory DuckDB with file and network access off.

- Supported: a rule whose SQL DuckDB can run over the metadata views
- Fix: Fix the SQL (the message is DuckDB's). Run `dbdatabuild project tests run --format json` to see it, and query the views by hand with `dbdatabuild project show metadata --format json` for the documents they are built from.

## DDB-603

**A project test is not a single SELECT** (error)

A rule only reads: it is one SELECT statement. Several statements, DDL, DML and files with only comments are refused before anything runs.

- Supported: one SELECT (or WITH ... SELECT) statement
- Fix: Make the file one query that returns the violating rows.

## DDB-610

**A semantic file is not valid** (error)

A semantic file is a catalog (the format of the semantic layer, docs/semantic/catalog.md) without its physical layer: the tables, their columns, types and keys are generated from the models, so a file that writes them is refused instead of read beside what the models say. Syntax errors, duplicate keys, anchors and aliases, unknown keys, values of the wrong shape and two files with one `name:` are all this code.

- Supported: a file in `semantic/` that is strict YAML of the shape `schemas/semantic.schema.json` describes: dimensions, measures, hierarchies, calendars and segments, with no `tables` and no source `kind`
- Fix: Correct the file at the reported line. `dbdatabuild project agent-kit` writes the schema for an editor. Name a model of the project in each binding and measure, and a connection as the source; the tables are generated.

## DDB-611

**A semantic file names a model the project does not have** (error)

A binding's `table:` is a model (`marts.dim_customer`), never a database table: the physical table is whatever the model builds on the connection. The check runs on every `project compile`, so a model that is renamed or removed breaks the semantic files that use it, at the line that names it.

- Supported: the name of a model of the project (built or mapped) in each `table:` of a binding or measure, and in `from:` and `to:` of a relationship
- Fix: Fix the spelling, or add the model (`dbdatabuild project model create`, or `project import` for a table that exists).

## DDB-612

**A semantic binding names a model that is not on that connection** (error)

A binding's key (and a measure's `source:`) is a connection, and the model it names must exist there: the generated physical table is that model's table on that connection. `default` names the project's one default connection.

- Supported: a binding or measure whose model is built or mapped on the connection it is bound to
- Fix: Bind it to a connection the model is on, or add the connection to the model's `connections:`.

## DDB-613

**A semantic file names a column the model does not declare** (error)

Columns come from the model's definition, so the semantic file cannot drift from what is built: renaming or dropping a column in a model is a compile error here until the binding follows.

- Supported: a `column:` that is one of the declared columns of the model its `table:` names
- Fix: Fix the spelling, or use the column's new name: a column that was renamed in the model breaks every binding that used it. `dbdatabuild project show semantic` lists what is bound to what.

## DDB-614

**A semantic attribute's type disagrees with the column it is bound to** (error)

The column's logical type is the model's declared type (VARCHAR is string, INTEGER and BIGINT integer, DECIMAL and DOUBLE number, DATE date, TIMESTAMP datetime). A mismatch would make the semantic layer read the column as something it is not.

- Supported: an attribute of type string, integer, number, boolean, date or datetime bound to a column of that logical type
- Fix: Change the attribute's `type:`, or bind it to a column of the type it says.

## DDB-615

**A semantic relationship is not many-to-one by the model's grain** (error)

Relationships are many-to-one: the columns of the `to` model are its declared grain (or a unique key). A generated test also checks the data (`connection check`): rows of the `from` model with no match, and a grain that is not unique.

- Supported: a relationship whose `to_columns` are the `grain` of the model it points to (so each row of the `from` model matches at most one row)
- Fix: Point `to:` at the model that is keyed by those columns, or declare the grain of the `to` model.

## DDB-616

**A semantic file names a connection that is not a source** (error)

A source of the semantic layer is a Build connection. A read-only origin (DuckDB, ODBC, Flight SQL) cannot be one yet, and neither can a connection whose name the catalog format cannot carry.

- Supported: the name of a connection of the project that builds tables (lowercase letters, digits and underscores), or `default` for the project's one default connection
- Fix: Name a connection declared in dbdatabuild.yml, or say `default`.

## DDB-617

**A semantic model is not valid** (error)

Everything the semantic layer's own validation finds that has no code of its own here: a hierarchy level that is not a dimension, a calendar that is not a time dimension, a measure computed from itself, an attribute no relationship reaches, and the like.

- Supported: a semantic model that passes the catalog validation: known members, reachable attributes, calendars and hierarchies over real dimensions, derived measures over real measures
- Fix: Read the message: it starts with the validation code (in brackets) and is at the line of the file it is about. `docs/semantic/catalog.md` describes each block.

## DDB-618

**A foreign key declared on a model does not match its target** (error)

A foreign key on a built model is a claim about the data, never a constraint created in a database: a generated test (`connection check`) counts the rows whose key the target lacks, and a semantic model of the project reads the key as a many-to-one relationship named like the key. It is many-to-one by the target's grain, so the referenced columns are that grain.

- Supported: a `foreign_keys:` entry of a built model whose `references.table` is a model of the project and whose `references.columns` are that model's declared columns and its grain
- Fix: Point `references.table` at a model of the project, name its columns, and use the columns of its `grain`; or remove the key.

## DDB-620

**A connection file is not valid** (error)

A project's connections are one file each, in the format every DbData product shares. The shared loader reports unknown keys, plaintext credentials and a wrong `schema`; this tool also refuses what it does not use (an address, a connection string, a login or timeout settings, which belong to the environment of the person running it; how the connection is secured is the file's `tls:` block) and a name that is not the file's.

- Supported: `connections/<name>.yaml` with `schema: connection/1`, a `name` equal to the file name, an `engine` (sqlserver, postgres, fabric, duckdb, odbc or flightsql), optionally `dialect` and `access: readonly`, and the tool's own settings under `extensions.build`
- Fix: Correct the file at the reported line (`dbdatabuild project agent-kit` writes `schemas/connection.schema.json` for an editor). A login is never in the file: it is the environment variable `DBDATAKIT_BUILD_<NAME>_<READ|WRITE>`.

## DDB-621

**Connections are declared in the project file** (error)

Connections moved out of dbdatabuild.yml so the console, Sync and Proxy read the same file format. Nothing was converted: the project is not loaded until the entries are moved.

- Supported: no `connections:` in dbdatabuild.yml: each connection is `connections/<name>.yaml` (schema: connection/1)
- Fix: Move each entry of `connections:` to its own file: `connections/<name>.yaml` with `schema: connection/1`, `name`, `engine` (the driver), `dialect`, `access: readonly` where the entry said `readonly`, and the rest under `extensions.build`. The templates show the form.

## DDB-622

**A check of a model is not valid** (error)

Checks are the shared check model of the suite (`DbDataKit.Quality`), stored with the dataset they are about. The reader is strict, like every file of this tool: an unknown kind or key, a range whose minimum is above its maximum, a referential check that names no target, a check id used twice, a dataset that is not the model, a check on a column the model does not declare. Nothing is evaluated here: a check is read, validated and shown (`project show metadata`).

- Supported: `checks:` in a model's file (and `checks:` in a column's declaration) are check/1 entries: `id`, `kind` (not_null, unique, accepted_values, range, referential, freshness, row_count_change), the kind's own keys, `severity` (warn or block) and `on_error` (alert or block). A check in a model's file is about that model and names only columns the model declares; a check in a column's declaration is about that column.
- Fix: Correct the check at the reported line (`dbdatabuild project agent-kit` writes `schemas/model.schema.json` for an editor). The text names the shared code of the check model (`DBD-QLT-nnn`, or the shared `DBD-nnn`); `docs/models.md` has the section.

## DDB-623

**A model file's format does not match what it says** (error)

A model file is written in the lowest format that can say what it says: a file with no `checks` has no `schemaVersion` and is read as before. A file with `checks` must say `schemaVersion: 2`, so that a tool that knows only the first format refuses the whole file by an unknown key, naming the file and the line, instead of building the model without its checks. A `schemaVersion` above what this tool reads is refused with both numbers.

- Supported: `schemaVersion` absent or 1 (a model file of the first format), or 2 (the format that may carry `checks`); a file that has `checks:` says `schemaVersion: 2`.
- Fix: Add `schemaVersion: 2` to a model file that uses `checks`, or remove the section; for a newer `schemaVersion`, upgrade the tool.

## DDB-900

**Internal error (tool bug)** (error)

An unhandled exception occurred. This is a bug in the tool, not in your configuration.

- Supported: n/a
- Fix: Report this with the command line used.
