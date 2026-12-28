# CHANNELS-3: Sync trial run (work in progress)

## Built so far

- Nothing yet: design below.

## Design being built

- A manual task `trial` of every replication set: inputs `replication` (required), `rows` (1 to 100000), `mapping` (empty: every mapping).
- It opens each connection of the replication as the channel binds it (`ResolveConnection`), writes a copy of `config/` in the run's scratch with
  those addresses, and runs one whole-table bulk-load pass per mapping through `RunExecutor`, capped at `rows` rows. It keeps no progress, so no
  position moves; each pass is a `pass-record` step and the run records the step `trial` with the limit.
- The Runs tab of a Sync project gets **Trial** per replication, with the rows; in a production channel it warns and runs.

## Choices

- Example: Ana runs a trial of `orders` with 50 rows in `test`, whose slot `dw` is bound to `dw-test`. The run writes at most 50 rows into
  `dw-test`'s copy of each target table; the drain in `prod` keeps its position.
