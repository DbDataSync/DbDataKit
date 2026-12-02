#!/usr/bin/env python3
"""Every workflow job that needs the pinned Bun reads it from the cache (docs/ci-lessons.md, "GitHub release downloads fail").

The sibling of check_duckdb_cache.py and check_native_cache.py, for the Bun that scripts/fetch-bun.sh downloads from the release bun.pin names.
No job downloads the pinned archives itself: the action .github/actions/bun-cache restores them from the Actions cache (keyed on the hash of
bun.pin) or downloads them once with retries, and sets BUN_RELEASE_BASE for the rest of the job. This fails when

  * a job has a step that needs Bun (runs fetch-bun.sh, or packages the Workspace with DbDataWorkspace/scripts/package.sh, whose package carries
    the pinned Bun) and no earlier step of the job uses the bun-cache action, and the job, the workflow or the step does not set BUN_RELEASE_BASE
    itself,
  * a Dockerfile fetches Bun without taking it from the build context's .bun-archives (BUN_RELEASE_BASE),
  * a Dockerfile builds the suite's .NET projects from the repository's sources (it copies `Shared`) without copying bun.pin to the context's
    root: DbDataKit.Apps.Bundling embeds that file, so the build fails with CS1566 naming /src/bun.pin, or
  * the action is not as the rule needs it: bun-cache keys on the hash of the pin, runs fetch-bun.sh --archives, saves a miss and exports
    BUN_RELEASE_BASE.

Run from anywhere: python3 scripts/check_bun_cache.py [root]
"""
import os
import re
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from check_duckdb_cache import read, rel, split_job_steps, split_jobs, walk  # noqa: E402
from check_native_cache import run_command, working_directory  # noqa: E402

CACHE_ACTION = "./.github/actions/bun-cache"
FETCHING_COMMANDS = re.compile(r"fetch-bun\.sh")
VARIABLE = "BUN_RELEASE_BASE"
# The Workspace's package carries the pinned Bun beside the program; its package script fetches it.
WORKSPACE_PACKAGE = re.compile(r"DbDataWorkspace/scripts/package\.sh")
# The same script called from the Workspace's folder (a step's, job's or workflow's working-directory).
# A Dockerfile that copies the shared sources and runs dotnet builds projects that may embed the root bun.pin.
DOTNET_FROM_SOURCES = re.compile(r"^COPY\s+Shared\b[\s\S]*\bdotnet\s+(?:publish|build)\b", re.M)
PIN_COPIED = re.compile(r"^COPY\s[^\n]*\bbun\.pin\b", re.M)
LOCAL_PACKAGE = re.compile(r"(?:^|[\s;&|(])(?:\./)?scripts/package\.sh")


def packages_workspace(command, directory):
    """Whether a run command calls the Workspace's package script, given the folder it runs in."""
    if WORKSPACE_PACKAGE.search(command):
        return True
    return directory in ("DbDataWorkspace", "./DbDataWorkspace") and bool(LOCAL_PACKAGE.search(command))


def step_needs_bun(step, directory=None):
    """Why this step needs the pinned Bun, or None. `directory` is the job's or workflow's default working-directory."""
    command = run_command(step)
    if command is None:
        return None
    if FETCHING_COMMANDS.search(command):
        return "it runs fetch-bun.sh"
    if packages_workspace(command, working_directory(step) or directory):
        return "it packages the Workspace, whose package carries the pinned Bun"
    return None


def check_action(root):
    cache = os.path.join(root, ".github/actions/bun-cache/action.yml")
    if not os.path.exists(cache):
        return [".github/actions/bun-cache/action.yml: missing"]
    text = read(cache)
    problems = []
    for needle, why in (
        ("hashFiles('bun.pin')", "the cache key must contain the hash of the pin, or a changed pin could be served from an old cache"),
        ("fetch-bun.sh --archives", "the archives are fetched (hash-checked) by fetch-bun.sh --archives"),
        (VARIABLE + "=", f"it must export {VARIABLE} for the jobs' fetches"),
        ("actions/cache/save", "a miss must be saved"),
    ):
        if needle not in text:
            problems.append(f".github/actions/bun-cache/action.yml: missing `{needle}`: {why}")
    return problems


def check(root):
    problems = check_action(root)
    for path in walk(root, lambda n: n == "Dockerfile" or n.startswith("Dockerfile.") and not n.endswith(".dockerignore")):
        text = read(path)
        if FETCHING_COMMANDS.search(text) and (VARIABLE not in text or ".bun-archive" not in text):
            problems.append(f"{rel(root, path)}: fetches Bun without taking it from the build context's .bun-archives "
                            f"(COPY bun.pin .bun-archive[s] /bun-archives/ and {VARIABLE}=file:///bun-archives)")
        if DOTNET_FROM_SOURCES.search(text) and not PIN_COPIED.search(text):
            problems.append(f"{rel(root, path)}: builds .NET projects from the repository's sources without copying bun.pin "
                            f"(DbDataKit.Apps.Bundling embeds it: add bun.pin to the COPY of Directory.Build.props)")
    workflows = os.path.join(root, ".github", "workflows")
    if not os.path.isdir(workflows):
        return problems
    for name in sorted(os.listdir(workflows)):
        if not name.endswith((".yml", ".yaml")):
            continue
        header, jobs = split_jobs(read(os.path.join(workflows, name)))
        for job, job_text in sorted(jobs.items()):
            job_header, steps = split_job_steps(job_text)
            directory = working_directory(job_header) or working_directory(header)
            if VARIABLE in header or VARIABLE in job_header:
                continue
            cached = False
            for number, step in enumerate(steps, 1):
                uses = re.search(r"^\s*-?\s*uses:\s*(\S+)", step, re.M)
                if uses and uses.group(1) == CACHE_ACTION:
                    cached = True
                    continue
                why = step_needs_bun(step, directory)
                if why is None or cached or VARIABLE in step:
                    continue
                problems.append(f".github/workflows/{name}: job {job}, step {number}: {why}, but no step before it uses {CACHE_ACTION} "
                                f"(or sets {VARIABLE}); GitHub's release downloads fail now and then")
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
    print("every job that needs the pinned Bun reads it from the cache")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
