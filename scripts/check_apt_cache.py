#!/usr/bin/env python3
"""Every CI image build and job installs its Debian and Ubuntu packages through the cache (docs/ci-lessons.md, "Package mirror outages").

The sibling of check_duckdb_cache.py and check_native_cache.py, for packages that apt installs. Ubuntu's and Debian's servers are unreachable now and
then, so no image build or job runs apt-get against them directly: scripts/apt-install.sh installs from a folder of saved packages
(.apt-archives/<name>) and falls back to the mirror with retries, and the action .github/actions/apt-cache keeps that folder in the Actions cache. This
fails when

  * a Dockerfile, a workflow's run step or a composite action's run step calls apt or apt-get to install, update or upgrade (comments aside),
  * a workflow's or a composite action's run step lets Playwright install packages (`playwright install --with-deps`, or `playwright install-deps`
    without `--dry-run`): Playwright runs apt-get against the mirror itself; .github/actions/playwright-chromium installs them through the cache,
  * a Dockerfile installs through apt-install.sh from .apt-archives/<name> but has no stage apt-archives that saves its packages with --fill,
  * a workflow job builds such a Dockerfile (docker build, a compose file, testenv.sh up with an engine built from it) and no earlier step of the job
    uses the apt-cache action for that Dockerfile, or
  * the action is not as the rule needs it: it builds the stage apt-archives, hashes apt-install.sh into its key, restores an older week and saves.

Run from anywhere: python3 scripts/check_apt_cache.py [root]
"""
import os
import re
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from check_duckdb_cache import DOCKER_COMMANDS, read, rel, split_job_steps, split_jobs, walk  # noqa: E402

CACHE_ACTION = "./.github/actions/apt-cache"
SCRIPT = "scripts/apt-install.sh"
APT_USE = re.compile(r"(?<![\w./-])apt(?:-get)?\s+(?:-\S+\s+)*(?:install|update|upgrade|dist-upgrade)\b")
PLAYWRIGHT_APT = re.compile(r"\bplaywright\s+(?:install\b[^\n]*\s--with-deps\b|install-deps\b(?![^\n]*\s--dry-run\b))")
PLAYWRIGHT_ACTION = "./.github/actions/playwright-chromium"
ARCHIVES = re.compile(r"apt-install\.sh\b[^\n]*--archives\s+\S*\.apt-archives/([\w.-]+)")
TESTENV_COMPOSE = "testenv/docker-compose.yml"


def is_dockerfile(name):
    return name == "Dockerfile" or name.startswith("Dockerfile.") and not name.endswith(".dockerignore")


def code_of_dockerfile(text):
    return "\n".join(line for line in text.splitlines() if not line.lstrip().startswith("#"))


def run_blocks(text):
    """The commands of every `run:` of a workflow or an action, comments removed."""
    blocks = []
    lines = text.split("\n")
    for i, line in enumerate(lines):
        m = re.match(r"^(\s*)(?:-\s*)?run:\s*(.*)$", line)
        if not m:
            continue
        indent = len(m.group(1))
        body = [m.group(2)]
        for following in lines[i + 1:]:
            if following.strip() and len(following) - len(following.lstrip()) <= indent:
                break
            body.append(following)
        blocks.append("\n".join(re.sub(r"(^|\s)#.*", "", b) for b in body))
    return blocks


def apt_dockerfiles(root):
    """{Dockerfile (relative): folder name under .apt-archives} for Dockerfiles that install through the saved packages."""
    found = {}
    for path in walk(root, is_dockerfile):
        m = ARCHIVES.search(code_of_dockerfile(read(path)))
        if m:
            found[rel(root, path)] = m.group(1)
    return found


def compose_builds(root, dockerfiles):
    """{compose file (relative): [Dockerfiles it builds]} and, for testenv, {profile: Dockerfile}."""
    files, profiles = {}, {}
    for path in walk(root, lambda n: n.endswith((".yml", ".yaml"))):
        r = rel(root, path)
        if r.startswith(".github/"):
            continue
        text = read(path)
        built = [d for d in dockerfiles if re.search(r"dockerfile:\s*" + re.escape(d) + r"\s*$", text, re.M)]
        if built:
            files[r] = built
        if r == TESTENV_COMPOSE:
            for block in re.split(r"(?m)^  (?=[A-Za-z0-9_-]+:\s*$)", text):
                names = re.search(r"profiles:\s*\[([^\]]*)\]", block)
                target = next((d for d in dockerfiles if re.search(r"dockerfile:\s*" + re.escape(d) + r"\s*$", block, re.M)), None)
                if names and target:
                    for p in names.group(1).split(","):
                        profiles[p.strip().strip("'\"")] = target
    return files, profiles


def built_by_step(step, dockerfiles, compose_files, profiles):
    """[(Dockerfile or 'matrix', why)] the step builds."""
    out = []
    uses = re.search(r"^\s*-?\s*uses:\s*(\S+)", step, re.M)
    if uses and uses.group(1).startswith("docker/build-push-action"):
        target = re.search(r"^\s*file:\s*(\S+)", step, re.M)
        if target and target.group(1) in dockerfiles:
            out.append((target.group(1), f"it builds {target.group(1)}"))
        return out
    for command in run_blocks(step):
        if DOCKER_COMMANDS.search(command):
            if "matrix.dockerfile" in command and dockerfiles:
                out.append(("matrix", "it builds a Dockerfile named by the matrix"))
            for d in dockerfiles:
                if re.search(r"-f\s+\"?" + re.escape(d) + r"\b", command):
                    out.append((d, f"it builds {d}"))
            for c, built in compose_files.items():
                if c in command:
                    out += [(d, f"it starts {c}, which builds {d}") for d in built]
        up = re.search(r"testenv\.sh\s+up\b([^\n;&|]*)", command)
        if up:
            engines = [e for e in up.group(1).split() if not e.startswith("$")]
            named = set(profiles) if not engines or "all" in engines else {e for e in engines if e in profiles}
            out += [(profiles[p], f"it starts the testenv engine {p}, built from {profiles[p]}") for p in sorted(named)]
    return out


def check_action(root):
    path = os.path.join(root, ".github/actions/apt-cache/action.yml")
    if not os.path.exists(path):
        return [".github/actions/apt-cache/action.yml: missing"]
    text = read(path)
    problems = []
    for needle, why in (
        ("--target apt-archives", "an image's packages are saved from its stage apt-archives"),
        ("apt-install.sh --fill", "a job's packages are saved by apt-install.sh --fill"),
        ("cat scripts/apt-install.sh", "the cache key must contain the install script, or a changed script could be served an old folder"),
        ("restore-keys:", "when the mirror is down, an older week's packages must be restored"),
        ("actions/cache/save", "a fill must be saved"),
    ):
        if needle not in text:
            problems.append(f".github/actions/apt-cache/action.yml: missing `{needle}`: {why}")
    return problems


def check(root):
    problems = check_action(root)
    dockerfiles = apt_dockerfiles(root)
    for path in walk(root, is_dockerfile):
        r = rel(root, path)
        code = code_of_dockerfile(read(path))
        if APT_USE.search(code):
            problems.append(f"{r}: calls apt directly; install with {SCRIPT} --archives /ctx/.apt-archives/<name> (a bind mount of the build context) "
                            "and save the packages in a stage apt-archives, so a mirror outage does not fail the build")
        if r in dockerfiles and not (re.search(r"(?im)^FROM\s+\S+\s+AS\s+apt-archives\s*$", code) and "apt-install.sh --fill" in code):
            problems.append(f"{r}: installs from .apt-archives/{dockerfiles[r]} but has no stage apt-archives that saves its packages "
                            f"({SCRIPT} --fill in a stage, copied into `FROM scratch AS apt-archives`)")
    compose_files, profiles = compose_builds(root, dockerfiles)
    github = os.path.join(root, ".github")
    for path in walk(github, lambda n: n.endswith((".yml", ".yaml"))) if os.path.isdir(github) else []:
        r = rel(root, path)
        if r.startswith(".github/actions/apt-cache/"):
            continue
        blocks = run_blocks(read(path))
        for block in blocks:
            if APT_USE.search(block):
                problems.append(f"{r}: a run step calls apt directly; use {CACHE_ACTION} with `packages:` (it installs from the saved packages, "
                                "then the mirror with retries)")
                break
        for block in blocks:
            if PLAYWRIGHT_APT.search(block):
                problems.append(f"{r}: a run step lets Playwright install packages (`--with-deps` or `install-deps`), which runs apt-get against "
                                f"the mirror; use {PLAYWRIGHT_ACTION} (Chromium's packages from the cache, then `playwright install chromium`)")
                break
    workflows = os.path.join(root, ".github", "workflows")
    if not os.path.isdir(workflows):
        return problems
    for name in sorted(os.listdir(workflows)):
        if not name.endswith((".yml", ".yaml")):
            continue
        _, jobs = split_jobs(read(os.path.join(workflows, name)))
        for job, job_text in sorted(jobs.items()):
            _, steps = split_job_steps(job_text)
            cached = set()
            for number, step in enumerate(steps, 1):
                uses = re.search(r"^\s*-?\s*uses:\s*(\S+)", step, re.M)
                if uses and uses.group(1) == CACHE_ACTION:
                    target = re.search(r"^\s*dockerfile:\s*(.+?)\s*$", step, re.M)
                    if target:
                        cached.add("matrix" if "matrix.dockerfile" in target.group(1) else target.group(1).strip("'\""))
                    continue
                for dockerfile, why in built_by_step(step, dockerfiles, compose_files, profiles):
                    if dockerfile in cached:
                        continue
                    problems.append(f".github/workflows/{name}: job {job}, step {number}: {why}, but no step before it uses {CACHE_ACTION} with "
                                    f"`dockerfile: {dockerfile if dockerfile != 'matrix' else '${{ matrix.dockerfile }}'}`; "
                                    "the image would install its packages from the mirror")
    return problems


def main(argv):
    root = os.path.abspath(argv[1]) if len(argv) > 1 else os.path.abspath(os.path.join(os.path.dirname(__file__), ".."))
    problems = check(root)
    for problem in problems:
        print(problem)
    if problems:
        print(f"{len(problems)} problem(s)")
        return 1
    print("every image build and job installs its packages through the cache")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
