# CODEQUALITY-1 (work in progress)

Trial branch only: nothing here merges into dev; the owner decides from planning/CODEQUALITY-1-report.md.

Built so far:
- The trial switch `-p:CodeQualityTrial=true` in the root Directory.Build.props, the four analyzer versions in Directory.Packages.props,
  codequality-trial/ (globalconfig, banned symbols, run.sh, count.py).

Not yet: the full-solution count, the sampled findings, the report.

Choices:
- JDBC projects are left out of the count (build-slot.sh builds with SkipJdbc), as every dev-machine build does.
- Meziantou: only its async, cancellation, blocking, lock and disposal rules are on; every other Meziantou rule is off for the count.
- Banned APIs: Thread constructors, Task.Run, TaskFactory, ThreadPool and Parallel, in the projects that own native or COM objects.
