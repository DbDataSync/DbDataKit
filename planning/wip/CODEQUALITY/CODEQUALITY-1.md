# CODEQUALITY-1 (work in progress)

Trial branch only: nothing here merges into dev as it is; the owner decides from planning/CODEQUALITY-1-report.md.

Built so far:
- The trial switch `-p:CodeQualityTrial=true` in the root Directory.Build.props, the four analyzer versions in Directory.Packages.props,
  codequality-trial/ (globalconfig, banned symbols, run.sh, count.py).
- Two solution-wide trial builds (2026-12-18, after merging dev): run 1 with every rule's defaults, run 2 with CA2000/CA2213 options
  (in trial.globalconfig). Counts: codequality-trial/counts-run1.csv, counts.csv; work list of the recommended rules:
  codequality-trial/findings-recommended.tsv.
- The report, planning/CODEQUALITY-1-report.md: counts per rule, samples sorted into real / reasonable / noise, the recommended rollout.

Waiting for: the owner's answer to the report. Then, on this branch: the report's outcome goes into docs/code-standards.md (which rules check
which guideline, the escape hatch's check and the folder scoping), the trial's files (codequality-trial/, the switch, the unused package
versions) are removed, the report is deleted, and the subject file gets the rollout steps the owner keeps.

Open questions for the owner (in the report, "Recommendation"):
- Which rules, in which order. Example: step 1 turns on VSTHRD110; a developer who writes `client.StartAsync();` without await gets a build
  error naming the dropped task.
- Rules set by folder (`[**/tests/**.cs]` lowers MA0040 and CA2000 for tests), against the escape hatch's "no rule turned off for a whole
  project". Example: a test that calls `ReadAsync()` without the test's token builds; the same call in src fails.
- A new check, scripts/check_suppressions.py, refusing a suppression with no reason.

Choices:
- JDBC projects are left out of the count (build-slot.sh builds with SkipJdbc), as every dev-machine build does.
- Meziantou: only its async, cancellation, blocking, lock and disposal rules are on; every other Meziantou rule is off for the count.
- Banned APIs: Thread constructors, Task.Run, TaskFactory, ThreadPool and Parallel, in the projects that own native or COM objects.
- The full findings list (findings.tsv, 10 MB) is not committed; run.sh and count.py rebuild it.
