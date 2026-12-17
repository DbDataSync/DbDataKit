# CODEQUALITY: guidelines for how code is written, and analyzers chosen by what they find

## Goal

Code in the suite follows a short set of guidelines for async work, threads and disposal, written in `docs/code-standards.md`, with a written
escape hatch for the place where a guideline proves too strict. Analyzers check the guidelines where an analyzer can, and each analyzer rule is
turned on only after it has been tried on the repository and shown to find real problems more often than it flags reasonable code.

## What exists today

- `docs/code-standards.md`, "Async work, threads and disposal", holds the guidelines and how an exception is written; CODEQUALITY-1 tries the analyzers that can check them.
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
| CODEQUALITY-1 | **Which analyzers earn their place, and how they are turned on:** try the async, threading and disposal analyzers on the whole repository as warnings that do not fail the build, and count what each rule finds per project: the SDK's CA2000, CA2213, CA1849 and CA2012, `Microsoft.VisualStudio.Threading.Analyzers` (VSTHRD002, VSTHRD100, VSTHRD110 and its other async rules), `Meziantou.Analyzer`'s async and cancellation rules, `AsyncFixer`, and `Microsoft.CodeAnalysis.BannedApiAnalyzers` for `Thread` and `Task.Run` in the projects that own native or COM objects. For each rule, sample its findings and sort them into real problems, reasonable code the rule flags, and noise; then recommend which rules to keep, at what severity, in which projects, how a reasonable exception is written (a suppression with its reason), and the order to turn them on and fix their findings. The guidelines this checks are in `docs/code-standards.md` once the owner has agreed them. Nothing is turned on until the owner has seen the counts and the recommendation | none | M | a report on the task's branch gives each rule's count per project, sampled findings in each class and the recommended rollout; the owner has answered it |

## Needs from other subjects

None.
