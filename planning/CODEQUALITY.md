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
- The review of the wslc code found threads started per call and abandoned on a timeout, steps of a stop run in parallel,
  fire-and-forget starts, event handlers never removed, objects left for the finalizer, and one real race (fixed with a test). The wslc changes
  themselves are parked with wslc (`planning/PARKED.md`, "wslc, paused until Microsoft releases a stable version").

## The escape hatch

A guideline is followed unless there is a reason not to, and the reason is written where the code departs from it. For a rule an analyzer checks,
the exception is a suppression on that one place with its justification written in it (`[SuppressMessage("...", "CA2000", Justification = "the
caller owns the stream")]`); a repository check refuses a suppression with no justification, and no rule is turned off for a whole project. For a
guideline no analyzer checks, the exception is a short comment at that place saying why.

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| CODEQUALITY-2 | **Decide the analyzers from the trial's findings:** the owner and the session walk through the trial's findings (`planning/plans/CODEQUALITY/`) and decide, rule by rule and finding by finding where the report sorts them, which rules are turned on, where, and which findings are fixed or justified; the outcome is written into `docs/code-standards.md` and the rollout tasks are written from it | none | S | checked by hand: every rule in the report has the owner's decision recorded |

## Open designs

Pending, from the lab's wslc work and not yet in the guidelines or the trial's report:

- **The guidelines do not fix the wslc hang, and no task should promise they do.** In the lab, a session stuck after 50 concurrent downloads on a
  published port in 7 of 7 runs on WSL 3.1.0 and 4 of 5 to 5 of 5 on 3.0.5, and `wslc load` followed by `wslc system session terminate` hung in 5
  of 5 on both, using wslc's own command line and no DbDataKit code. The old threaded stop, the linear stop and the linear stop with draining all
  completed 50 of 50 cycles on a plain download workload. The structural problems the review found are real and worth fixing; they are not the
  cause of that hang. A guideline's "done when" is the code and its test, never "the hang is gone".
- **Reference reading for the guidelines**, not yet linked from `docs/code-standards.md`: Microsoft's guidance on the Dispose pattern and
  `IAsyncDisposable`, the `System.Threading.Channels` documentation, David Fowler's AsyncGuidance and Stephen Cleary's writing on async and
  concurrency. The rule ids and package names the trial used were checked by the trial; these links were not opened again.
- **Where a native or COM owner is checked by a test, not an analyzer:** guidelines 5, 7, 8, 9 and 10 have no analyzer. A reproducible check for
  guideline 10 would be a test that counts the threads a stop leaves behind and fails when one remains (the wslc owner's tests are the model);
  whether to write that per owner or once in a shared helper is open.

## Needs from other subjects

None.
