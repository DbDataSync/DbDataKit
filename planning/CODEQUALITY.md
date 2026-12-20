# CODEQUALITY: guidelines for how code is written, and analyzers chosen by what they find

## Goal

Code in the suite follows a short set of guidelines for async work, threads and disposal, written in `docs/code-standards.md`, with a written
escape hatch for the place where a guideline proves too strict. Analyzers check the guidelines where an analyzer can, and each analyzer rule is
turned on only after it has been tried on the repository and shown to find real problems more often than it flags reasonable code.

## What exists today

- `docs/code-standards.md`, "Async work, threads and disposal", holds the guidelines and how an exception is written.
- The analyzer trial counted what each async, threading and disposal rule finds on the whole repository, sorted samples of each into real
  problems, reasonable code and noise, and proposed a rollout: `planning/plans/CODEQUALITY/REPORT.md`, with the counts per project and the
  findings of the proposed rules beside it. `codequality-trial/run.sh` measures it again. Nothing is turned on.
- The root `.editorconfig` makes five analysis rules errors (`CA2016`, `CA1001`, `CA5359`, `CA1806`, `CA2208`), each one a bug, and sets no other
  analysis rule. Warnings are errors in every product, so any rule that is turned on fails the build.
- A text search of `dev` (2,338 non-test C# files) found no hand-built threads, no `async void` and no finalizers, and 107 `Task.Run` calls, 391
  locks, 255 blocking waits on tasks, 17 fire-and-forget calls, 461 explicit `Dispose` calls, 62 event subscriptions and 5 uses of `Channel<T>`.
  These are places to look at, not defects.
- The review of the wslc code (CTRHOST-2) found threads started per call and abandoned on a timeout, steps of a stop run in parallel,
  fire-and-forget starts, event handlers never removed, objects left for the finalizer, and one real race (fixed with a test). The wslc changes
  themselves are CTRHOST-2's.

## The escape hatch

A guideline is followed unless there is a reason not to, and the reason is written where the code departs from it. For a rule an analyzer checks,
the exception is a suppression on that one place with its justification written in it (`[SuppressMessage("...", "CA2000", Justification = "the
caller owns the stream")]`); a repository check refuses a suppression with no justification, and no rule is turned off for a whole project. For a
guideline no analyzer checks, the exception is a short comment at that place saying why.

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| CODEQUALITY-2 | **Decide the analyzers from the trial's findings:** the owner and the session walk through the trial's findings (`planning/plans/CODEQUALITY/`) and decide, rule by rule and finding by finding where the report sorts them, which rules are turned on, where, and which findings are fixed or justified; the outcome is written into `docs/code-standards.md` and the rollout tasks are written from it | none | S | checked by hand: every rule in the report has the owner's decision recorded |

## Needs from other subjects

None.
