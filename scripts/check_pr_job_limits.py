#!/usr/bin/env python3
"""Every job a pull request runs stops within PR_LIMIT (20) minutes (docs/ci-lessons.md, "How long a pull request's jobs may take").

A pull request runs the workflow Pull request (.github/workflows/pull-request.yml) and every workflow it calls, directly or through others. Each
job of those workflows that runs steps (not one that calls another workflow) must give `timeout-minutes` as either

  * a number up to PR_LIMIT, or
  * FULL_RUN_FORM: PR_LIMIT or less on a pull request without the label `ci:full`, and a longer limit everywhere else (the promotion run, a push,
    a run started by hand, a pull request labelled `ci:full`):

        timeout-minutes: ${{ github.event_name == 'pull_request' && !contains(github.event.pull_request.labels.*.name, 'ci:full') && 20 || 45 }}

A job with no `timeout-minutes` runs for GitHub's default of six hours, so it fails this check too.

Run from anywhere: python3 scripts/check_pr_job_limits.py [root]
Design: docs/ci-lessons.md#how-long-a-pull-requests-jobs-may-take
"""
import os
import re
import sys

PR_LIMIT = 20
ENTRY = "pull-request.yml"
FULL_RUN_FORM = re.compile(
    r"^\$\{\{\s*github\.event_name\s*==\s*'pull_request'\s*&&\s*!contains\(github\.event\.pull_request\.labels\.\*\.name,\s*'ci:full'\)\s*"
    r"&&\s*(\d+)\s*\|\|\s*(\d+)\s*\}\}$")
CALLS = re.compile(r"^\s*(?:-\s*)?uses:\s*\./\.github/workflows/([\w.-]+\.ya?ml)\s*(?:#.*)?$", re.M)


def split_jobs(text):
    """{job id: job text} of a workflow: the keys two spaces in under `jobs:`."""
    m = re.search(r"^jobs:\s*$", text, re.M)
    if not m:
        return {}
    jobs, name, buf = {}, None, []
    for line in text[m.end():].split("\n"):
        j = re.match(r"^  ([A-Za-z0-9_-]+):\s*$", line)
        if j:
            if name:
                jobs[name] = "\n".join(buf)
            name, buf = j.group(1), []
        elif re.match(r"^\S", line):
            break
        elif name:
            buf.append(line)
    if name:
        jobs[name] = "\n".join(buf)
    return jobs


def job_key(job_text, key):
    """The value of a key four spaces in (the job's own keys), without a trailing comment, or None."""
    m = re.search(rf"^    {re.escape(key)}:\s*(.*?)\s*$", job_text, re.M)
    if not m:
        return None
    value = m.group(1)
    if value.startswith("${{"):
        return value[:value.rfind("}}") + 2] if "}}" in value else value
    return re.sub(r"\s+#.*$", "", value)


def pr_limit(value):
    """The job's limit on a pull request in minutes, or None when the value is in neither allowed form."""
    if value is None:
        return None
    if re.fullmatch(r"\d+", value):
        return int(value)
    m = FULL_RUN_FORM.match(value)
    return int(m.group(1)) if m else None


def reached_workflows(workflows_dir):
    """The workflows a pull request runs: Pull request and every workflow it calls, directly or through others, in the order found."""
    order, todo = [], [ENTRY]
    while todo:
        name = todo.pop(0)
        if name in order:
            continue
        path = os.path.join(workflows_dir, name)
        if not os.path.exists(path):
            continue
        order.append(name)
        with open(path, encoding="utf-8") as f:
            todo += CALLS.findall(f.read())
    return order


def check(root):
    workflows_dir = os.path.join(root, ".github", "workflows")
    problems = []
    for name in reached_workflows(workflows_dir):
        with open(os.path.join(workflows_dir, name), encoding="utf-8") as f:
            jobs = split_jobs(f.read())
        for job, text in jobs.items():
            if job_key(text, "uses") is not None:
                continue
            value = job_key(text, "timeout-minutes")
            limit = pr_limit(value)
            where = f".github/workflows/{name}: job {job}"
            if value is None:
                problems.append(f"{where} has no timeout-minutes; a pull request's job stops within {PR_LIMIT} minutes")
            elif limit is None:
                problems.append(f"{where}: timeout-minutes is `{value}`; give a number up to {PR_LIMIT}, or the form "
                                f"`${{{{ github.event_name == 'pull_request' && !contains(github.event.pull_request.labels.*.name, 'ci:full') "
                                f"&& {PR_LIMIT} || <full run limit> }}}}`")
            elif limit > PR_LIMIT:
                problems.append(f"{where}: a pull request gives it {limit} minutes; the limit is {PR_LIMIT}. Split the job, or move slow tests "
                                "to the full run (docs/ci-lessons.md, \"How long a pull request's jobs may take\")")
    return problems


def main(argv):
    root = os.path.abspath(argv[1]) if len(argv) > 1 else os.path.abspath(os.path.join(os.path.dirname(__file__), ".."))
    problems = check(root)
    for problem in problems:
        print(problem)
    if problems:
        print(f"{len(problems)} problem(s)")
        return 1
    print(f"every job a pull request runs stops within {PR_LIMIT} minutes")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
