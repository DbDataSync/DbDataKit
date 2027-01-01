#!/usr/bin/env python3
"""Every workflow job that builds the JDBC test projects reads their jars from the cache (docs/ci-lessons.md, "Maven Central answers 429").

The JDBC test project (Shared/tests/DbDataKit.Sync.Drivers.Jdbc.Tests) downloads two jars from Maven Central when it builds with JDBC on. JDBC is
off unless it is turned on (DBDATAKIT_TEST_SKIP_JDBC=false or -p:SkipJdbc=false). Maven Central answers 429 to a runner that downloads too often, so no job downloads them itself:
the action .github/actions/jdbc-cache restores them from the Actions cache (keyed on the hash of the project file that names them) or downloads them
once, and sets DBDATAKIT_TEST_JDBC_JARS for the rest of the job. This fails when

  * a job has a step that builds, tests or publishes something that holds the JDBC test project (DbDataKit.slnx, DbDataSync.slnf, the
    project itself) with JDBC turned on (by the step, the job or the workflow), and no earlier step of the job uses the jdbc-cache action, and the job, the workflow or the step does not set
    DBDATAKIT_TEST_JDBC_JARS itself, or
  * the action is not as the rule needs it: jdbc-cache keys on the hash of the project file, fills the folder with the project's DownloadJdbcJars
    target, saves a miss and exports DBDATAKIT_TEST_JDBC_JARS.

Run from anywhere: python3 scripts/check_jdbc_cache.py [root]
"""
import os
import re
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from check_duckdb_cache import read, split_job_steps, split_jobs  # noqa: E402

CACHE_ACTION = "./.github/actions/jdbc-cache"
PROJECT = "Shared/tests/DbDataKit.Sync.Drivers.Jdbc.Tests/DbDataKit.Sync.Drivers.Jdbc.Tests.csproj"
VARIABLE = "DBDATAKIT_TEST_JDBC_JARS"
DOTNET = re.compile(r"\bdotnet\s+(?:build|test|publish|msbuild)\b[^\n]*")
HOLDERS = ("DbDataKit.slnx", "DbDataSync.slnf", "DbDataKit.Sync.Drivers.Jdbc.Tests", "DbDataSync/tests")
TURNED_ON = re.compile(r"DBDATAKIT_TEST_SKIP_JDBC:?\s*=?\s*['\"]?false|SkipJdbc=false", re.I)


def step_builds_jdbc_tests(step):
    """Why this step builds the JDBC test project, or None."""
    run = re.search(r"^\s*(?:-\s*)?run:\s*(.*)$", step, re.M)
    if not run:
        return None
    command = re.sub(r"#.*", "", step[run.start():])  # comments in a run block are not commands
    for line in DOTNET.findall(command):
        for holder in HOLDERS:
            if holder in line:
                return f"it runs `{line.strip()}`, which builds the JDBC test project"
    return None


def check_action(root):
    cache = os.path.join(root, ".github/actions/jdbc-cache/action.yml")
    if not os.path.exists(cache):
        return [".github/actions/jdbc-cache/action.yml: missing"]
    text = read(cache)
    problems = []
    for needle, why in (
        (f"hashFiles('{PROJECT}')", "the cache key must contain the hash of the project file, or a changed jar version could be served from an old cache"),
        ("-t:DownloadJdbcJars", "the folder is filled by the project's own DownloadJdbcJars target, so the jars and their sources are named in one place"),
        (VARIABLE + "=", f"it must export {VARIABLE} for the jobs' builds"),
        ("actions/cache/save", "a miss must be saved"),
    ):
        if needle not in text:
            problems.append(f".github/actions/jdbc-cache/action.yml: missing `{needle}`: {why}")
    return problems


def check(root):
    problems = check_action(root)
    workflows = os.path.join(root, ".github", "workflows")
    if not os.path.isdir(workflows):
        return problems
    for name in sorted(os.listdir(workflows)):
        if not name.endswith((".yml", ".yaml")):
            continue
        header, jobs = split_jobs(read(os.path.join(workflows, name)))
        if VARIABLE in header:
            continue
        for job, job_text in sorted(jobs.items()):
            job_header, steps = split_job_steps(job_text)
            if VARIABLE in job_header:
                continue
            on = bool(TURNED_ON.search(header) or TURNED_ON.search(job_header))
            cached = False
            for number, step in enumerate(steps, 1):
                uses = re.search(r"^\s*-?\s*uses:\s*(\S+)", step, re.M)
                if uses and uses.group(1) == CACHE_ACTION:
                    cached = True
                    continue
                why = step_builds_jdbc_tests(step)
                if why is None or cached or VARIABLE in step or not (on or TURNED_ON.search(step)):
                    continue
                problems.append(f".github/workflows/{name}: job {job}, step {number}: {why}, but no step before it uses {CACHE_ACTION} "
                                f"(or sets {VARIABLE}); Maven Central answers 429 to a runner that downloads too often")
                break
    return problems


def main(argv):
    root = os.path.abspath(argv[1]) if len(argv) > 1 else os.path.abspath(os.path.join(os.path.dirname(__file__), ".."))
    problems = check(root)
    for problem in problems:
        print(problem)
    if problems:
        print(f"{len(problems)} problem(s)")
        return 1
    print("every job that builds the JDBC test projects reads their jars from the cache")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
