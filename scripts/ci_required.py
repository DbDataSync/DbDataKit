#!/usr/bin/env python3
"""Which jobs of a CI run must pass, and which are run and reported without blocking.

The summary job of the workflow Pull request ("Pull request passed") and the report of the workflow Promotion (scripts/promotion.py report) both
read the `needs` of their job: one entry per suite, each with the result of the workflow it called. A suite that did not pass blocks, unless every
job of it that failed, timed out or was cancelled is one of the jobs REPORTED_ONLY names for it. Such a failure is written as a warning and to the
run's summary, naming the job, and the run still passes.

  check --needs JSON [--run-id ID] [--repo owner/name] [--skipped-passes]
      The summary job of a pull request: lists each suite's result, exits 1 when a suite blocks. A skipped suite passes with --skipped-passes
      (a suite the change does not need is skipped). When the run's jobs cannot be listed, a failed suite blocks.

It needs `gh` (GH_TOKEN, with `actions: read`) to list the run's jobs. Standard library only.
Design: docs/ci-lessons.md#jobs-that-are-reported-not-required
"""
import argparse
import json
import os
import subprocess
import sys

# {suite job key: the names of its jobs whose failure is reported, not required}. The job `wslc on Windows Server 2025` sometimes loses its
# runner: a step runs past its own limit and the job is cancelled at the job's limit with no log (docs/ci-flakes.md). Its other job, the
# container spike, still blocks.
REPORTED_ONLY = {
    "sandbox-wslc": ("wslc on Windows Server 2025",),
}
NOT_PASSED = ("failure", "cancelled", "skipped")
FAILED_CONCLUSIONS = ("failure", "timed_out", "cancelled")


def gh_json(path):
    out = subprocess.run(["gh", "api", path], check=True, capture_output=True, text=True).stdout
    return json.loads(out or "null")


def failed_jobs(repo, run_id, get=gh_json):
    """The names of the run's jobs that failed, timed out or were cancelled (the latest attempt of each)."""
    names, page = [], 1
    while True:
        data = get(f"repos/{repo}/actions/runs/{run_id}/jobs?filter=latest&per_page=100&page={page}") or {}
        jobs = data.get("jobs") or []
        names += [j["name"] for j in jobs if j.get("conclusion") in FAILED_CONCLUSIONS]
        if len(jobs) < 100:
            return names
        page += 1


def jobs_of_suite(key, job_names):
    """The jobs of a suite among the run's job names: a called workflow's job is named `<calling job> / <its own name>`."""
    prefix = f"{key} / "
    return [name[len(prefix):] for name in job_names if name.startswith(prefix)]


def split(needs, failed_job_names=None, not_passed=NOT_PASSED):
    """(blocking, reported) for the suites of `needs` whose result is in `not_passed`.

    blocking: [(key, result)]. reported: [(key, result, [job names])], the suites whose failed jobs are all reported-only ones. With
    `failed_job_names` None (the jobs could not be listed), every suite that did not pass blocks."""
    blocking, reported = [], []
    for key, value in needs.items():
        result = value.get("result")
        if result not in not_passed:
            continue
        allowed = REPORTED_ONLY.get(key)
        if allowed and result in ("failure", "cancelled") and failed_job_names is not None:
            jobs = jobs_of_suite(key, failed_job_names)
            if jobs and all(job in allowed for job in jobs):
                reported.append((key, result, jobs))
                continue
        blocking.append((key, result))
    return blocking, reported


def reported_lines(reported, name_of=lambda key: key):
    """Markdown lines for the run's summary naming the reported-only jobs that did not pass."""
    if not reported:
        return []
    lines = ["### Reported, not required", "", "These jobs did not pass; they do not block (scripts/ci_required.py, REPORTED_ONLY):", ""]
    for key, result, jobs in reported:
        lines += [f"- {name_of(key)} / {job}: {result}" for job in jobs]
    return lines + [""]


def write_summary(lines):
    summary = os.environ.get("GITHUB_STEP_SUMMARY")
    if summary and lines:
        with open(summary, "a", encoding="utf-8") as f:
            f.write("\n".join(lines) + "\n")


def command_check(args, get=gh_json, out=sys.stdout):
    needs = json.loads(args.needs)
    for key, value in needs.items():
        print(f"{key}: {value.get('result')}", file=out)
    not_passed = ("failure", "cancelled") if args.skipped_passes else NOT_PASSED
    candidates = [k for k, v in needs.items() if v.get("result") in not_passed and k in REPORTED_ONLY]
    job_names = None
    if candidates and args.run_id and args.repo:
        try:
            job_names = failed_jobs(args.repo, args.run_id, get)
        except (subprocess.CalledProcessError, ValueError, KeyError) as error:
            print(f"::warning::the run's jobs could not be listed, so every suite that did not pass blocks: {error}", file=out)
    blocking, reported = split(needs, job_names, not_passed)
    for key, result, jobs in reported:
        for job in jobs:
            print(f"::warning::{key} / {job}: {result} (reported, not required)", file=out)
    write_summary(reported_lines(reported))
    if blocking:
        print("::error::Failed or cancelled: " + ", ".join(key for key, _ in blocking), file=out)
        return 1
    return 0


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    commands = parser.add_subparsers(dest="command", required=True)
    check = commands.add_parser("check", help="the summary job of a pull request")
    check.add_argument("--needs", required=True, help="the job's `needs`, as JSON")
    check.add_argument("--run-id", default=os.environ.get("GITHUB_RUN_ID", ""))
    check.add_argument("--repo", default=os.environ.get("GITHUB_REPOSITORY", ""))
    check.add_argument("--skipped-passes", action="store_true", help="a skipped suite passes")
    args = parser.parse_args(argv)
    return command_check(args)


if __name__ == "__main__":
    sys.exit(main())
