#!/usr/bin/env python3
"""The promotion run's report and the stable release's gate.

The workflow Promotion (.github/workflows/promotion.yml) runs tier 3, every suite with every leg, on a commit. Started on `next` and green, it
fast-forwards `main` to that commit. This script does the parts of it that read GitHub:

  report --needs JSON [--run-id ID] [--days 7] [--repo owner/name]
      Writes the run's summary: the suites that failed (from the `needs` of the report job) with their failed jobs, and every test retried in
      the last `--days` days, from the retry reports the CI jobs uploaded (artifacts `retry-report-*`, schema `retry-report/1` or `/2`). Exits 1 when a
      suite failed, was cancelled or did not run, so the fast-forward that follows does not happen.

  retried [--days 7] [--repo owner/name]
      Prints the table of the tests retried in the last `--days` days, as `report` writes it.

  require-green --sha COMMIT [--repo owner/name]
      The gate of a stable release: passes when a successful Promotion run started by hand or by the schedule's dispatch (event
      `workflow_dispatch`) tested the commit, or tested the nearest commit before it (first parents) and only planning, documentation or
      Markdown changed since (scripts/ci_paths.py, PRODUCT_IGNORE), with the commit's own Repository checks run green. Fails naming the run that
      is missing.

It needs `gh` (GH_TOKEN) and, for require-green, `git` with the history. Standard library only.
Design: docs/ci-lessons.md#the-promotion-run
"""
import argparse
import datetime
import io
import json
import os
import subprocess
import sys
import zipfile

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import ci_paths  # noqa: E402  (find_green, PRODUCT_IGNORE, the Repository checks lookup)

WORKFLOW_FILE = "promotion.yml"
WORKFLOW_NAME = "Promotion"
REPORT_PREFIX = "retry-report-"
# /2 adds `not_retried` (runs with too many failures to retry), which the list of retried tests does not use, so both read the same.
REPORT_SCHEMAS = ("retry-report/1", "retry-report/2")
REPORT_FILE = "retry-report.json"

# The jobs of promotion.yml that run a suite, with the name a person knows it by. A job missing here is shown by its key.
SUITES = {
    "checks": "Repository checks",
    "wip": "Planning work in progress",
    "shared": "Shared CI",
    "build": "DbDataBuild CI",
    "build-conformance": "DbDataBuild conformance (full)",
    "gateway": "DbDataGateway CI",
    "kit": "DbDataKit CI (the console)",
    "runner": "DbDataRunner CI",
    "store": "DbDataStore CI",
    "sync": "DbDataSync CI",
    "workspace": "DbDataWorkspace CI",
    "dist": "Distribution files",
    "dist-msi": "Distribution MSI",
    "sandbox-wslc": "Sandbox wslc check",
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


def retried_rows(repo, days, now=None, get=gh_json, download=gh_bytes):
    now = now or datetime.datetime.now(datetime.timezone.utc)
    since = now - datetime.timedelta(days=days)
    reports = []
    for artifact in report_artifacts(repo, since, get):
        report = read_report(download(f"repos/{repo}/actions/artifacts/{artifact['id']}/zip"))
        if report is not None:
            reports.append(report)
    return collect(reports), len(reports)


def _cell(text, limit=160):
    text = " ".join(str(text).split()).replace("|", "\\|")
    return text if len(text) <= limit else text[:limit] + "..."


def retried_markdown(rows, report_count, days):
    lines = [f"### Tests retried in the last {days} days", ""]
    if not rows:
        lines.append(f"No test was retried: no retry report in the last {days} days names one.")
        return lines
    lines += [f"{len(rows)} test(s), from {report_count} retry report(s). Flaky: passed on the retry. Failed: failed twice.", "",
              "| Test | Suite | Flaky | Failed | Where | Last | First failure |", "| --- | --- | --- | --- | --- | --- | --- |"]
    for r in rows:
        last = f"[{r['last'][:10]}]({r['last_run']})" if r["last_run"] else r["last"][:10]
        lines.append(f"| {_cell(r['test'])} | {_cell(r['suite'])} | {r['flaky']} | {r['failed']} | {_cell(', '.join(sorted(r['where'])))} | "
                     f"{last} | {_cell(r['first_failure'])} |")
    return lines


# ---- the run's summary ----

def failed_suites(needs):
    """[(job key, suite name, result)] for each suite job of the run that did not pass."""
    return [(key, SUITES.get(key, key), value.get("result")) for key, value in needs.items() if value.get("result") in NOT_GREEN]


def failed_jobs(repo, run_id, get=gh_json):
    """The names of the run's jobs that failed, timed out or were cancelled (the latest attempt of each)."""
    names, page = [], 1
    while True:
        data = get(f"repos/{repo}/actions/runs/{run_id}/jobs?filter=latest&per_page=100&page={page}") or {}
        jobs = data.get("jobs") or []
        names += [j["name"] for j in jobs if j.get("conclusion") in ("failure", "timed_out", "cancelled")]
        if len(jobs) < 100:
            return names
        page += 1


def command_report(args, get=gh_json, download=gh_bytes, now=None, out=sys.stdout):
    needs = json.loads(args.needs)
    failed = failed_suites(needs)
    lines = []
    if failed:
        lines += ["### Tier 3 is red", "", "`main` stays where it was. The suites that did not pass:", ""]
        lines += [f"- {name}: {result}" for _, name, result in failed]
        for _, name, result in failed:
            print(f"::error::{name}: {result}", file=out)
        if args.run_id:
            try:
                jobs = failed_jobs(args.repo, args.run_id, get)
            except (subprocess.CalledProcessError, ValueError) as error:
                print(f"::warning::the failed jobs could not be listed: {error}", file=out)
                jobs = []
            if jobs:
                lines += ["", "The jobs that failed:", ""] + [f"- {_cell(j, 200)}" for j in jobs]
    else:
        lines += ["### Tier 3 is green", "", f"Every suite passed ({len(needs)} suite jobs)."]
    lines.append("")
    try:
        rows, count = retried_rows(args.repo, args.days, now, get, download)
        lines += retried_markdown(rows, count, args.days)
    except (subprocess.CalledProcessError, ValueError, zipfile.BadZipFile, KeyError) as error:
        print(f"::warning::the retry reports could not be read: {error}", file=out)
        lines.append(f"The retry reports could not be read: {_cell(error, 300)}")
    text = "\n".join(lines) + "\n"
    print(text, file=out)
    summary = os.environ.get("GITHUB_STEP_SUMMARY")
    if summary:
        with open(summary, "a", encoding="utf-8") as f:
            f.write(text)
    return 1 if failed else 0


def command_retried(args, get=gh_json, download=gh_bytes, now=None, out=sys.stdout):
    rows, count = retried_rows(args.repo, args.days, now, get, download)
    print("\n".join(retried_markdown(rows, count, args.days)), file=out)
    return 0


# ---- the gate of a stable release ----

def promotion_green(repo, sha, get=gh_json):
    """True when a successful Promotion run tested `sha`. Only dispatched runs count: a scheduled run on `main` only starts the run on `next`."""
    data = get(f"repos/{repo}/actions/workflows/{WORKFLOW_FILE}/runs?head_sha={sha}&status=success&event=workflow_dispatch&per_page=1") or {}
    return int(data.get("total_count") or 0) > 0


def require_green(sha, repo, get=gh_json, checks_green=None, changed_between=None, parent=None, out=sys.stdout):
    def default_parent(c):
        try:
            return ci_paths._git("rev-parse", "--verify", "--quiet", f"{c}^1").strip() or None
        except subprocess.CalledProcessError:
            return None

    def default_changed(a, b):
        return [line for line in ci_paths._git("diff", "--name-only", a, b).splitlines() if line]

    checks_green = checks_green or (lambda c: ci_paths._green(repo, c, ci_paths.CHECKS_WORKFLOW))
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
        print(f"::error::{sha} changes only planning, documentation or Markdown since {found}, which has a successful '{WORKFLOW_NAME}' run, but "
              f"{sha} has no successful '{ci_paths.CHECKS_WORKFLOW}' run. Wait for it or dispatch it.", file=out)
        return 1
    print(f"{sha} changes only planning, documentation or Markdown since {found}, which has a successful '{WORKFLOW_NAME}' run (tier 3); "
          f"its '{ci_paths.CHECKS_WORKFLOW}' run is green.", file=out)
    return 0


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
    for p in (report, retried, gate):
        p.add_argument("--repo", default=os.environ.get("GITHUB_REPOSITORY", ""))
    args = parser.parse_args(argv)
    if not args.repo:
        parser.error("--repo (or GITHUB_REPOSITORY) is required")
    if args.command == "report":
        return command_report(args)
    if args.command == "retried":
        return command_retried(args)
    return require_green(args.sha, args.repo)


if __name__ == "__main__":
    sys.exit(main())
