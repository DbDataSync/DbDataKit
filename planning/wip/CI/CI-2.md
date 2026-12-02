# CI-2 work in progress

Branch `backup/ci-2`, from `origin/next` with `backup/ci-14` and `backup/ci-1` merged.

## Built so far

- nothing yet; reading the workflows.

## Plan

- `.github/workflows/promotion.yml`: tier 3 on `next`, the report job, the fast-forward of `main`.
- `scripts/promotion.py`: the release gate (`require-green`), the tests retried in the last week, the summary of a red run.
- the release workflows: the tier 3 gate for a stable release.
- Build's conformance: out of its nightly schedule, into the promotion run.
- `pull-request.yml`: `wip` only on pull requests into `next`.
- `_changes.yml`: the switch of CI-P1 (pushes run only what their pull request ran), off.

## Open questions

## Defaults taken
