#!/usr/bin/env python3
"""Every test run in a CI workflow retries a failed test once and reports it (docs/ci-lessons.md, "Retries and the retry report").

A test that fails is run once more in the same job; one that passes then does not fail the job but is written to the job's retry report, and one
that fails twice fails it. This fails when

  * a workflow step runs an xunit v3 suite (`dotnet test --project ...`, `dotnet test --solution ...`, or a built `.../bin/<config>/net10.0/<Name>.Tests`)
    without `--retry-failed-tests 1`, `--retry-failed-tests-max-tests 20` (a run with more failures retries none), `--report-xunit-trx` and
    `--results-directory`;
  * a step runs a VSTest suite (`dotnet test <project or solution>`, xunit v2: Sync and Build) other than through `scripts/test_retry.sh vstest` or
    `scripts/test_retry.py vstest`;
  * a job that runs tests (either kind, or `npx playwright test`) has no step that uses .github/actions/retry-report with `if: ${{ always() }}`,
    or the job runs Playwright and the step does not name its JSON report (`playwright:`), or two such steps give the same `name:`;
  * a Playwright configuration in the repository does not retry once on CI (`retries: process.env.CI ? 1 : 0`) or has no JSON reporter writing
    `results/playwright.json`;
  * a workflow runs `scripts/test_retry_probe.py`: the planted tests are run by hand after a change to the retry setup, not on every push.

The release workflows (`*-release.yml`) are left out: they build what a green CI run already tested.

Run from anywhere: python3 scripts/check_test_retry.py [root]
"""
import os
import re
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from check_duckdb_cache import SKIP_DIRS, read, split_job_steps, split_jobs, walk  # noqa: E402
from test_retry import RETRY_LIMIT  # noqa: E402

ACTION = "./.github/actions/retry-report"
EXCLUDED = re.compile(r"-release\.ya?ml$")
MTP = re.compile(r"\bdotnet\s+test\s+(?:--project|--solution)\b[^\n]*|(?<![\w/.-])(?:\S*/)?bin/(?:Release|Debug)/net\d+\.\d+/[\w.]+\.Tests\b[^\n]*")
VSTEST = re.compile(r"\bdotnet\s+test\b(?!\s+(?:--project|--solution)\b)[^\n]*")
WRAPPED = re.compile(r"scripts/test_retry\.(?:sh|py)\"?\s+vstest\b")
MTP_NEEDS = ("--retry-failed-tests 1", f"--retry-failed-tests-max-tests {RETRY_LIMIT}", "--report-xunit-trx", "--results-directory")
PROBE = re.compile(r"test_retry_probe\.py")
PLAYWRIGHT = re.compile(r"\bnpx\s+playwright\s+test\b")
CONFIG_RETRIES = re.compile(r"retries:\s*process\.env\.CI\s*\?\s*1\s*:\s*0\s*,")
CONFIG_JSON = re.compile(r"\[\s*'json'\s*,\s*\{\s*outputFile:\s*'results/playwright\.json'\s*\}\s*\]")


def commands(step):
    """The command lines of a step's `run:`, comments left out."""
    run = re.search(r"^\s*(?:-\s*)?run:\s*(.*)$", step, re.M)
    if not run:
        return []
    return [line for line in (re.sub(r"(^|\s)#.*", "", l) for l in step[run.start():].split("\n")) if line.strip()]


def check_step(where, step):
    """(problems, what the step runs: a set of 'tests', 'playwright')."""
    problems, runs = [], set()
    for line in commands(step):
        if PLAYWRIGHT.search(line):
            runs.add("playwright")
        if WRAPPED.search(line):
            runs.add("tests")
            continue
        for match in MTP.finditer(line):
            runs.add("tests")
            missing = [option for option in MTP_NEEDS if option not in match.group(0)]
            if missing:
                problems.append(f"{where}: `{match.group(0).strip()}` runs an xunit v3 suite without {', '.join(missing)}: a failed test is not "
                                f"retried, or its retry is not in the report")
        if not MTP.search(line):
            for match in VSTEST.finditer(line):
                runs.add("tests")
                problems.append(f"{where}: `{match.group(0).strip()}` runs a VSTest suite without a retry: run it as "
                                f"`bash \"$GITHUB_WORKSPACE/scripts/test_retry.sh\" vstest --results \"${{{{ runner.temp }}}}/retry-results\" -- dotnet test ...`")
    return problems, runs


def check_workflows(root):
    problems, names = [], {}
    workflows = os.path.join(root, ".github", "workflows")
    if not os.path.isdir(workflows):
        return problems
    for name in sorted(os.listdir(workflows)):
        if not name.endswith((".yml", ".yaml")):
            continue
        text = read(os.path.join(workflows, name))
        if any(PROBE.search(re.sub(r"(^|\s)#.*", "", line)) for line in text.split("\n")):
            problems.append(f".github/workflows/{name} runs scripts/test_retry_probe.py: the planted tests are run by hand after a change to the "
                            f"retry setup (docs/ci-lessons.md, \"Retries and the retry report\"), not in CI")
        if EXCLUDED.search(name):
            continue
        _, jobs = split_jobs(text)
        for job, job_text in sorted(jobs.items()):
            _, steps = split_job_steps(job_text)
            runs, reports = set(), []
            for number, step in enumerate(steps, 1):
                found, what = check_step(f".github/workflows/{name}: job {job}, step {number}", step)
                problems += found
                runs |= what
                uses = re.search(r"^\s*-?\s*uses:\s*(\S+)", step, re.M)
                if uses and uses.group(1) == ACTION:
                    reports.append(step)
            if not runs:
                continue
            where = f".github/workflows/{name}: job {job}"
            if not reports:
                problems.append(f"{where} runs tests and has no step that uses {ACTION}: the tests it retried would be in no report")
                continue
            step = reports[-1]
            if not re.search(r"^\s*if:\s*\$\{\{\s*always\(\)\s*\}\}\s*$", step, re.M):
                problems.append(f"{where}: the {ACTION} step needs `if: ${{{{ always() }}}}`, or a job whose tests failed twice reports nothing")
            if "playwright" in runs and not re.search(r"^\s*playwright:\s*\S+/results/playwright\.json\s*$", step, re.M):
                problems.append(f"{where} runs Playwright: the {ACTION} step needs `playwright: <the tests' folder>/results/playwright.json`")
            report_name = re.search(r"^\s*name:\s*(.+?)\s*$", step.split("with:", 1)[-1], re.M)
            if not report_name:
                problems.append(f"{where}: the {ACTION} step needs a `name:` (unique in a run)")
            elif report_name.group(1) in names:
                problems.append(f"{where}: the report name `{report_name.group(1)}` is also {names[report_name.group(1)]}'s; artifact names must differ")
            else:
                names[report_name.group(1)] = where
    return problems


def check_playwright_configs(root):
    problems = []
    for path in walk(root, lambda n: re.match(r"playwright\.config\.[cm]?[jt]s$", n) is not None):
        rel = os.path.relpath(path, root).replace(os.sep, "/")
        if any(part in SKIP_DIRS or part.startswith(".retry-probe") for part in rel.split("/")):
            continue
        text = read(path)
        if not CONFIG_RETRIES.search(text):
            problems.append(f"{rel}: a failed story must run once more on CI: `retries: process.env.CI ? 1 : 0,`")
        if not CONFIG_JSON.search(text):
            problems.append(f"{rel}: the retry report reads Playwright's JSON report: add `['json', {{ outputFile: 'results/playwright.json' }}]` to the CI reporters")
    return problems


def check(root):
    return check_workflows(root) + check_playwright_configs(root)


def main(argv):
    root = os.path.abspath(argv[1]) if len(argv) > 1 else os.path.abspath(os.path.join(os.path.dirname(__file__), ".."))
    problems = check(root)
    for problem in problems:
        print(problem)
    if problems:
        print(f"{len(problems)} problem(s)")
        return 1
    print("every test run in CI retries a failed test once and reports it")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
