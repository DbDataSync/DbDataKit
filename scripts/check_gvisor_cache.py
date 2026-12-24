#!/usr/bin/env python3
"""Every workflow job that needs gVisor's pinned release reads it from the cache (docs/ci-lessons.md, "GitHub release downloads fail").

The sibling of check_bun_cache.py, for the archive DbDataSandbox/src/DbDataSandbox/install-gvisor.sh downloads from the address gvisor.pin names.
No job downloads it itself: the action .github/actions/gvisor-cache restores it from the Actions cache (keyed on the hash of gvisor.pin) or
downloads it once with retries, and sets DBDATAKIT_GVISOR_RELEASE_BASE for the rest of the job. This fails when

  * a job has a step that needs gVisor's release (runs install-gvisor.sh, or packages the host service with DbDataHost/scripts/package.sh, whose
    Linux zip carries gVisor's files) and no earlier step of the job uses the gvisor-cache action, and the job, the workflow or the step does not
    set DBDATAKIT_GVISOR_RELEASE_BASE itself, or
  * the action is not as the rule needs it: gvisor-cache keys on the hash of the pin, runs install-gvisor.sh --archives, saves a miss and exports
    DBDATAKIT_GVISOR_RELEASE_BASE.

Run from anywhere: python3 scripts/check_gvisor_cache.py [root]
"""
import os
import re
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from check_duckdb_cache import read, split_job_steps, split_jobs  # noqa: E402
from check_native_cache import run_command, working_directory  # noqa: E402

ACTION_FILE = ".github/actions/gvisor-cache/action.yml"
CACHE_ACTION = "./.github/actions/gvisor-cache"
VARIABLE = "DBDATAKIT_GVISOR_RELEASE_BASE"
INSTALLS = re.compile(r"install-gvisor\.sh")
HOST_PACKAGE = re.compile(r"DbDataHost/scripts/package\.sh")
LOCAL_PACKAGE = re.compile(r"(?:^|[\s;&|(])(?:\./)?scripts/package\.sh")


def step_needs_gvisor(step, directory=None):
    """Why this step needs gVisor's pinned release, or None. `directory` is the job's or workflow's default working-directory."""
    command = run_command(step)
    if command is None:
        return None
    if INSTALLS.search(command):
        return "it runs install-gvisor.sh"
    if HOST_PACKAGE.search(command) or (working_directory(step) or directory) in ("DbDataHost", "./DbDataHost") and LOCAL_PACKAGE.search(command):
        return "it packages the host service, whose Linux zip carries gVisor's files"
    return None


def check_action(root):
    path = os.path.join(root, ACTION_FILE)
    if not os.path.exists(path):
        return [f"{ACTION_FILE}: missing"]
    text = read(path)
    problems = []
    for needle, why in (
        ("hashFiles('DbDataSandbox/src/DbDataSandbox/gvisor.pin')", "the cache key must contain the hash of the pin, or a changed pin could be served from an old cache"),
        ("install-gvisor.sh --archives", "the archive is fetched (hash-checked) by install-gvisor.sh --archives"),
        (VARIABLE + "=", f"it must export {VARIABLE} for the jobs' fetches"),
        ("actions/cache/save", "a miss must be saved"),
    ):
        if needle not in text:
            problems.append(f"{ACTION_FILE}: missing `{needle}`: {why}")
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
                why = step_needs_gvisor(step, directory)
                if why is None or cached or VARIABLE in step:
                    continue
                problems.append(f".github/workflows/{name}: job {job}, step {number}: {why}, but no step before it uses {CACHE_ACTION} "
                                f"(or sets {VARIABLE}); release downloads fail now and then")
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
    print("every job that needs gVisor's pinned release reads it from the cache")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
