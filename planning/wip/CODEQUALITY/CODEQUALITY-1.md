# CODEQUALITY-1 (work in progress)

Trial branch only: nothing here merges into dev; the owner decides from planning/CODEQUALITY-1-report.md.

Built so far:
- The trial switch `-p:CodeQualityTrial=true` in the root Directory.Build.props, the four analyzer versions in Directory.Packages.props,
  codequality-trial/ (globalconfig, banned symbols, run.sh, count.py).

Paused at the owner's request (2026-12-17). Counted so far: one project only (DbDataKit.Odbc.Metadata, a smoke test that the
switch works: CA2000, CA2213, RS0030 on Task.Run, MA0042/MA0045, VSTHRD003/200/202, AsyncFixer01, and the contradicting pair MA0156/MA0157).
The full-solution build has not run yet (the first attempt stopped at once: its console log pointed into codequality-trial/out before
run.sh created it; run.sh now writes that log itself).

Next step:
1. `codequality-trial/run.sh` (whole solution, through a build slot, about 30 to 60 minutes on 4 cores), then
   `python3 -I codequality-trial/count.py` (writes findings.tsv and counts.csv, prints totals per rule).
2. Sample each rule's findings into real problems, reasonable code (which guideline exception) and noise; map each rule to its guideline.
3. Write planning/CODEQUALITY-1-report.md: counts per rule per project, samples with file:line, the mapping, the recommendation
   (rules, severity, projects; SuppressMessage with Justification and the check that refuses one without; rollout batches).
4. Delete bin/obj, push, report.

Choices:
- JDBC projects are left out of the count (build-slot.sh builds with SkipJdbc), as every dev-machine build does.
- Meziantou: only its async, cancellation, blocking, lock and disposal rules are on; every other Meziantou rule is off for the count.
- Banned APIs: Thread constructors, Task.Run, TaskFactory, ThreadPool and Parallel, in the projects that own native or COM objects.
