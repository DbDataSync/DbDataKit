#!/usr/bin/env python3
"""One automatic retry of a failed test, and the retry report a CI job uploads.

A test that fails is run once more in the same job. A test that passes on that second run does not fail the job, and a test that fails twice
does. Every test that failed at least once is written to the job's retry report, so a flaky test costs no rerun of the job and is never hidden.

A run in which more than RETRY_LIMIT (20) tests failed retries none of them: so many failures at once have one cause (an engine that did not start,
a broken build of a shared library), and running them again only doubles the time the job takes to fail. The report and the summary name such a
run and how many tests failed in it.

Each test runner does the retry itself where it can:

  * xunit v3 (Microsoft.Testing.Platform): the Retry extension, `--retry-failed-tests 1 --retry-failed-tests-max-tests 20`, with
    `--report-xunit-trx` so each attempt leaves a TRX file under `<results directory>/Retries/<id>/<attempt>/`.
  * VSTest (xunit v2: Sync and Build): `dotnet test` has no retry, so the command `vstest` below runs it with a TRX logger, and when tests failed
    runs it once more for the failed tests only, leaving its TRX files in the same layout.
  * Playwright: `retries: 1` in the configuration (on CI) and the JSON reporter. Playwright has no limit on the number of failures it retries,
    so a mass failure of browser stories is retried in full.

Commands:

  vstest --results DIR -- dotnet test <project or solution> [options]
      Runs the command; when it fails and its TRX files name failed tests, runs it again for those tests only (the command's own `--filter`
      and the failed tests' names, combined), unless more than RETRY_LIMIT tests failed. Exits 0 when every test that failed passed on the second run, with the second run's exit code
      otherwise, and with the first run's when it failed without a failed test (a build failure, a crash, no test found).

  report --results DIR [--playwright FILE ...] --job NAME --out FILE
      Reads the attempts' TRX files under DIR and the Playwright JSON reports, and writes the retry report to FILE when a test failed at least
      once or a run was not retried (no file otherwise). Each such test is also printed as a warning (on GitHub, an annotation on the run) and added to the step summary.

  durations --results DIR [--top N]
      Reads the first attempt's TRX files under DIR and prints each test assembly's total, the N slowest test classes (15 by default,
      summed over their tests) and the N slowest tests, to the log and the step summary, so a job's slowest classes are known before it nears its time limit. It
      never fails the job.

Design: docs/ci-lessons.md#retries-and-the-retry-report
"""
import argparse
import datetime
import glob
import json
import os
import re
import subprocess
import sys
import uuid
import xml.etree.ElementTree as ET

SCHEMA = "retry-report/2"
# A run in which more tests than this failed retries none of them; the xunit v3 steps give the same number as --retry-failed-tests-max-tests.
RETRY_LIMIT = 20
TRX_NS = "{http://microsoft.com/schemas/VisualStudio/TeamTest/2010}"
FAILED = {"Failed", "Error", "Timeout", "Aborted"}
MESSAGE_LIMIT = 4000
# A VSTest filter longer than this is risky on a Windows command line (32,767 characters in all); past it, the whole command runs again.
FILTER_LIMIT = 8000
ANSI = re.compile(r"\x1b\[[0-9;]*[A-Za-z]")


def clean_message(text):
    text = ANSI.sub("", text or "").strip()
    return text if len(text) <= MESSAGE_LIMIT else text[:MESSAGE_LIMIT] + "..."


# ---- TRX ----

def read_trx(path):
    """The results of one TRX file: [{suite, test, outcome ('passed', 'failed' or 'skipped'), message, class_name, method, runner}]. A file that
    cannot be read (a run cut off while writing it) is named and gives no results, so the report still lists what the other files hold."""
    try:
        root = ET.parse(path).getroot()
    except (ET.ParseError, OSError) as error:
        print(f"::warning title=Unreadable test results::{path}: {error!r}; its results are not in the retry report")
        return []
    definitions = {}
    for unit in root.iter(TRX_NS + "UnitTest"):
        method = unit.find(TRX_NS + "TestMethod")
        # VSTest writes `storage` in lower case; the method's codeBase keeps the assembly's own name
        storage = (method.get("codeBase") if method is not None else "") or unit.get("storage") or ""
        suite = os.path.splitext(os.path.basename(storage.replace("\\", "/")))[0] or "unknown"
        adapter = method.get("adapterTypeName", "") if method is not None else ""
        runner = "xunit-v3" if "xunit.v3" in adapter else "vstest" if "VsTestRunner" in adapter else "dotnet"
        definitions[unit.get("id")] = (suite, method.get("className", "") if method is not None else "",
                                       method.get("name", "") if method is not None else "", runner)
    results = []
    for result in root.iter(TRX_NS + "UnitTestResult"):
        suite, class_name, method, runner = definitions.get(result.get("testId"), ("unknown", "", "", "dotnet"))
        outcome = result.get("outcome", "")
        message = ""
        info = result.find(f"{TRX_NS}Output/{TRX_NS}ErrorInfo")
        if info is not None:
            message = info.findtext(TRX_NS + "Message") or ""
        results.append({
            "suite": suite,
            "test": result.get("testName", ""),
            "seconds": trx_seconds(result.get("duration")),
            "outcome": "failed" if outcome in FAILED else "passed" if outcome == "Passed" else "skipped",
            "message": message,
            "class_name": class_name,
            "method": method,
            "runner": runner,
        })
    return results


def trx_seconds(value):
    """A TRX duration (`hh:mm:ss.fffffff`) in seconds; 0 when it is missing or not in that form."""
    try:
        hours, minutes, seconds = (value or "").split(":")
        return int(hours) * 3600 + int(minutes) * 60 + float(seconds)
    except ValueError:
        return 0.0


def attempt_groups(results_dir):
    """{run folder: [(attempt number, [TRX path, ...]), ...]} for every `Retries/<id>/<attempt>/` under the folder, attempts in order."""
    groups = {}
    for path in glob.glob(os.path.join(results_dir, "**", "Retries", "*", "*", "*.trx"), recursive=True):
        attempt_dir = os.path.dirname(path)
        name = os.path.basename(attempt_dir)
        if not name.isdigit():
            continue
        groups.setdefault(os.path.dirname(attempt_dir), {}).setdefault(int(name), []).append(path)
    return {run: sorted(attempts.items()) for run, attempts in sorted(groups.items())}


def trx_entries(results_dir):
    """The report's entries for the TRX attempts under the folder: each test that failed in at least one attempt."""
    return trx_runs(results_dir)[0]


def trx_runs(results_dir):
    """(entries, not retried) for the TRX attempts under the folder: the entries of each test that failed in at least one attempt, and an entry
    for each run that stopped after its first attempt with more than RETRY_LIMIT failed tests, whose tests are not listed one by one."""
    entries, not_retried = [], []
    for _, attempts in attempt_groups(results_dir).items():
        seen = {}
        for _, paths in attempts:
            this_attempt = {}
            for path in paths:
                for result in read_trx(path):
                    if result["outcome"] != "skipped":
                        key = (result["suite"], result["test"])
                        # a test that reports twice in one attempt (it should not) counts as failed if either result failed
                        if this_attempt.get(key, {}).get("outcome") != "failed":
                            this_attempt[key] = result
            for key, result in this_attempt.items():
                seen.setdefault(key, []).append(result)
        failed_first = sorted(key for key, results in seen.items() if results[0]["outcome"] == "failed")
        if len(attempts) == 1 and len(failed_first) > RETRY_LIMIT:
            not_retried.append({
                "suites": sorted({suite for suite, _ in failed_first}),
                "runner": seen[failed_first[0]][0]["runner"],
                "failed": len(failed_first),
                "limit": RETRY_LIMIT,
                "first_failure": clean_message(f"{failed_first[0][1]}: {seen[failed_first[0]][0]['message']}"),
            })
            continue
        for (suite, test), results in sorted(seen.items()):
            entry = entry_from(suite, test, results[0]["runner"], [(r["outcome"], r["message"]) for r in results])
            if entry:
                entries.append(entry)
    return entries, not_retried


# ---- Playwright ----

def playwright_entries(path):
    """The report's entries for one Playwright JSON report: each test that failed in at least one attempt."""
    with open(path, encoding="utf-8") as f:
        report = json.load(f)
    config_file = (report.get("config") or {}).get("configFile") or ""
    suite = os.path.basename(os.path.dirname(config_file.replace("\\", "/"))) or "playwright"
    entries = []

    def walk(node, titles):
        for spec in node.get("specs", []):
            name = f"{spec.get('file', '')}:{spec.get('line', '')} › " + " › ".join(titles + [spec.get("title", "")])
            for test in spec.get("tests", []):
                attempts = []
                for result in sorted(test.get("results", []), key=lambda r: r.get("retry", 0)):
                    status = result.get("status")
                    if status == "skipped":
                        continue
                    error = result.get("error") or {}
                    message = error.get("message") or "\n".join(e.get("message", "") for e in result.get("errors", []))
                    attempts.append(("passed" if status == "passed" else "failed", message))
                entry = entry_from(suite, name, "playwright", attempts)
                if entry:
                    entries.append(entry)
        for child in node.get("suites", []):
            walk(child, titles + [child.get("title", "")])

    for top in report.get("suites", []):
        walk(top, [])  # the top suite is the file, which the name already has
    return entries


def entry_from(suite, test, runner, attempts):
    """A report entry for a test whose attempts were [(outcome, message), ...], or None when no attempt failed."""
    outcomes = [outcome for outcome, _ in attempts]
    if "failed" not in outcomes:
        return None
    first = next(message for outcome, message in attempts if outcome == "failed")
    return {
        "suite": suite,
        "test": test,
        "runner": runner,
        "result": "flaky" if "passed" in outcomes else "failed",
        "attempts": outcomes,
        "first_failure": clean_message(first),
    }


# ---- the report ----

def build_report(entries, job, env=None, now=None, not_retried=()):
    env = os.environ if env is None else env
    now = now or datetime.datetime.now(datetime.timezone.utc)

    def number(name):
        value = env.get(name, "")
        return int(value) if value.isdigit() else None

    server, repository, run_id = env.get("GITHUB_SERVER_URL", "https://github.com"), env.get("GITHUB_REPOSITORY", ""), env.get("GITHUB_RUN_ID", "")
    return {
        "schema": SCHEMA,
        "repository": repository,
        "workflow": env.get("GITHUB_WORKFLOW", ""),
        "job": job,
        "os": env.get("RUNNER_OS", sys.platform),
        "run_id": number("GITHUB_RUN_ID"),
        "run_attempt": number("GITHUB_RUN_ATTEMPT"),
        "run_url": f"{server}/{repository}/actions/runs/{run_id}" if repository and run_id else "",
        "sha": env.get("GITHUB_SHA", ""),
        "ref": env.get("GITHUB_REF", ""),
        "date": now.strftime("%Y-%m-%dT%H:%M:%SZ"),
        "tests": entries,
        "not_retried": list(not_retried),
    }


def not_retried_line(run):
    return (f"{', '.join(run['suites'])}: {run['failed']} tests failed in one run, more than {run['limit']}, so none was run again "
            f"(so many failures have one cause)")


def summary_lines(report):
    lines = []
    if report.get("not_retried"):
        lines += [f"### Tests not retried in {report['job']}", ""]
        lines += [f"- {not_retried_line(run)}. First: `{(run['first_failure'].splitlines() or [''])[0][:200]}`" for run in report["not_retried"]]
        lines.append("")
    if report["tests"]:
        lines += [f"### Tests retried in {report['job']}", "", "| Result | Suite | Test | Attempts | First failure |", "| --- | --- | --- | --- | --- |"]
    for entry in report["tests"]:
        first_line = (entry["first_failure"].splitlines() or [""])[0].replace("|", "\\|")
        lines.append(f"| {entry['result']} | {entry['suite']} | `{entry['test']}` | {', '.join(entry['attempts'])} | {first_line[:200]} |")
    return lines


def command_report(args):
    entries, not_retried = trx_runs(args.results) if args.results and os.path.isdir(args.results) else ([], [])
    for path in args.playwright or []:
        if os.path.exists(path):
            entries.extend(playwright_entries(path))
        else:
            print(f"no Playwright report at {path}: the browser tests did not run or stopped before writing it")
    if not entries and not not_retried:
        print(f"{args.job}: no test failed, so no test was retried; no report written")
        return 0
    report = build_report(entries, args.job, not_retried=not_retried)
    os.makedirs(os.path.dirname(os.path.abspath(args.out)), exist_ok=True)
    with open(args.out, "w", encoding="utf-8") as f:
        json.dump(report, f, indent=2, ensure_ascii=False)
        f.write("\n")
    flaky = sum(1 for e in entries if e["result"] == "flaky")
    print(f"{args.job}: {flaky} test(s) passed on the retry, {len(entries) - flaky} failed twice; the report is {args.out}")
    annotate = getattr(args, "annotate", True)
    for run in not_retried:
        print(f"{'::warning title=Tests not retried (more than ' + str(run['limit']) + ' failed)::' if annotate else '  not retried: '}{not_retried_line(run)}")
    for entry in entries:
        first_line = (entry["first_failure"].splitlines() or [""])[0]
        verb = "passed on the retry" if entry["result"] == "flaky" else "failed twice"
        print(f"{'::warning title=Retried test (' + verb + ')::' if annotate else '  ' + verb + ': '}{entry['suite']}: {entry['test']}: {first_line[:300]}")
    summary = os.environ.get("GITHUB_STEP_SUMMARY")
    if summary and annotate:
        with open(summary, "a", encoding="utf-8") as f:
            f.write("\n".join(summary_lines(report)) + "\n")
    return 0


# ---- Durations ----

def class_durations(results_dir):
    """({suite: seconds}, {(suite, class): (seconds, tests)}, {(suite, test): seconds}) summed over the first attempt of every run under the folder: what the job's
    test time went to before any retry. A TRX file outside the Retries layout counts as a first attempt."""
    paths = [paths for attempts in attempt_groups(results_dir).values() for number, paths in attempts if number == 1]
    paths = [p for group in paths for p in group]
    paths += [p for p in glob.glob(os.path.join(results_dir, "**", "*.trx"), recursive=True) if os.sep + "Retries" + os.sep not in p]
    suites, classes, tests = {}, {}, {}
    for path in sorted(set(paths)):
        for result in read_trx(path):
            suite, name = result["suite"], result["class_name"] or result["test"].rsplit(".", 1)[0]
            suites[suite] = suites.get(suite, 0.0) + result["seconds"]
            seconds, count = classes.get((suite, name), (0.0, 0))
            classes[(suite, name)] = (seconds + result["seconds"], count + 1)
            tests[(suite, result["test"])] = tests.get((suite, result["test"]), 0.0) + result["seconds"]
    return suites, classes, tests


def duration_lines(job, suites, classes, top, tests=None):
    if not suites:
        return []
    minutes = lambda seconds: f"{seconds / 60:.1f}"  # noqa: E731
    lines = [f"### Test time in {job}", "", "Summed over each test, so tests that ran in parallel count in full.", "",
             "| Assembly | Minutes |", "| --- | --- |"]
    lines += [f"| {suite} | {minutes(seconds)} |" for suite, seconds in sorted(suites.items(), key=lambda kv: (-kv[1], kv[0]))]
    lines += ["", "| Slowest classes | Tests | Minutes |", "| --- | --- | --- |"]
    ranked = sorted(classes.items(), key=lambda kv: (-kv[1][0], kv[0]))[:top]
    lines += [f"| {suite}: `{name}` | {count} | {minutes(seconds)} |" for (suite, name), (seconds, count) in ranked]
    if tests:
        lines += ["", "| Slowest tests | Minutes |", "| --- | --- |"]
        ranked_tests = sorted(tests.items(), key=lambda kv: (-kv[1], kv[0]))[:top]
        lines += [f"| {suite}: `{name}` | {minutes(seconds)} |" for (suite, name), seconds in ranked_tests]
    return lines


def command_durations(args):
    suites, classes, tests = class_durations(args.results) if args.results and os.path.isdir(args.results) else ({}, {}, {})
    lines = duration_lines(args.job, suites, classes, args.top, tests)
    if not lines:
        print(f"{args.job}: no test results under {args.results}")
        return 0
    print("\n".join(lines))
    summary = os.environ.get("GITHUB_STEP_SUMMARY")
    if summary:
        with open(summary, "a", encoding="utf-8") as f:
            f.write("\n".join(lines) + "\n")
    return 0


# ---- VSTest ----

def escape_filter_value(value):
    return re.sub(r"([\\()&|=!~])", r"\\\1", value)


def split_filter(command):
    """(the command without its --filter option, the filter or None)."""
    rest, found, skip = [], None, False
    for i, arg in enumerate(command):
        if skip:
            skip = False
            continue
        if arg == "--filter" and i + 1 < len(command):
            found, skip = command[i + 1], True
        elif arg.startswith("--filter="):
            found = arg[len("--filter="):]
        else:
            rest.append(arg)
    return rest, found


def retry_filter(original, failed):
    """The filter of the second run: the failed tests' names, within the command's own filter. None when it would be too long."""
    if not failed or not all(r["class_name"] and r["method"] for r in failed):
        return None
    # A theory's cases share one name, so all its cases run again; only the failed ones are judged.
    names = sorted({f"{r['class_name']}.{r['method']}" for r in failed})
    tests = "|".join(f"FullyQualifiedName={escape_filter_value(name)}" for name in names)
    combined = f"({original})&({tests})" if original else tests
    return combined if len(combined) <= FILTER_LIMIT else None


def refused_option(command):
    for previous, arg in zip([""] + command, command):
        if arg == "--results-directory" or arg.startswith("--results-directory="):
            return "--results-directory (this command chooses the folder of each attempt)"
        logger = arg if previous in ("--logger", "-l") else arg.split("=", 1)[1] if arg.startswith("--logger=") else ""
        if logger.lower().startswith("trx"):
            return "a trx logger (this command adds its own)"
    return None


def failed_results(attempt_dir):
    results = []
    for path in sorted(glob.glob(os.path.join(attempt_dir, "*.trx"))):
        results.extend(r for r in read_trx(path) if r["outcome"] == "failed")
    return results


def outcomes_by_test(attempt_dir):
    outcomes = {}
    for path in sorted(glob.glob(os.path.join(attempt_dir, "*.trx"))):
        for r in read_trx(path):
            key = (r["suite"], r["test"])
            if r["outcome"] == "failed" or key not in outcomes:
                outcomes[key] = r["outcome"]
    return outcomes


def command_vstest(args, run=subprocess.call):
    command = list(args.command)
    if command and command[0] == "--":
        command = command[1:]
    if not command:
        print("vstest: no command given (vstest --results DIR -- dotnet test ...)")
        return 2
    refused = refused_option(command)
    if refused:
        print(f"vstest: the command must not give {refused}")
        return 2
    base, original_filter = split_filter(command)
    run_dir = os.path.join(os.path.abspath(args.results), "Retries", uuid.uuid4().hex[:8])

    def attempt(number, test_filter):
        folder = os.path.join(run_dir, str(number))
        full = base + (["--filter", test_filter] if test_filter else []) + ["--logger", "trx", "--results-directory", folder]
        print(f"vstest: attempt {number} of 2: {' '.join(full)}", flush=True)
        return run(full), folder

    code, first = attempt(1, original_filter)
    if code == 0:
        return 0
    failed = failed_results(first)
    if not failed:
        print(f"vstest: the run failed (exit code {code}) and its results name no failed test, so there is nothing to run again "
              "(a build failure, a test host that crashed, or no test found)")
        return code
    count = len({(r["suite"], r["test"]) for r in failed})
    if count > RETRY_LIMIT:
        print(f"vstest: {count} tests failed, more than {RETRY_LIMIT}, so none is run again: so many failures have one cause; "
              "read the first one in the log above")
        return code
    test_filter = retry_filter(original_filter, failed)
    names = sorted({r["test"] for r in failed})
    print(f"vstest: {len(names)} test(s) failed; running them once more:")
    for name in names:
        print(f"  {name}")
    if test_filter is None:
        print("vstest: the filter naming them would be too long, so the whole command runs again")
        test_filter = original_filter
    code2, second = attempt(2, test_filter)
    outcomes = outcomes_by_test(second)
    still = sorted({r["test"] for r in failed if outcomes.get((r["suite"], r["test"])) != "passed"})
    if still:
        print(f"vstest: {len(still)} test(s) failed twice:")
        for name in still:
            print(f"  {name}")
        return code2 or 1
    print(f"vstest: every failed test passed on the second run; they are in the retry report (exit code of the second run: {code2})")
    return 0


def main(argv):
    parser = argparse.ArgumentParser(prog="test_retry.py", description=__doc__.split("\n\n")[0])
    sub = parser.add_subparsers(dest="name", required=True)
    vstest = sub.add_parser("vstest", help="run a VSTest `dotnet test` command, and once more for the tests that failed")
    vstest.add_argument("--results", required=True, help="the folder for the attempts' TRX files (the report reads it)")
    vstest.add_argument("command", nargs=argparse.REMAINDER)
    report = sub.add_parser("report", help="write the retry report of a job")
    report.add_argument("--results", help="the folder holding the attempts' TRX files")
    report.add_argument("--playwright", action="append", help="a Playwright JSON report (repeatable)")
    report.add_argument("--job", required=True, help="the job's name in the report")
    report.add_argument("--out", required=True, help="the report file to write")
    durations = sub.add_parser("durations", help="print the test time of each assembly and the slowest test classes")
    durations.add_argument("--results", help="the folder holding the attempts' TRX files")
    durations.add_argument("--job", required=True, help="the job's name in the table")
    durations.add_argument("--top", type=int, default=15, help="how many classes to list")
    args = parser.parse_args(argv[1:])
    commands = {"vstest": command_vstest, "report": command_report, "durations": command_durations}
    return commands[args.name](args)


if __name__ == "__main__":
    sys.exit(main(sys.argv))
