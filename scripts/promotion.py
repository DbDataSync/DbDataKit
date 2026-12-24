#!/usr/bin/env python3
"""The promotion run's report, its moves of `test` and `main`, and the stable release's gate.

The workflow Promotion (.github/workflows/promotion.yml) moves `test` to the newest commit of `dev` whose CI is green, runs tier 3, every suite
with every leg, on `test`, and when it is green fast-forwards `main` to the tested commit. This script does the parts of it in Python:

  report --needs JSON [--run-id ID] [--days 7] [--repo owner/name] [--flakes docs/ci-flakes.md]
      Writes the run's summary: the suites that failed (from the `needs` of the report job) with their failed jobs, and every test retried in
      the last `--days` days, from the retry reports the CI jobs uploaded (artifacts `retry-report-*`, schema `retry-report/1` or `/2`), each
      marked whether the flake list (docs/ci-flakes.md) names it, and the entries of the flake list whose fix has not merged. Exits 1 when a
      suite failed, was cancelled or did not run, so the fast-forward that follows does not happen; a suite whose only failed jobs are ones
      scripts/ci_required.py reports without requiring is named as a warning and does not stop it.

  retried [--days 7] [--repo owner/name] [--flakes docs/ci-flakes.md]
      Prints the table of the tests retried in the last `--days` days, as `report` writes it.

  require-green --sha COMMIT [--repo owner/name]
      The gate of a stable release: passes when a successful Promotion run started by hand or by the schedule's dispatch (event
      `workflow_dispatch`) tested the commit, or tested the nearest commit before it (first parents) and only planning, documentation or
      Markdown changed since (scripts/ci_paths.py, PRODUCT_IGNORE), with the commit's own Repository checks run green. Fails naming the run that
      is missing.

  pick [--dev-ref origin/dev] [--test-ref origin/test] [--result FILE] [--repo owner/name]
      The commit `test` takes: walking the first parents of `dev` from its head, the newest commit that `test` lacks, that `test` can take by a
      fast-forward, and whose push to `dev` has a finished run of the workflow Pull request whose job "Pull request passed" passed (it ran the
      suites the push affects; a job that scripts/ci_required.py reports without requiring does not count). Writes the commit, or `-` when there
      is none, to FILE.

  push-base --before COMMIT [--branch dev] [--run-id ID] [--repo owner/name]
      Prints the commit a push run on `dev` compares with: the head of the newest earlier push run of the workflow Pull request that was not
      cancelled, when it is an ancestor of COMMIT (the commit before the push), else COMMIT. Push runs of `dev` share one concurrency group, so
      a run that waits is cancelled when a newer push arrives; the next run then tests the cancelled push's changes too.

  promote --sha COMMIT --target-ref origin/main [--target main] [--result FILE]
      How a branch (`test` or `main`) takes a commit: `current` when it holds it already, `fast-forward` when it is an ancestor of it, and
      `refuse` when the branch has commits the commit lacks (nothing but this run writes `test` and `main`, so such a commit came some other way;
      the refusal names it). Writes `<action> <commit>` to FILE; it never pushes: the workflow does, so scripts/check_branches.py sees every push
      to `test` and `main` there.

It needs `gh` (GH_TOKEN) and, for require-green, pick and promote, `git` with the history. Standard library only.
Design: docs/ci-lessons.md#the-promotion-run
"""
import argparse
import concurrent.futures
import datetime
import io
import json
import os
import re
import subprocess
import sys
import zipfile

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import ci_paths  # noqa: E402  (find_green, PRODUCT_IGNORE, the Repository checks lookup)
import ci_required  # noqa: E402  (the jobs whose failure is reported, not required)

WORKFLOW_FILE = "promotion.yml"
WORKFLOW_NAME = "Promotion"
REPORT_PREFIX = "retry-report-"
# /2 adds `not_retried` (runs with too many failures to retry), which the list of retried tests does not use, so both read the same.
REPORT_SCHEMAS = ("retry-report/1", "retry-report/2")
REPORT_FILE = "retry-report.json"
FLAKES_FILE = os.path.join(os.path.dirname(os.path.dirname(os.path.abspath(__file__))), "docs", "ci-flakes.md")

# The jobs of promotion.yml that run a suite, with the name a person knows it by. A job missing here is shown by its key.
SUITES = {
    "checks": "Repository checks",
    "wip": "Planning work in progress",
    "shared": "Shared CI",
    "build": "DbDataBuild CI",
    "build-conformance": "DbDataBuild conformance (full)",
    "gateway": "DbDataGateway CI",
    "console": "DbDataKit CI (the console)",
    "runner": "DbDataRunner CI",
    "store": "DbDataStore CI",
    "sync": "DbDataSync CI",
    "workspace": "DbDataWorkspace CI",
    "odbcproxy": "DbDataOdbcProxy CI",
    "dist": "Distribution files",
}
NOT_GREEN = ("failure", "cancelled", "skipped")


# ---- GitHub ----

def gh_json(path):
    out = subprocess.run(["gh", "api", path], check=True, capture_output=True, text=True).stdout
    return json.loads(out or "null")


def gh_bytes(path):
    return subprocess.run(["gh", "api", path], check=True, capture_output=True).stdout


def parse_time(text):
    return datetime.datetime.strptime(text, "%Y-%m-%dT%H:%M:%SZ").replace(tzinfo=datetime.timezone.utc)


# ---- the tests retried in the last days ----

def report_artifacts(repo, since, get=gh_json):
    """The artifacts named retry-report-* created at or after `since`, newest first. The API lists every artifact of the repository newest first
    and filters by exact name only, so this pages until a page holds nothing as new as `since`."""
    found, page = [], 1
    while True:
        data = get(f"repos/{repo}/actions/artifacts?per_page=100&page={page}") or {}
        artifacts = data.get("artifacts") or []
        if not artifacts:
            return found
        recent = [a for a in artifacts if parse_time(a["created_at"]) >= since]
        found += [a for a in recent if a["name"].startswith(REPORT_PREFIX) and not a.get("expired")]
        if not recent:
            return found
        page += 1


def read_report(archive):
    """The retry report inside an artifact's zip, or None when it holds none or one of a schema this script does not know."""
    with zipfile.ZipFile(io.BytesIO(archive)) as z:
        if REPORT_FILE not in z.namelist():
            return None
        report = json.loads(z.read(REPORT_FILE).decode("utf-8"))
    return report if report.get("schema") in REPORT_SCHEMAS else None


def collect(reports):
    """One row per test retried in the reports: how often it was flaky and how often it failed twice, where, and the newest failure."""
    rows = {}
    for report in reports:
        where = f"{report.get('workflow', '?')} / {report.get('job', '?')}"
        for test in report.get("tests") or []:
            key = (test.get("suite", ""), test.get("test", ""))
            row = rows.setdefault(key, {"suite": key[0], "test": key[1], "runner": test.get("runner", ""), "flaky": 0, "failed": 0,
                                        "where": set(), "last": "", "last_run": "", "first_failure": ""})
            row["flaky" if test.get("result") == "flaky" else "failed"] += 1
            row["where"].add(where)
            date = report.get("date", "")
            if date >= row["last"]:
                row["last"], row["last_run"] = date, report.get("run_url", "")
                row["first_failure"] = test.get("first_failure", "")
    return sorted(rows.values(), key=lambda r: (-(r["flaky"] + r["failed"]), r["suite"], r["test"]))


# How many retry reports are downloaded at once: a week holds a few hundred, and one at a time took most of a minute.
REPORT_DOWNLOADS = 8


def retried_rows(repo, days, now=None, get=gh_json, download=gh_bytes):
    now = now or datetime.datetime.now(datetime.timezone.utc)
    since = now - datetime.timedelta(days=days)
    artifacts = report_artifacts(repo, since, get)
    # Shut down without waiting for downloads not started, so an error or a stopped run leaves at once.
    pool = concurrent.futures.ThreadPoolExecutor(max_workers=REPORT_DOWNLOADS)
    try:
        archives = list(pool.map(lambda a: download(f"repos/{repo}/actions/artifacts/{a['id']}/zip"), artifacts))
    finally:
        pool.shutdown(wait=False, cancel_futures=True)
    reports = [r for r in map(read_report, archives) if r is not None]
    return collect(reports), len(reports)


def _cell(text, limit=160):
    text = " ".join(str(text).split()).replace("|", "\\|")
    return text if len(text) <= limit else text[:limit] + "..."


def retried_markdown(rows, report_count, days, flakes_text=None):
    """The table of the retried tests; with the text of the flake list, a column that says whether the list names each one."""
    lines = [f"### Tests retried in the last {days} days", ""]
    if not rows:
        lines.append(f"No test was retried: no retry report in the last {days} days names one.")
        return lines
    listed = flakes_text is not None
    lines += [f"{len(rows)} test(s), from {report_count} retry report(s). Flaky: passed on the retry. Failed: failed twice."
              + (" A test the flake list does not name gets an entry in docs/ci-flakes.md." if listed else ""), "",
              "| Test | Suite | Flaky | Failed | Where | Last | First failure |" + (" On the flake list |" if listed else ""),
              "| --- | --- | --- | --- | --- | --- | --- |" + (" --- |" if listed else "")]
    for r in rows:
        last = f"[{r['last'][:10]}]({r['last_run']})" if r["last_run"] else r["last"][:10]
        line = (f"| {_cell(r['test'])} | {_cell(r['suite'])} | {r['flaky']} | {r['failed']} | {_cell(', '.join(sorted(r['where'])))} | "
                f"{last} | {_cell(r['first_failure'])} |")
        if listed:
            line += " yes |" if on_flake_list(r["test"], flakes_text) else " **no** |"
        lines.append(line)
    return lines


# ---- the flake list ----

def method_name(test):
    """The method of a test's name, without its class, namespace or arguments: `A.B.Does_it(engine: "x")` gives `Does_it`."""
    return test.split("(", 1)[0].rstrip().rsplit(".", 1)[-1]


# a name the list shortens ends in three dots or an ellipsis: `A_plan_run_with_parallel_3...`
SHORTENED = re.compile(r"([A-Za-z_][A-Za-z0-9_]{11,})(?:\.\.\.|\u2026)")


def on_flake_list(test, flakes_text):
    """Whether the flake list names the test: its method name is in the list's text, or begins with a name the list shortens."""
    name = method_name(test)
    if not name:
        return False
    return name in flakes_text or any(name.startswith(prefix) for prefix in SHORTENED.findall(flakes_text))


def flake_entries(flakes_text):
    """[(test, first seen, fix)] of the flake list's table: every row after its header."""
    entries = []
    for line in flakes_text.splitlines():
        if not line.startswith("| ") or line.startswith("| Test |") or line.startswith("| ---"):
            continue
        cells = [c.strip() for c in line.strip().strip("|").split(" | ")]
        if len(cells) >= 4:
            entries.append((cells[0], cells[-2], cells[-1]))
    return entries


def flakes_markdown(flakes_text):
    """The entries of the flake list whose fix has not merged, newest first, under a line that counts the list."""
    entries = flake_entries(flakes_text)
    open_ = [e for e in entries if not e[2].lower().startswith("fix merged")]
    lines = ["### The flake list", "", f"docs/ci-flakes.md lists {len(entries)} flaky test(s); {len(open_)} without a merged fix"
             + (":" if open_ else "."), ""]
    if open_:
        lines += ["| Test | First seen | Fix |", "| --- | --- | --- |"]
        for test, seen, fix in sorted(open_, key=lambda e: e[1], reverse=True):
            lines.append(f"| {_cell(test, 200)} | {seen} | {_cell(fix, 200)} |")
    return lines


def read_flakes(path=FLAKES_FILE):
    """The flake list's text, or None when the checkout has none."""
    try:
        with open(path, encoding="utf-8") as f:
            return f.read()
    except OSError:
        return None


# ---- the run's summary ----

def failed_suites(needs):
    """[(job key, suite name, result)] for each suite job of the run that did not pass."""
    return [(key, SUITES.get(key, key), value.get("result")) for key, value in needs.items() if value.get("result") in NOT_GREEN]


def failed_jobs(repo, run_id, get=gh_json):
    """The names of the run's jobs that failed, timed out or were cancelled (the latest attempt of each)."""
    return ci_required.failed_jobs(repo, run_id, get)


def command_report(args, get=gh_json, download=gh_bytes, now=None, out=sys.stdout):
    needs = json.loads(args.needs)
    lines = []
    jobs = None
    if failed_suites(needs) and args.run_id:
        try:
            jobs = failed_jobs(args.repo, args.run_id, get)
        except (subprocess.CalledProcessError, ValueError, KeyError) as error:
            print(f"::warning::the failed jobs could not be listed: {error}", file=out)
    blocking, reported = ci_required.split(needs, jobs, NOT_GREEN)
    failed = [(key, SUITES.get(key, key), result) for key, result in blocking]
    if failed:
        lines += ["### Tier 3 is red", "", "`main` stays where it was. The suites that did not pass:", ""]
        lines += [f"- {name}: {result}" for _, name, result in failed]
        for _, name, result in failed:
            print(f"::error::{name}: {result}", file=out)
        if jobs:
            lines += ["", "The jobs that failed:", ""] + [f"- {_cell(j, 200)}" for j in jobs]
    else:
        passed = len(needs) - len(reported)
        lines += ["### Tier 3 is green", "", f"Every required suite passed ({passed} of {len(needs)} suite jobs)."]
    for key, result, names in reported:
        for job in names:
            print(f"::warning::{SUITES.get(key, key)} / {job}: {result} (reported, not required)", file=out)
    if reported:
        lines += [""] + ci_required.reported_lines(reported, lambda key: SUITES.get(key, key))[:-1]
    lines.append("")
    flakes = read_flakes(getattr(args, "flakes", None) or FLAKES_FILE)
    try:
        rows, count = retried_rows(args.repo, args.days, now, get, download)
        lines += retried_markdown(rows, count, args.days, flakes)
    except (subprocess.CalledProcessError, ValueError, zipfile.BadZipFile, KeyError) as error:
        print(f"::warning::the retry reports could not be read: {error}", file=out)
        lines.append(f"The retry reports could not be read: {_cell(error, 300)}")
    lines.append("")
    lines += flakes_markdown(flakes) if flakes is not None else ["### The flake list", "", "docs/ci-flakes.md is not in the checkout."]
    text = "\n".join(lines) + "\n"
    print(text, file=out)
    summary = os.environ.get("GITHUB_STEP_SUMMARY")
    if summary:
        with open(summary, "a", encoding="utf-8") as f:
            f.write(text)
    return 1 if failed else 0


def command_retried(args, get=gh_json, download=gh_bytes, now=None, out=sys.stdout):
    rows, count = retried_rows(args.repo, args.days, now, get, download)
    print("\n".join(retried_markdown(rows, count, args.days, read_flakes(getattr(args, "flakes", None) or FLAKES_FILE))), file=out)
    return 0


# ---- the gate of a stable release ----

# The branch whose Promotion runs only move `test` and start the run there; they test nothing.
START_BRANCH = "dev"


def promotion_green(repo, sha, get=gh_json):
    """True when a successful Promotion run tested `sha`. Only dispatched runs count, and not those on `dev`: a scheduled run, or one started on
    `dev`, only moves `test` and starts the run on `test`."""
    data = get(f"repos/{repo}/actions/workflows/{WORKFLOW_FILE}/runs?head_sha={sha}&status=success&event=workflow_dispatch&per_page=100") or {}
    return any(run.get("head_branch") != START_BRANCH for run in data.get("workflow_runs") or [])


def require_green(sha, repo, get=gh_json, checks_green=None, changed_between=None, parent=None, out=sys.stdout):
    def default_parent(c):
        try:
            return ci_paths._git("rev-parse", "--verify", "--quiet", f"{c}^1").strip() or None
        except subprocess.CalledProcessError:
            return None

    def default_changed(a, b):
        return [line for line in ci_paths._git("diff", "--name-only", a, b).splitlines() if line]

    checks_green = checks_green or (lambda c: ci_paths.checks_green(repo, c))
    found, reason = ci_paths.find_green(sha, ci_paths.PRODUCT_IGNORE, lambda c: promotion_green(repo, c, get),
                                        changed_between or default_changed, parent or default_parent)
    start = f"gh workflow run {WORKFLOW_FILE} --ref main"
    if found is None:
        print(f"::error::A stable release needs a green tier 3 run, and no successful '{WORKFLOW_NAME}' run ({WORKFLOW_FILE}) covers {sha}: "
              f"{reason}. Start one on the commit ({start} tests the newest commit of main), or release a commit that has one.", file=out)
        return 1
    if found == sha:
        print(f"{sha} has a successful '{WORKFLOW_NAME}' run (tier 3).", file=out)
        return 0
    if not checks_green(sha):
        print(f"::error::{sha} changes only planning, documentation, Markdown or the checks' data since {found}, which has a successful "
              f"'{WORKFLOW_NAME}' run, but {sha} has no successful '{ci_paths.CHECKS_WORKFLOW}' run. Wait for it or dispatch it.", file=out)
        return 1
    print(f"{sha} changes only planning, documentation, Markdown or the checks' data since {found}, which has a successful '{WORKFLOW_NAME}' run (tier 3); "
          f"its '{ci_paths.CHECKS_WORKFLOW}' run is green.", file=out)
    return 0


# ---- dev's newest green commit, which `test` takes ----

# The workflows a push to `dev` starts that test the code, by file, with the key of the suite job promotion.yml calls them by (SUITES).
# The commit `test` takes is the newest commit of `dev` whose runs of these are all finished and green. The Status page and the branch
# cleanups also run on a push to `dev`, and are left out: they test nothing.
PUSH_WORKFLOW = "pull-request.yml"
PUSH_PASSED_JOB = "Pull request passed"
PICK_LIMIT = 100   # first-parent commits of dev looked at, newest first


def push_runs_green(repo, sha, branch="dev", get=gh_json):
    """(green, reason) of the CI a push to `branch` started for `sha`: the newest run of the workflow Pull request (PUSH_WORKFLOW) for the push,
    green when its summary job (PUSH_PASSED_JOB) passed. That job ignores the suites the push did not affect and the jobs scripts/ci_required.py
    only reports, so a push of documentation alone is green on its repository checks."""
    data = get(f"repos/{repo}/actions/workflows/{PUSH_WORKFLOW}/runs?head_sha={sha}&event=push&per_page=100") or {}
    runs = [r for r in data.get("workflow_runs") or [] if r.get("head_branch") == branch]
    if not runs:
        return False, "no Pull request run of its push"
    run = max(runs, key=lambda r: r.get("created_at", ""))
    if run.get("status") != "completed":
        return False, "its Pull request run is not finished"
    if run.get("conclusion") == "cancelled":
        return False, "its Pull request run was cancelled (a newer push to dev replaced it while it waited, or a person cancelled it)"
    jobs = (get(f"repos/{repo}/actions/runs/{run['id']}/jobs?per_page=100") or {}).get("jobs") or []
    done = [j for j in jobs if j.get("name") == PUSH_PASSED_JOB]
    if not done:
        return False, f"its Pull request run has no job '{PUSH_PASSED_JOB}'"
    if done[0].get("conclusion") != "success":
        return False, f"its job '{PUSH_PASSED_JOB}' ended in {done[0].get('conclusion')}"
    return True, "its Pull request run passed"


# Push runs of dev looked at for the commit the last tested run ended on, newest first.
PUSH_BASE_LIMIT = 100


def push_base(repo, branch, run_id, before, is_ancestor, get=gh_json):
    """(commit, reason): the commit a push run on `branch` compares with. Push runs of dev share one concurrency group, so GitHub cancels a run
    that waits when a newer push arrives, and that push's changes would go untested if the next run read only its own push (`before`). The base
    is the head of the newest other push run that was not cancelled (it ran, red or green, or runs now) and is an ancestor of `before`; when none
    is found, `before`."""
    data = get(f"repos/{repo}/actions/workflows/{PUSH_WORKFLOW}/runs?branch={branch}&event=push&per_page={PUSH_BASE_LIMIT}") or {}
    runs = sorted((r for r in data.get("workflow_runs") or [] if r.get("head_branch") == branch and str(r.get("id")) != str(run_id)),
                  key=lambda r: r.get("created_at", ""), reverse=True)
    skipped = 0
    for run in runs:
        if run.get("conclusion") in ("cancelled", "skipped"):
            skipped += 1
            continue
        sha = run.get("head_sha", "")
        if sha and is_ancestor(sha, before):
            if sha == before:
                return before, "the push before this one was tested"
            return sha, (f"{skipped} push run(s) before this one were cancelled, so this run also tests their changes, since {sha[:12]}, "
                         "the newest push it found whose run was not cancelled")
        if sha:
            skipped += 1
    return before, "no earlier push run that was not cancelled was found; comparing with the commit before the push"


def command_push_base(args, get=gh_json, out=sys.stdout):
    """Prints the commit a push run compares with (the last line of the output); never fails: on an error it prints --before."""
    try:
        commit, reason = push_base(args.repo, args.branch, args.run_id, args.before, _is_ancestor, get)
    except (subprocess.CalledProcessError, RuntimeError, ValueError) as error:
        commit, reason = args.before, f"the earlier push runs could not be read ({error}); comparing with the commit before the push"
    print(f"::notice::{reason}", file=sys.stderr)
    print(commit, file=out)
    return 0


def pick_commit(dev_ref, test_ref, is_green, limit=PICK_LIMIT):
    """(commit, log lines): the newest commit of `dev` (first parents) that `test` lacks, that is a descendant of `test` (so `test` takes it by a
    fast-forward) and whose CI is green (`is_green(sha)` gives (green, reason)); commit None when there is none."""
    test = _git("rev-parse", "--verify", f"{test_ref}^{{commit}}").stdout.strip()
    head = _git("rev-parse", "--verify", f"{dev_ref}^{{commit}}").stdout.strip()
    if test == head or _is_ancestor(head, test):
        return None, [f"test ({test[:12]}) already holds the head of dev ({head[:12]}); nothing new to test."]
    if not _is_ancestor(test, head):
        return None, [f"test ({test[:12]}) has commits that dev ({head[:12]}) lacks, so it cannot be fast-forwarded. test takes only commits of "
                      "dev: find what was pushed to test and bring it into dev by a pull request."]
    lines = []
    for commit in _git("rev-list", "--first-parent", f"--max-count={limit}", f"{test}..{head}").stdout.split():
        if not _is_ancestor(test, commit):
            break
        green, reason = is_green(commit)
        subject = _git("log", "-1", "--format=%s", commit).stdout.strip()
        lines.append(f"  {commit[:12]} {subject}: {reason}")
        if green:
            return commit, [f"test ({test[:12]}) takes {commit[:12]}, the newest commit of dev whose CI is green.", *lines]
    return None, [f"No commit of dev since test ({test[:12]}) has green CI yet; test stays where it is.", *lines]


def command_pick(args, get=gh_json, out=sys.stdout):
    """Prints the choice and writes the commit (or `-`) to --result. Exit 0 either way: no green commit is not a failure."""
    try:
        commit, lines = pick_commit(args.dev_ref, args.test_ref, lambda c: push_runs_green(args.repo, c, args.branch, get))
    except RuntimeError as error:
        commit, lines = None, [f"Could not choose dev's newest green commit: {error}"]
    for line in lines:
        print(line, file=out)
    if args.result:
        with open(args.result, "w", encoding="utf-8") as f:
            f.write(f"{commit or '-'}\n")
    summary = os.environ.get("GITHUB_STEP_SUMMARY")
    if summary:
        with open(summary, "a", encoding="utf-8") as f:
            f.write("### The commit test takes\n\n```\n" + "\n".join(lines) + "\n```\n\n")
    return 0


# ---- how a branch takes the tested commit ----

def _git(*args, check=True):
    result = subprocess.run(["git", *args], capture_output=True, text=True)
    if check and result.returncode != 0:
        raise RuntimeError(f"git {' '.join(args)} failed with exit code {result.returncode}: {result.stderr.strip()}")
    return result


def _is_ancestor(commit, of):
    return _git("merge-base", "--is-ancestor", commit, of, check=False).returncode == 0


def plan_promotion(sha, target_ref, target="main"):
    """How `target` (at `target_ref`) takes the commit `sha`: (action, commit to push, log lines).

    The actions:
      current       the target already contains the commit; nothing to push.
      fast-forward  the target is an ancestor of the commit; push the commit.
      refuse        the target has commits that the commit lacks. `test` and `main` move only by this run, by fast-forward, so such a commit was
                    pushed to the target some other way; push nothing, and name the commits.
    """
    current = _git("rev-parse", "--verify", f"{target_ref}^{{commit}}").stdout.strip()
    sha = _git("rev-parse", "--verify", f"{sha}^{{commit}}").stdout.strip()
    if current == sha or _is_ancestor(sha, current):
        return "current", current, [f"{target} ({current[:12]}) already contains the commit {sha[:12]}; nothing to push."]
    if _is_ancestor(current, sha):
        count = _git("rev-list", "--count", f"{current}..{sha}").stdout.strip()
        return "fast-forward", sha, [f"Fast-forward: {target} moves from {current[:12]} to {sha[:12]} ({count} commits)."]
    lacking = [line for line in _git("log", "--format=%H %s", f"{sha}..{current}").stdout.splitlines() if line]
    return "refuse", None, [
        f"{target} ({current[:12]}) has {len(lacking)} commit(s) that {sha[:12]} lacks, so it cannot be fast-forwarded. {target} moves only by "
        f"the promotion run; bring these commits into dev by a pull request; once dev holds them, the next promotion run moves {target} past them.",
        *(f"  {line[:12]} {line[41:]}" for line in lacking)]


def command_promote(args, out=sys.stdout):
    """Prints the plan, writes `<action> <commit>` to --result for the workflow's push, and adds the plan to the job summary. Exit 1 on refuse."""
    try:
        action, commit, lines = plan_promotion(args.sha, args.target_ref, args.target)
    except RuntimeError as error:
        action, commit, lines = "refuse", None, [f"Could not decide how {args.target} takes {args.sha}: {error}"]
    for line in lines:
        print(line, file=out)
    if action == "refuse" and os.environ.get("GITHUB_ACTIONS") == "true":
        print(f"::error::{lines[0]}", file=out)
    if args.result:
        with open(args.result, "w", encoding="utf-8") as f:
            f.write(f"{action} {commit or '-'}\n")
    summary = os.environ.get("GITHUB_STEP_SUMMARY")
    if summary:
        with open(summary, "a", encoding="utf-8") as f:
            f.write(f"### How {args.target} takes the commit: {action}\n\n```\n" + "\n".join(lines) + "\n```\n\n")
    return 1 if action == "refuse" else 0


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    sub = parser.add_subparsers(dest="command", required=True)
    report = sub.add_parser("report", help="the summary of a promotion run; exits 1 when a suite did not pass")
    report.add_argument("--needs", required=True, help="the report job's `needs`, as JSON")
    report.add_argument("--run-id", default=os.environ.get("GITHUB_RUN_ID", ""))
    retried = sub.add_parser("retried", help="the tests retried in the last days")
    gate = sub.add_parser("require-green", help="fail unless a green tier 3 run covers the commit")
    gate.add_argument("--sha", required=True)
    for p in (report, retried):
        p.add_argument("--days", type=int, default=7)
        p.add_argument("--flakes", default=FLAKES_FILE, help="the flake list (docs/ci-flakes.md of the checkout)")
    for p in (report, retried, gate):
        p.add_argument("--repo", default=os.environ.get("GITHUB_REPOSITORY", ""))
    promote = sub.add_parser("promote", help="decide how the target takes the tested commit; makes the merge commit when one is needed")
    promote.add_argument("--sha", required=True, help="the tested commit")
    promote.add_argument("--target-ref", required=True, help="the fetched target, such as origin/main")
    promote.add_argument("--target", default="main", help="the target's name, for the messages")
    promote.add_argument("--result", default="", help="a file to write `<action> <commit>` to")
    pick = sub.add_parser("pick", help="the newest commit of dev whose CI is green and that test can take by a fast-forward")
    pick.add_argument("--dev-ref", default="origin/dev", help="the fetched dev")
    pick.add_argument("--test-ref", default="origin/test", help="the fetched test")
    pick.add_argument("--branch", default="dev", help="the branch whose push runs count")
    pick.add_argument("--result", default="", help="a file to write the commit (or `-`) to")
    pick.add_argument("--repo", default=os.environ.get("GITHUB_REPOSITORY", ""))
    base = sub.add_parser("push-base", help="the commit a push run on dev compares with: the head of the newest earlier push run not cancelled")
    base.add_argument("--before", required=True, help="the commit before the push (github.event.before)")
    base.add_argument("--branch", default="dev", help="the branch whose push runs count")
    base.add_argument("--run-id", default=os.environ.get("GITHUB_RUN_ID", ""), help="this run, which is left out")
    base.add_argument("--repo", default=os.environ.get("GITHUB_REPOSITORY", ""))
    args = parser.parse_args(argv)
    if args.command == "promote":
        return command_promote(args)
    if not args.repo:
        parser.error("--repo (or GITHUB_REPOSITORY) is required")
    if args.command == "report":
        return command_report(args)
    if args.command == "retried":
        return command_retried(args)
    if args.command == "pick":
        return command_pick(args)
    if args.command == "push-base":
        return command_push_base(args)
    return require_green(args.sha, args.repo)


if __name__ == "__main__":
    sys.exit(main())
