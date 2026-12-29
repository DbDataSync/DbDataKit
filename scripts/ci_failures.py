#!/usr/bin/env python3
"""The failed CI jobs of the integrated code that no list names yet.

  python3 -I scripts/ci_failures.py --repo DbDataSync/DbDataKit [--hours 24 | --since 2026-12-24T03:00:00Z] [--ref origin/dev] [--root <checkout>]

It reads the finished runs of the workflow "Pull request" started by a push to `dev` (tier 4) and the finished runs of "Promotion" on `test`
(tier 5) created since the given time, with `gh api` (REST, paged with per_page=100&page=N), and prints one line for each failed job of a
failed run that neither docs/ci-failures.md nor docs/ci-flakes.md names:

  <run id>  <branch>  <commit>  <job>  <the job's URL>

It reads the failed runs of "Pull request" on the dependency pull requests too (branches `pins/` and `dependabot/`), which no worker owns. A row
whose First seen names such a branch covers its job on that branch alone; a row of `dev` or `test` and the flake list cover it there as well.

It reads the failed runs of the workflow "Pin updates" too, on any branch: it runs once a week on its own, so nobody watches it.

A job is named when:

- a row of docs/ci-failures.md has its name in the column Job and no fix yet: the row covers the job in every later run;
- a row has its name and its fix (a commit in the column Fix): the row covers the job only in runs of code without the fix, which the git
  history at --root tells, so a failure of the job in code with the fix is printed (the fix did not work, or the job fails for another reason);
- an entry of docs/ci-flakes.md has its name as the first name in backticks in the column Test (the whole job is what flakes); a job named
  later in the cell, beside the test that flaked in it, is not covered, because a flake entry never leaves its list;
- either file holds its job id (`job 155018748300`).

The jobs that only sum up the others ("Pull request passed", "Tier 3 report") are printed only when
no other job of their run failed. A run that never started its jobs (`startup_failure`) is printed as one line with the job `(the run)`.

The lists are read from the checkout at --root, or from the commit --ref names (`origin/dev` after a fetch, the lists as they are on `dev`).
It prints `nothing new` when every failed job is named, and exits 0 either way; 2 when GitHub or git cannot be read.

The session's scheduled task runs it twice a day (docs/ci-failures.md, "How a failure is found"). Standard library only.
Design: docs/ci-failures.md
"""
import argparse
import datetime
import os
import re
import subprocess
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import check_ci_failures  # noqa: E402  (the shape of docs/ci-failures.md)
import promotion  # noqa: E402  (gh api)
import status_measures  # noqa: E402  (paged GitHub reads)

FLAKES = "docs/ci-flakes.md"
UTC = datetime.timezone.utc
# (workflow file, branch, event or None for any): the runs of the integrated code, the push runs of Pull request on dev and every
# Promotion run on test.
SOURCES = (
    ("pull-request.yml", "dev", "push"),
    ("promotion.yml", "test", None),
)
# The workflow that looks for newer releases of the pinned downloads; its runs of every branch are read.
PIN_UPDATES = "pin-updates.yml"
FAILED_RUNS = {"failure", "timed_out", "startup_failure"}
# A job a timeout stops shows as cancelled; in a failed run that is a failure too. A run cancelled as a whole is not read.
FAILED_JOBS = {"failure", "timed_out", "cancelled"}
SUMMARY_JOBS = {"Pull request passed", "Tier 3 report"}
COMMIT = re.compile(r"\b[0-9a-f]{7,40}\b")
JOB_ID = re.compile(r"\bjob (\d{6,})\b")
TICKED = re.compile(r"`([^`]+)`")


def is_dependency(branch):
    return (branch or "").startswith(check_ci_failures.DEPENDENCY_BRANCHES)


def named_on_branches(failures_text):
    """{(dependency branch, job)} of the rows that list a failure of a dependency pull request."""
    return {(row["branch"], job) for row in check_ci_failures.rows(failures_text) if is_dependency(row["branch"]) for job in row["jobs"]}


def named(failures_text, flakes_text):
    """(job names, job ids, {job name: [fix commits]}) the two lists name. The third holds the jobs of the rows whose fix is named: such a row
    covers its job only in runs of code without the fix. A row of a dependency pull request's branch is left to named_on_branches."""
    names, fixed = set(), {}
    for row in check_ci_failures.rows(failures_text):
        if is_dependency(row["branch"]):
            continue
        for job in row["jobs"]:
            if row["fixed"]:
                fixed.setdefault(job, []).append(m.group(0) if (m := COMMIT.search(row["Fix"])) else "")
            else:
                names.add(job)
    # An entry of the flake list never leaves it, so it names a job only when the job is what flakes (the first name in backticks of its
    # Test cell): an entry of one test that names its job further on, for context, would otherwise hide every later failure of that job.
    for line in flakes_text.splitlines():
        if line.startswith("|") and not line.startswith("| ---"):
            ticked = TICKED.findall(line.strip().strip("|").split("|")[0])
            if ticked:
                names.add(ticked[0])
    ids = set(JOB_ID.findall(failures_text)) | set(JOB_ID.findall(flakes_text))
    return names, ids, fixed


def runs(api, since):
    """[(run, branch)] of the finished runs of SOURCES, of the dependency pull requests and of PIN_UPDATES created at or after `since`, newest
    first within each source."""
    out = []
    for workflow, branch, event in SOURCES:
        query = f"actions/workflows/{workflow}/runs?branch={branch}&status=completed" + (f"&event={event}" if event else "")
        items = api.pages(query, "workflow_runs", stop=lambda r: status_measures.parse_time(r["created_at"]) < since)
        out += [(r, branch) for r in items
                if r.get("head_branch") == branch and status_measures.parse_time(r["created_at"]) >= since and (not event or r.get("event") == event)]
    items = api.pages("actions/workflows/pull-request.yml/runs?status=completed&event=pull_request", "workflow_runs",
                      stop=lambda r: status_measures.parse_time(r["created_at"]) < since)
    out += [(r, r["head_branch"]) for r in items
            if is_dependency(r.get("head_branch")) and status_measures.parse_time(r["created_at"]) >= since]
    items = api.pages(f"actions/workflows/{PIN_UPDATES}/runs?status=completed", "workflow_runs",
                      stop=lambda r: status_measures.parse_time(r["created_at"]) < since)
    out += [(r, r["head_branch"]) for r in items if status_measures.parse_time(r["created_at"]) >= since]
    return out


def failed_jobs(api, run):
    """[(job name, job id, URL)] of the failed jobs of a failed run: the summing-up jobs only when nothing else failed."""
    if run.get("conclusion") == "startup_failure":
        return [("(the run)", "", run.get("html_url", ""))]
    jobs = api.pages(f"actions/runs/{run['id']}/jobs?filter=latest", "jobs")
    failed = [(j["name"], str(j["id"]), j.get("html_url", "")) for j in jobs if j.get("conclusion") in FAILED_JOBS]
    real = [f for f in failed if f[0] not in SUMMARY_JOBS]
    return real or failed


def unnamed(api, since, failures_text, flakes_text, contains=None):
    """[(run id, branch, commit, job, URL)] of the failed jobs the lists do not name, oldest run first. `contains(fix, commit)` says whether
    a commit holds a fix (None when not known); a row with its fix named covers its job only in a run whose commit is known not to hold the fix,
    so a failure of the job in code with the fix (the fix did not work, or the job fails for another reason) is printed."""
    names, ids, fixed = named(failures_text, flakes_text)
    on_branches = named_on_branches(failures_text)
    out = []
    for run, branch in runs(api, since):
        if run.get("conclusion") not in FAILED_RUNS:
            continue
        sha = run.get("head_sha", "")
        for job, job_id, url in failed_jobs(api, run):
            if job in names or job_id in ids or (branch, job) in on_branches:
                continue
            if contains and any(fix and contains(fix, sha) is False for fix in fixed.get(job, ())):
                continue
            out.append((run["id"], branch, run.get("head_sha", ""), job, url, run["created_at"]))
    out.sort(key=lambda x: (x[5], x[0]))
    return [x[:5] for x in out]


def main_moved(api, main_sha, pages=3):
    """When `main` moved to `main_sha`: the end of the newest green tier 5 run on `test` of that commit (the run whose last job fast-forwards
    `main`), or None when none of the newest `pages` pages of green runs tested it."""
    for page in range(1, pages + 1):
        data = api.get(f"actions/workflows/promotion.yml/runs?branch=test&status=success&per_page=100&page={page}") or {}
        items = data.get("workflow_runs") or []
        for run in items:
            if run.get("head_branch") == "test" and run.get("head_sha") == main_sha:
                return status_measures.parse_time(run["updated_at"])
        if len(items) < 100:
            return None
    return None


def git_contains(root):
    """contains(fix, commit) for `unnamed`, read from the git history of the checkout at `root`: None when either commit is not there."""
    def contains(fix, commit):
        done = subprocess.run(["git", "-C", root, "merge-base", "--is-ancestor", fix, commit], capture_output=True)
        return {0: True, 1: False}.get(done.returncode)
    return contains


def read_lists(root, ref):
    """(docs/ci-failures.md, docs/ci-flakes.md) of the checkout or of the commit `ref`."""
    texts = []
    for path in (check_ci_failures.DOC, FLAKES):
        if ref:
            texts.append(subprocess.run(["git", "-C", root, "show", f"{ref}:{path}"], check=True, capture_output=True, text=True).stdout)
        else:
            with open(os.path.join(root, *path.split("/")), encoding="utf-8") as f:
                texts.append(f.read())
    return texts


def lines(found):
    if not found:
        return ["nothing new"]
    return [f"{run}  {branch}  {sha[:10]}  {job}  {url}" for run, branch, sha, job, url in found]


def main(argv=None, get=None, now=None, contains=None):
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("--repo", default=os.environ.get("GITHUB_REPOSITORY", ""), required=not os.environ.get("GITHUB_REPOSITORY"),
                        help="owner/name")
    when = parser.add_mutually_exclusive_group()
    when.add_argument("--hours", type=float, default=24, help="read the runs created in the last N hours (default 24)")
    when.add_argument("--since", help="read the runs created at or after this time (YYYY-MM-DDTHH:MM:SSZ)")
    parser.add_argument("--ref", help="read the lists from this commit (such as origin/dev) instead of the files of the checkout")
    parser.add_argument("--root", default=os.path.abspath(os.path.join(os.path.dirname(os.path.abspath(__file__)), "..")))
    args = parser.parse_args(argv)
    now = now or datetime.datetime.now(UTC)
    since = promotion.parse_time(args.since) if args.since else now - datetime.timedelta(hours=args.hours)
    try:
        failures_text, flakes_text = read_lists(os.path.abspath(args.root), args.ref)
        found = unnamed(status_measures.GitHub(args.repo, get=get), since, failures_text, flakes_text, contains or git_contains(os.path.abspath(args.root)))
    except (subprocess.CalledProcessError, OSError, ValueError, KeyError) as error:
        detail = getattr(error, "stderr", "") or ""
        print(f"ci_failures: cannot read the runs or the lists: {error} {detail}".strip(), file=sys.stderr)
        return 2
    print(f"Failed jobs of `dev` (push runs of Pull request), `test` (tier 5), the dependency pull requests and Pin updates since "
          f"{since.strftime('%Y-%m-%dT%H:%M:%SZ')} that "
          f"{check_ci_failures.DOC} and {FLAKES} do not name:")
    for line in lines(found):
        print(line)
    return 0


if __name__ == "__main__":
    sys.exit(main())
