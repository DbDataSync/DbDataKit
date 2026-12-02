# CI-2 work in progress

Branch `backup/ci-2`, from `origin/next` with `backup/ci-14` and `backup/ci-1` merged, then `origin/next` merged.

## Built so far

- `.github/workflows/promotion.yml`, `scripts/promotion.py` (report, retried, require-green) and its tests, the tier 3 gate in every release
  workflow, Build's conformance without a schedule, `wip` off pull requests into `main`, the push switch in `_changes.yml` (off),
  `check_branches.py` refusing a forced push in the promotion run, the docs.
- Checked on GitHub: a red scratch run (checks and wip) named the failed suites and left its target alone (run 46806092610); a green scratch
  run fast-forwarded `backup/ci-2-promotion-target` with the run's own token over 27 commits that change workflow files (run 46807126252); a
  scratch run that found the target ahead of the tested commit refused with its message (run 46806096781).

## Not done

- The full tier 3 scratch run (`backup/ci-2-promotion-full`) is running; its result goes into the report.

## Open questions

- none beyond the proposals CI-P13 to CI-P16 in the subject file.

## Defaults taken

- written as CI-P13 to CI-P16.
