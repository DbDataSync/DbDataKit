# SANDBOX-24 (resumed 2026-12-04)

Owner's answers of 2026-12-04: P68 (a)+(c), P69 as built, P70 (b).

## Built so far

- `DbDataKit.Jobs.Api` holds IRun, the file ledger, the inbox and the work queue (namespace still `DbDataKit.Jobs`, with forwards).

## Left

- Namespace `DbDataKit.Jobs.Api`; drop the type forwards; jobs, samples, templates, manifest generator and docs use it; release note.
- Move the rest: progress, status line, counts, answer, refused records, steps and units, the streaming step's payload, Build's tracking copy,
  quality results (plain records, no reference to DbDataKit.State), the exceptions a job sees (plain classes).
- Contract test: every public type is an interface, record, enum or plain exception class.
- Record P68-P70 in the docs; rewrite and then remove the SANDBOX-24 row.

## Open questions and defaults

(none yet)
