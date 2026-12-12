#!/usr/bin/env python3
"""The promotion run's report and the stable release's gate.

The workflow Promotion (.github/workflows/promotion.yml) runs tier 3, every suite with every leg, on a commit. Started on `next` and green, it
moves `main` to that commit. This script does the parts of it in Python:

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

  promote --sha COMMIT --target-ref origin/main [--target main] [--result FILE]
      How `main` takes the tested commit: a fast-forward when it can; a merge of the tested commit and `main` when every commit `main` has that
      the tested commit lacks changes only planning, documentation, Markdown or the checks' data (PRODUCT_IGNORE), so planning pushed during
      the run does not block it; otherwise a refusal that names the commits that change code. It makes the merge commit in the checkout and writes
      `<action> <commit>` to FILE; it never pushes: the workflow does, so scripts/check_branches.py still sees every push to `main` there.

It needs `gh` (GH_TOKEN) and, for require-green and promote, `git` with the history. Standard library only.
Design: docs/ci-lessons.md#the-promotion-run
"""
import argparse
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
    "dist": "Distribution files",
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
        print(f"::error::{sha} changes only planning, documentation, Markdown or the checks' data since {found}, which has a successful "
              f"'{WORKFLOW_NAME}' run, but {sha} has no successful '{ci_paths.CHECKS_WORKFLOW}' run. Wait for it or dispatch it.", file=out)
        return 1
    print(f"{sha} changes only planning, documentation, Markdown or the checks' data since {found}, which has a successful '{WORKFLOW_NAME}' run (tier 3); "
          f"its '{ci_paths.CHECKS_WORKFLOW}' run is green.", file=out)
    return 0


# ---- how the target takes the tested commit ----

def _git(*args, check=True):
    result = subprocess.run(["git", *args], capture_output=True, text=True)
    if check and result.returncode != 0:
        raise RuntimeError(f"git {' '.join(args)} failed with exit code {result.returncode}: {result.stderr.strip()}")
    return result


def _is_ancestor(commit, of):
    return _git("merge-base", "--is-ancestor", commit, of, check=False).returncode == 0


def _code(files, ignore):
    """The files that are not planning, documentation or Markdown."""
    return [f for f in files if not ci_paths.matches(ignore, f)]


def plan_promotion(sha, target_ref, target="main", ignore=None):
    """How `target` (at `target_ref`) takes the tested commit `sha`: (action, commit to push, log lines).

    The actions:
      current       the target already contains the tested commit; nothing to push.
      fast-forward  the target is an ancestor of the tested commit; push the tested commit.
      merge         the target has commits the tested commit lacks, and each of them changes only planning, documentation or Markdown
                    (scripts/ci_paths.py, PRODUCT_IGNORE): a merge commit is made in the checkout, the tested commit its first parent and the
                    target its second, so the code it holds is the code tier 3 tested; push that merge.
      refuse        one of those commits changes code, the merge conflicts, or the merge's tree differs from the tested commit's outside those
                    paths; push nothing.

    A merge commit among the target's commits is judged by the merge's tree, not by its own diff: what matters is that the code pushed is the
    code tested. Makes the merge commit in the current checkout (HEAD detached) and never pushes.
    """
    ignore = ci_paths.PRODUCT_IGNORE if ignore is None else ignore
    current = _git("rev-parse", "--verify", f"{target_ref}^{{commit}}").stdout.strip()
    sha = _git("rev-parse", "--verify", f"{sha}^{{commit}}").stdout.strip()
    if current == sha or _is_ancestor(sha, current):
        return "current", current, [f"{target} ({current[:12]}) already contains the tested commit {sha[:12]}; nothing to push."]
    if _is_ancestor(current, sha):
        count = _git("rev-list", "--count", f"{current}..{sha}").stdout.strip()
        return "fast-forward", sha, [f"Fast-forward: {target} moves from {current[:12]} to the tested commit {sha[:12]} ({count} commits)."]

    lacking = [line.split() for line in _git("log", "--reverse", "--format=%H %P", f"{sha}..{current}").stdout.splitlines() if line]
    listed, code_commits = [], 0
    for commit, *parents in lacking:
        subject = _git("log", "-1", "--format=%s", commit).stdout.strip()
        if len(parents) > 1:
            listed.append(f"  {commit[:12]} {subject} (a merge: judged by the tree of the result)")
            continue
        files = [f for f in _git("diff-tree", "--no-commit-id", "--name-only", "-r", "--root", commit).stdout.splitlines() if f]
        code = _code(files, ignore)
        listed.append(f"  {commit[:12]} {subject}")
        if code:
            code_commits += 1
            listed.extend(f"      changes code: {f}" for f in code)
    head = f"{target} ({current[:12]}) has {len(lacking)} commit(s) that the tested commit {sha[:12]} lacks:"
    if code_commits:
        return "refuse", None, [
            f"{target} ({current[:12]}) has commits that the tested commit {sha[:12]} lacks, and {code_commits} of them change code, so it can be "
            f"neither fast-forwarded nor merged. Code reaches {target} only through next; the workflow 'Merge main into next' brings these commits "
            "into next on every push to main, and the next Promotion run on next then moves it.",
            head, *listed]

    _git("checkout", "--quiet", "--detach", sha)
    message = f"Merge {target} ({current[:12]}) into the tested commit {sha[:12]}"
    merged = _git("merge", "--no-ff", "--no-edit", "-m", message, current, check=False)
    if merged.returncode != 0:
        conflicts = [f for f in _git("diff", "--name-only", "--diff-filter=U", check=False).stdout.splitlines() if f]
        _git("merge", "--abort", check=False)
        why = (f"conflicts in {len(conflicts)} file(s)" if conflicts
               else f"failed: {merged.stderr.strip() or merged.stdout.strip()}")
        return "refuse", None, [
            f"{target} ({current[:12]}) has commits that the tested commit {sha[:12]} lacks; they change only planning and docs, but merging them "
            f"{why}. Nothing is pushed. Resolve it as for the workflow 'Merge main into next' (docs/ci-lessons.md, \"The next branch\").",
            *(f"  conflict: {f}" for f in conflicts), head, *listed]
    merge = _git("rev-parse", "HEAD").stdout.strip()
    outside = _code([f for f in _git("diff", "--name-only", sha, merge).stdout.splitlines() if f], ignore)
    if outside:
        _git("checkout", "--quiet", "--detach", sha)
        return "refuse", None, [
            f"{target} ({current[:12]}) has commits that the tested commit {sha[:12]} lacks, and the merge with them changes code the run did not "
            "test (a merge commit on main changed it), so nothing is pushed.",
            *(f"  changes code: {f}" for f in outside), head, *listed]
    return "merge", merge, [
        f"Merge: {target} ({current[:12]}) has commits that the tested commit {sha[:12]} lacks, and each changes only planning, documentation or "
        f"Markdown, so {target} takes the merge {merge[:12]} of the tested commit and {target}.",
        head, *listed]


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
            f.write(f"### How {args.target} takes the tested commit: {action}\n\n```\n" + "\n".join(lines) + "\n```\n\n")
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
    args = parser.parse_args(argv)
    if args.command == "promote":
        return command_promote(args)
    if not args.repo:
        parser.error("--repo (or GITHUB_REPOSITORY) is required")
    if args.command == "report":
        return command_report(args)
    if args.command == "retried":
        return command_retried(args)
    return require_green(args.sha, args.repo)


if __name__ == "__main__":
    sys.exit(main())
