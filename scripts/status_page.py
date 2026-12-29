#!/usr/bin/env python3
"""The status page: where every plan and subject stands, and how the backlog moves.

  python3 -I scripts/status_page.py [--root <checkout>] [--base dev] [--repo owner/name] [--days 7] [--no-retried] [--no-measures]
                                    [--time-limit <seconds>] [--out STATUS.md]

It reads the checkout at `--root` (its HEAD and its `planning/`) and writes Markdown that GitHub draws, with Mermaid charts:

  totals     the open tasks and proposed decisions of every subject, and how many tasks are in progress, ready, blocked or not started
  plans      for each plan of planning/plans/, its tasks counted by status
  subjects   for each subject, in the order of planning/README.md, its open tasks by status and its open proposed decisions
  trend      tasks opened and closed per day and the open tasks at the end of each day, from the first commit of planning/ to today
  measures   how the work goes: six weekly measures and the 14 days before and after each change of the working instructions
             (scripts/status_measures.py; the git history, and the GitHub API with `gh` and `--repo`; `--no-measures` leaves it out)
  CI         the open rows of docs/ci-failures.md, and how long `main` has gone without moving (the newest green tier 5 run on `test` of
             main's commit; the GitHub API with `gh` and `--repo`)
  retried    the tests retried in the last `--days` days, from the jobs' retry reports (scripts/promotion.py; needs `gh` and `--repo`)

A task's status is the one scripts/plan_status.py gives, with merged meaning named by a commit on `origin/<base>`, and "in progress" split in two:
"ready" when the head of its branch backup/<slug>-<n> has no wip file planning/wip/<SLUG>/<SLUG>-<n>.md (planning/ROLES.md, "The wip file"),
"in progress" when it has one. The counts are those of the files at HEAD; the trend reads every first-parent commit of HEAD that changed
planning/: a task is opened on the day its row first appears in a subject and closed on the day the row leaves it. The rows of the first commit of
planning/ are the backlog it started with, not tasks opened that day.

It prints how long each part took to stderr. With `--time-limit`, a run that goes past it stops with exit code 1 and an error naming the part
it was in, so a slow part fails the job by name before the job's own limit cancels it without a word.

CI runs it on `dev` (.github/workflows/status.yml), with `main` fetched, and commits the page to the branch `status`. Standard library only.
Design: docs/ci-lessons.md#the-status-page
"""
import argparse
import contextlib
import datetime
import os
import re
import signal
import subprocess
import sys
import time
import zipfile

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import check_ci_failures  # noqa: E402  (the list of open CI failures)
import check_plans  # noqa: E402  (the subject files, their task rows and proposed decisions)
import ci_failures  # noqa: E402  (when main last moved)
import plan_status  # noqa: E402  (the plans and the status of a task)
import promotion  # noqa: E402  (the retry reports)
import status_measures  # noqa: E402  (how the work goes)

COLUMNS = ("merged", "ready", "in progress", "blocked", "not started", "unknown")
UTC = datetime.timezone.utc


def cached(get):
    """`get` with its answers kept by path for the run."""
    answers = {}

    def read(path):
        if path not in answers:
            answers[path] = get(path)
        return answers[path]
    return read


class TimeLimit(Exception):
    """The run went past its --time-limit. Not one of the errors a part of the page catches and reports on the page."""


class Timer:
    """Names the part of the run that is going, prints how long each part took, and with a limit in seconds stops the run in the part it
    has reached: SIGALRM raises TimeLimit in the main thread, which ends a running git or gh command too (subprocess kills its child)."""

    def __init__(self, limit=None, log=None):
        self.limit, self.log, self.started, self.parts = limit, log or sys.stderr, time.monotonic(), []

    @contextlib.contextmanager
    def phase(self, name):
        self.parts.append(name)
        begun = time.monotonic()
        try:
            yield
        finally:
            print(f"status page: {' > '.join(self.parts)}: {time.monotonic() - begun:.1f} s", file=self.log, flush=True)
            self.parts.pop()

    def _expired(self, signum, frame):
        raise TimeLimit(f"the status page ran past its limit of {self.limit:g} s, in: {' > '.join(self.parts) or 'the start'}")

    def __enter__(self):
        if self.limit:
            self.previous = signal.signal(signal.SIGALRM, self._expired)
            signal.setitimer(signal.ITIMER_REAL, self.limit)
        return self

    def __exit__(self, *exc):
        if self.limit:
            signal.setitimer(signal.ITIMER_REAL, 0)
            signal.signal(signal.SIGALRM, self.previous)
        return False


def git(root, *args, check=True):
    code, out = plan_status.git(root, *args)
    if check and code != 0:
        raise RuntimeError(f"git {' '.join(args)} failed in {root} (exit code {code})")
    return out


# ---- now: the files at HEAD ----

def index_order(root):
    """[(slug, status in the index)] of the subject rows of planning/README.md, in its order."""
    out = []
    with open(os.path.join(root, "planning", "README.md"), encoding="utf-8") as f:
        for line in f:
            if not line.startswith("|"):
                continue
            links = check_plans.INDEX_LINK.findall(line)
            if not links or "/" in links[0].replace("./", ""):
                continue
            cells = [c.strip() for c in line.strip().strip("|").split("|")]
            out.append((os.path.basename(links[0])[:-3], cells[3] if len(cells) > 3 else ""))
    return out


def subjects_now(root):
    """[(slug, index status, [task ids], [proposal ids])] of every subject at the checkout, in the index's order (a subject the index lacks last)."""
    planning = os.path.join(root, "planning")
    files = check_plans.subject_files(planning)
    slugs = {name[:-3] for name in files}
    tasks = check_plans.task_dependencies(planning, files)
    order = [(slug, status) for slug, status in index_order(root) if slug in slugs]
    order += [(slug, "") for slug in sorted(slugs - {s for s, _ in order})]
    out = []
    for slug, status in order:
        with open(os.path.join(planning, slug + ".md"), encoding="utf-8") as f:
            text = f.read()
        proposals = [f"{p}-P{n}" for p, n in check_plans.PROPOSAL_HEADING.findall(text) if check_plans.is_id_prefix(p, slugs)]
        out.append((slug, status, [i for i, (name, _) in tasks.items() if name == slug + ".md"], proposals))
    return out


def has_wip_file(root, remote, ident):
    slug, n = ident.rsplit("-", 1)
    code, _ = plan_status.git(root, "cat-file", "-e", f"refs/remotes/{remote}/backup/{slug.lower()}-{n}:planning/wip/{slug}/{ident}.md")
    return code == 0


def task_statuses(root, ids, base, remote="origin"):
    """{id: status} of the tasks: plan_status's status, with "in progress" split into "ready" and "in progress" by the branch's wip file."""
    rows, _ = plan_status.statuses(root, [(i, "") for i in ids], remote, base=base)
    out = {}
    for ident, _, status, _ in rows:
        if status == "in progress" and not has_wip_file(root, remote, ident):
            status = "ready"
        out[ident] = status
    return out


def plans_now(root):
    """[(name, outcome, [ids])] of the plans in planning/plans/, in the order the index lists them (the others after, by name)."""
    folder = os.path.join(root, plan_status.PLANS_DIR)
    if not os.path.isdir(folder):
        return []
    names = sorted(n[:-3] for n in os.listdir(folder) if n.endswith(".md"))
    with open(os.path.join(root, "planning", "README.md"), encoding="utf-8") as f:
        listed = [os.path.basename(t)[:-3] for t in re.findall(r"\]\((?:\./)?plans/([^)\s#]+\.md)\)", f.read())]
    ordered = [n for n in listed if n in names] + [n for n in names if n not in listed]
    out = []
    for name in ordered:
        with open(os.path.join(folder, name + ".md"), encoding="utf-8") as f:
            title, outcome, tasks, problems = plan_status.parse_plan(f.read())
        if not problems:
            out.append((name, outcome, [i for i, _ in tasks]))
    return out


# ---- the trend: the history of planning/ ----

class Blobs:
    """Reads blobs through one `git cat-file --batch`."""

    def __init__(self, root):
        env = {k: v for k, v in os.environ.items() if k not in plan_status.GIT_LOCATION}
        self.process = subprocess.Popen(["git", "-C", root, "cat-file", "--batch"], stdin=subprocess.PIPE, stdout=subprocess.PIPE, env=env)

    def read(self, sha):
        self.process.stdin.write(sha.encode() + b"\n")
        self.process.stdin.flush()
        header = self.process.stdout.readline().split()
        if len(header) < 3:
            raise RuntimeError(f"git cat-file could not read {sha}")
        data = self.process.stdout.read(int(header[2]))
        self.process.stdout.read(1)
        return data.decode("utf-8", errors="replace")

    def close(self):
        # Output is closed before the wait: a run stopped in the middle of a read leaves git with output nobody reads.
        self.process.stdin.close()
        self.process.stdout.close()
        self.process.wait()


def planning_commits(root, ref="HEAD"):
    """[(commit, committer time)] of the first-parent commits of ref that changed planning/, oldest first."""
    out = []
    for line in git(root, "log", "--first-parent", "--reverse", "--format=%H %ct", ref, "--", "planning/").splitlines():
        sha, stamp = line.split()
        out.append((sha, datetime.datetime.fromtimestamp(int(stamp), UTC)))
    return out


def subject_blobs(root, sha):
    """[(slug, blob)] of the subject files directly under planning/ at the commit."""
    files = []
    for line in git(root, "ls-tree", sha, "planning/").splitlines():
        meta, path = line.split("\t", 1)
        _, kind, blob = meta.split()
        name = path.split("/", 1)[1]
        if kind == "blob" and name.endswith(".md") and name not in check_plans.NOT_SUBJECTS:
            files.append((name[:-3], blob))
    return files


def fetch_missing(root, commits, blobs, remote="origin", path="planning"):
    """Fetches, in one request, the blobs of `blobs` that a partial clone lacks; returns how many. actions/checkout with sparse-checkout clones
    with --filter=blob:none, and reading each old file (or diffing a commit) would otherwise fetch it alone, one request per file or commit.
    The commits' trees at `path` ("" for the whole tree) are listed with --missing=print, which names a missing blob and does not fetch it."""
    if not blobs:
        return 0
    env = {k: v for k, v in os.environ.items() if k not in plan_status.GIT_LOCATION}
    trees = git(root, "rev-parse", *[f"{sha}:{path}" if path else f"{sha}^{{tree}}" for sha in commits]).split()
    listed = subprocess.run(["git", "-C", root, "rev-list", "--objects", "--missing=print", "--stdin"], input="\n".join(sorted(set(trees))) + "\n",
                            capture_output=True, text=True, env=env, check=True).stdout
    missing = sorted({line[1:].strip() for line in listed.splitlines() if line.startswith("?")} & set(blobs))
    if missing:
        subprocess.run(["git", "-C", root, "fetch", "--quiet", "--no-tags", "--no-write-fetch-head", "--recurse-submodules=no", "--filter=blob:none",
                        "--stdin", remote], input="\n".join(missing) + "\n", text=True, env=env, check=True)
    return len(missing)


def tasks_at(root, commits):
    """[(time, set of task ids)] for each commit: the task rows of the subject files under planning/ at that commit."""
    listing = [(when, subject_blobs(root, sha)) for sha, when in commits]
    fetch_missing(root, [sha for sha, _ in commits], {blob for _, files in listing for _, blob in files})
    blobs, parsed, out = Blobs(root), {}, []
    try:
        for when, files in listing:
            slugs = frozenset(slug for slug, _ in files)
            ids = set()
            for _, blob in files:
                key = (blob, slugs)
                if key not in parsed:
                    parsed[key] = frozenset(check_plans.text_task_dependencies(blobs.read(blob), slugs))
                ids |= parsed[key]
            out.append((when, ids))
    finally:
        blobs.close()
    return out


def daily(states, today):
    """[(date, opened, closed, open at the end of the day)] for each day from the first state's to `today`. A commit dated before the one
    before it counts on that one's day."""
    if not states:
        return []
    first = states[0][0].date()
    opened, closed, backlog = {}, {}, {}
    previous, day = states[0][1], first
    backlog[first] = len(previous)
    for when, ids in states[1:]:
        day = max(day, when.date())
        opened[day] = opened.get(day, 0) + len(ids - previous)
        closed[day] = closed.get(day, 0) + len(previous - ids)
        backlog[day] = len(ids)
        previous = ids
    out, current, d = [], backlog[first], first
    while d <= max(today, day):
        current = backlog.get(d, current)
        out.append((d, opened.get(d, 0), closed.get(d, 0), current))
        d += datetime.timedelta(days=1)
    return out


# ---- the page ----

def _link(repo, sha, rel, text):
    return f"[{text}](https://github.com/{repo}/blob/{sha}/{rel})" if repo else text


def _counts(statuses):
    statuses = list(statuses)
    return {c: sum(1 for s in statuses if s == c) for c in COLUMNS}


def mermaid_xy(title, labels, series, y_title):
    top = max([1] + [v for _, values in series for v in values])
    lines = ["```mermaid", "xychart-beta", f'    title "{title}"', "    x-axis [" + ", ".join(f'"{x}"' for x in labels) + "]",
             f'    y-axis "{y_title}" 0 --> {top}']
    lines += [f"    {kind} [" + ", ".join(str(v) for v in values) + "]" for kind, values in series]
    return lines + ["```"]


def trend_markdown(days):
    if not days:
        return ["No commit of HEAD changed planning/, so there is no trend."]
    labels = [d.strftime("%m-%d") for d, *_ in days]
    lines = [f"From {days[0][0].isoformat()}, the first commit of `planning/`, to {days[-1][0].isoformat()}: one point per day (UTC).", ""]
    lines += mermaid_xy("Tasks opened (bars) and closed (line) per day", labels,
                        [("bar", [o for _, o, _, _ in days]), ("line", [c for _, _, c, _ in days])], "Tasks")
    lines += [""] + mermaid_xy("Open tasks at the end of each day", labels, [("line", [b for *_, b in days])], "Open tasks")
    lines += ["", "<details><summary>The numbers</summary>", "", "| Day | Opened | Closed | Open at the end of the day |", "| --- | --- | --- | --- |"]
    lines += [f"| {d.isoformat()} | {o} | {c} | {b} |" for d, o, c, b in reversed(days)]
    return lines + ["", "</details>"]


def retried_section(repo, days, now, fetch=None, get=None):
    if not repo:
        return ["The tests retried are not listed: no repository was given (`--repo`)."]
    try:
        rows, count = (fetch or (lambda: promotion.retried_rows(repo, days, now, get=get or promotion.gh_json)))()
    except (subprocess.CalledProcessError, OSError, ValueError, KeyError, zipfile.BadZipFile) as error:
        print(f"::warning::the retry reports could not be read: {error}", file=sys.stderr)
        return [f"The retry reports could not be read: {promotion._cell(error, 300)}"]
    return promotion.retried_markdown(rows, count, days)[2:]


def _days(delta):
    return f"{delta.total_seconds() / 86400:.1f} days"


def ci_section(root, now, repo="", get=None, remote="origin"):
    """(the Totals line, the lines of the section) on the open CI failures and on when `main` last moved."""
    lines, short = [], []
    try:
        with open(os.path.join(root, *check_ci_failures.DOC.split("/")), encoding="utf-8") as f:
            rows = check_ci_failures.rows(f.read())
    except OSError:
        rows = None
    if rows is None:
        lines.append(f"`{check_ci_failures.DOC}` is not in the checkout, so the open CI failures are not counted.")
    else:
        fixed = sum(1 for r in rows if r["fixed"])
        on_dev = sorted(r["date"] for r in rows if r["branch"] == "dev" and r["date"])
        head = git(root, "rev-parse", "HEAD").strip()
        count = f"{len(rows)} open CI failure{'' if len(rows) == 1 else 's'}"
        text = (f"{count} in {_link(repo, head, check_ci_failures.DOC, '`' + check_ci_failures.DOC + '`')}, "
                f"{fixed} of them with a fix merged and waiting for a green run.")
        if on_dev:
            first = datetime.datetime.strptime(on_dev[0], "%Y-%m-%d").replace(tzinfo=UTC)
            text += f" The oldest on `dev` was first seen on {on_dev[0]} ({_days(now - first)} ago)."
        lines.append(text)
        short.append(f"{count}.")
    code, out = plan_status.git(root, "rev-parse", "--verify", "--quiet", f"refs/remotes/{remote}/main^{{commit}}")
    sha = out.strip()
    if code != 0 or not sha:
        lines.append(f"`{remote}/main` is not in the checkout, so when `main` last moved is not known.")
        return " ".join(short), lines
    moved = None
    if repo:
        try:
            moved = ci_failures.main_moved(status_measures.GitHub(repo, get=get or promotion.gh_json), sha)
        except (subprocess.CalledProcessError, OSError, ValueError, KeyError) as error:
            print(f"::warning::the tier 5 runs could not be read: {error}", file=sys.stderr)
    stamp = "%Y-%m-%d %H:%M UTC"
    if moved:
        lines.append(f"`main` last moved {moved.strftime(stamp)}, {_days(now - moved)} ago, to {sha[:10]} at the end of a green tier 5 run on `test`.")
        short.append(f"`main` has not moved for {_days(now - moved)}.")
    else:
        committed = datetime.datetime.fromtimestamp(int(git(root, "log", "-1", "--format=%ct", sha).strip()), UTC)
        lines.append(f"`main` is at {sha[:10]}, committed {committed.strftime(stamp)}, {_days(now - committed)} ago; "
                     + ("no green tier 5 run of it was found, so it moved at some time after that." if repo else
                        "the tier 5 runs are not read without `--repo`, so it moved at some time after that."))
        short.append(f"`main` has not moved for at most {_days(now - committed)}.")
    return " ".join(short), lines


def measures_section(root, now, repo, get=None, remote="origin", top=None, phase=status_measures.no_phase):
    blobs, cache = Blobs(root), {}

    def read(sha):
        if sha not in cache:
            cache[sha] = blobs.read(sha)
        return cache[sha]

    try:
        return status_measures.section(root, now, mermaid_xy, read,
                                       fetch=lambda commits, wanted, path="planning": fetch_missing(root, commits, wanted, remote, path),
                                       repo=repo, get=get, main_ref=f"refs/remotes/{remote}/main", top=top, phase=phase)
    finally:
        blobs.close()


def page(root, base="dev", remote="origin", repo="", days=7, now=None, retried=True, fetch_retried=None, measures=True, get_api=None,
         phase=status_measures.no_phase, ci=True):
    """The Markdown of the status page of the checkout at root. `phase(name)` is entered around each part (Timer.phase)."""
    now = now or datetime.datetime.now(UTC)
    # One cache of GitHub API answers for the whole page: the retried tests read the same pages of artifacts the measures read.
    get_api = get_api or cached(promotion.gh_json)
    with phase("subjects and task statuses"):
        sha = git(root, "rev-parse", "HEAD").strip()
        committed = datetime.datetime.fromtimestamp(int(git(root, "log", "-1", "--format=%ct", "HEAD").strip()), UTC)
        subjects = subjects_now(root)
        all_ids = [i for _, _, ids, _ in subjects for i in ids]
        status = task_statuses(root, all_ids, base, remote)
        plans = plans_now(root)
        plan_status_of = {}
        for _, _, ids in plans:
            plan_status_of.update(task_statuses(root, ids, base, remote))
        proposals = sum(len(p) for *_, p in subjects)
        totals = _counts(status.values())
    if ci:
        with phase("CI failures and main"):
            ci_short, ci_lines = ci_section(root, now, repo, get_api, remote)
    else:
        ci_short, ci_lines = "", ["Not read in this run."]
    top = []
    if measures:
        with phase("how the work goes"):
            measured = measures_section(root, now, repo, get_api, remote, top, phase)
    else:
        measured = ["Not read in this run."]

    stamp = "%Y-%m-%d %H:%M UTC"
    lines = ["# Status", "",
             f"Written {now.strftime(stamp)} from `{base}` at {f'[{sha[:10]}](https://github.com/{repo}/commit/{sha})' if repo else sha[:10]} "
             f"(committed {committed.strftime(stamp)}). It counts on `{base}`, which holds all planning: sessions commit planning to it, and the task "
             "branches merge into it. A task is merged when its row has left its subject and a "
             f"commit on `{base}` names it.",
             "",
             "Statuses: **merged**; **ready**, its branch `backup/<slug>-<n>` has no wip file left (waiting for the reviewer); **in progress**, its "
             "branch has one; **blocked**, a task it depends on is not merged; **not started**; **unknown**, in no subject and named by no commit.",
             "",
             "## Totals", "",
             f"{len(all_ids)} open tasks in {len(subjects)} subjects: {totals['ready']} ready, {totals['in progress']} in progress, "
             f"{totals['blocked']} blocked, {totals['not started']} not started. {proposals} open proposed decisions."
             + (f" {ci_short}" if ci_short else ""),
             *(["", *top] if top else []),
             "", "## CI of the integrated code", "",
             "The open rows of `docs/ci-failures.md` (the failed jobs of the push runs on `dev`, the tier 5 runs on `test`, the dependency "
             "pull requests and the Pin updates runs), and when the "
             "newest green tier 5 run moved `main`. While a failure on `dev` is more than a day old (a failed "
             "run of Pin updates excepted), or `main` has not moved for two days, "
             "workers merge only fixes (`docs/agent-workflow.md`, \"What CI runs for a branch\").", "", *[f"- {line}" for line in ci_lines],
             "", "## Plans", ""]
    if plans:
        lines += ["| Plan | Tasks | " + " | ".join(c.capitalize() for c in COLUMNS) + " |", "| --- | --- |" + " --- |" * len(COLUMNS)]
        for name, _, ids in plans:
            counts = _counts(plan_status_of[i] for i in ids)
            lines.append(f"| {_link(repo, sha, f'planning/plans/{name}.md', name)} | {len(ids)} | " + " | ".join(str(counts[c]) for c in COLUMNS) + " |")
        lines += ["", "Each plan's tasks: `python3 -I scripts/plan_status.py <NAME> --base " + base + "`, where ready counts as in progress."]
    else:
        lines.append("No plan in `planning/plans/`.")
    lines += ["", "## Subjects", "", "In the order of the index. Open tasks are the rows of the subject's task table.", "",
              "| Subject | Index status | Open tasks | Ready | In progress | Blocked | Not started | Open proposals |",
              "| --- | --- | --- | --- | --- | --- | --- | --- |"]
    for slug, index_status, ids, props in subjects:
        counts = _counts(status[i] for i in ids)
        lines.append(f"| {_link(repo, sha, f'planning/{slug}.md', slug)} | {index_status} | {len(ids)} | {counts['ready']} | "
                     f"{counts['in progress']} | {counts['blocked']} | {counts['not started']} | {len(props)} |")
    lines.append(f"| **Total** | | **{len(all_ids)}** | **{totals['ready']}** | **{totals['in progress']}** | **{totals['blocked']}** | "
                 f"**{totals['not started']}** | **{proposals}** |")
    lines += ["", "## Trend", "",
              "A task is opened on the day its row first appears in a subject and closed on the day it leaves it (merged, moved to another subject "
              "under a new id, or dropped). The rows of the first commit of `planning/` are the backlog it started with. Read from the first-parent "
              f"history of `{base}`, by the day each commit landed.", ""]
    with phase("trend"):
        lines += trend_markdown(daily(tasks_at(root, planning_commits(root)), now.date()))
    lines += ["", "## How the work goes", ""] + measured
    lines += ["", f"## Tests retried in the last {days} days", ""]
    if retried:
        with phase("tests retried"):
            lines += retried_section(repo, days, now, fetch_retried, get_api)
    else:
        lines.append("Not read in this run.")
    return "\n".join(lines) + "\n"


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("--root", default=os.path.abspath(os.path.join(os.path.dirname(os.path.abspath(__file__)), "..")))
    parser.add_argument("--base", default="dev", help="the branch a task's commit must be on to count as merged (origin/<base>)")
    parser.add_argument("--repo", default=os.environ.get("GITHUB_REPOSITORY", ""), help="owner/name: links, and the retry reports")
    parser.add_argument("--days", type=int, default=7)
    parser.add_argument("--no-retried", action="store_true", help="do not read the retry reports")
    parser.add_argument("--no-measures", action="store_true", help="leave out the section How the work goes")
    parser.add_argument("--time-limit", type=float, help="seconds: past them, stop with an error naming the part the run was in")
    parser.add_argument("--out", help="the file to write (default: print)")
    args = parser.parse_args(argv)
    try:
        with Timer(args.time_limit) as timer:
            text = page(os.path.abspath(args.root), base=args.base, repo=args.repo, days=args.days, retried=not args.no_retried,
                        measures=not args.no_measures, phase=timer.phase)
    except TimeLimit as error:
        print(f"::error::{error}. Find what that part does that takes long (docs/ci-lessons.md, \"The status page\").", file=sys.stderr)
        return 1
    if args.out:
        with open(args.out, "w", encoding="utf-8") as f:
            f.write(text)
    else:
        sys.stdout.write(text)
    return 0


if __name__ == "__main__":
    sys.exit(main())
