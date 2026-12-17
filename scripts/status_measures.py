"""How the work goes: six weekly measures for the status page, and the 14 days before and after each change of the working instructions.

scripts/status_page.py calls `section(...)`; nothing here is a command of its own. Every number comes from the git history of the checkout and
from the GitHub REST API (`gh api`), never from anything a person fills in:

  origin     each new task row, by the commit that added it to a subject file: the owner (the message holds one of the owner's markers that
             scripts/check_plans.py reads, "(approved by the owner)" or "answered by the owner"), a follow-up of a task (the message starts with
             another task's id), new work (the message starts with "Planning:", a subject's slug and a colon, or the row's own id), unknown
  rework     each answered proposal (a commit "<ids>: answered by the owner: <answer>"): confirmed when the answer says confirmed, as built,
             agreed or as it is, or names the option the proposal said was built; changed when it names another option or says something else;
             unknown when it gives no answer, or names an option and the proposal's built option cannot be read
  reviews    each pull request of a branch work/* (the reviewer's batches): hours from the first commit of its branch to the merge, the CI rounds
             it took (the head commits CI ran on for the pull request, plus the reruns; API), the tasks it brought
  promotion  each promotion run that moved main (API): hours from the oldest pull request merge into dev it brought to the run's end; the
             promotion runs that failed. `dev` was named `next` before, and tier 3 ran on `next` then; both names count (INTEGRATION and
             PROMOTED_FROM below)
  lead time  each task (the commits whose message starts with its id): days from its first commit to the moment main held it (the merge of a
             pull request into main, or the promotion run that brought a merge into dev; API)
  flakes     the flaky tests: each entry added to docs/ci-flakes.md (found), each entry whose Fix cell first says "fix merged" (fixed, with
             the days to the fix from its First seen date, or from the commit that added it when that is earlier), the entries open at the
             end of each week; the commits whose message holds "Flaky test:" and the lines they changed; the CI jobs that retried a test (the
             retry-report-* artifacts the API still holds; a job that retried nothing uploads none) and the reruns of the review pull requests'
             runs (the reviewer reruns a job only when its failure matches an entry of docs/ci-flakes.md)

Design: docs/ci-lessons.md#how-the-work-goes
"""
import concurrent.futures
import contextlib
import datetime
import re
import statistics
import subprocess
import threading
import urllib.parse
import zipfile

import check_plans
import plan_status
import promotion

UTC = datetime.timezone.utc
WINDOW = datetime.timedelta(days=14)
# How far back the retry reports are listed. The API lists every artifact of the repository, newest first, and filters by exact name only, so
# reading back to the first commit of planning/ paged through all of them (over 3000); the weeks before this show –.
RETRY_DAYS = datetime.timedelta(days=28)
INSTRUCTION_PATHS = ("CLAUDE.md", "planning/ROLES.md", ".claude/agents/")
ORIGINS = ("owner", "follow-up", "new work", "unknown")
VERDICTS = ("confirmed", "changed", "unknown")
API_ERRORS = (subprocess.CalledProcessError, OSError, ValueError, KeyError, TypeError, zipfile.BadZipFile)

ANSWERED = re.compile(r"(?<!not )answered by the owner", re.I)
# A commit that adds a task row the owner asked for carries one of these (check_plans.OWNER_MARKERS); "not answered by the owner" is not one.
OWNER = re.compile("|".join(r"(?<!not )" + re.escape(m) for m in check_plans.OWNER_MARKERS), re.I)
FLAKES_FILE = "docs/ci-flakes.md"
FLAKY_COMMIT = "Flaky test:"
FIX_MERGED = re.compile(r"^\s*fix merged\b", re.I)
TASK_ID = re.compile(r"\b([A-Z][A-Z0-9]*)-(\d+)\b")
LEADING_TASK = re.compile(r"^([A-Z][A-Z0-9]*-\d+)\b")
SLUG_PREFIX = re.compile(r"^([A-Z][A-Z0-9]*):")
PROPOSAL_REF = re.compile(r"\b(?:([A-Z][A-Z0-9]*)-)?P(\d+)\b")
CONFIRMED = re.compile(r"\bconfirm|\bfine\b|\bas built\b|\bagreed?\b|\bas (?:it )?is\b|\bkeep (?:it |them )?as\b", re.I)
AS_RECOMMENDED = re.compile(r"\brecommend|\bas (?:you )?proposed\b", re.I)
NAMED_OPTION = re.compile(r"\boption\s+\(?([0-9]+|[A-Za-z])\b", re.I)
BARE_OPTION = re.compile(r"^[\s\"'(]*([0-9]+|[A-Da-d])\)?(?=[\s,.;:\"')]|$)")
OPTION_LINE = re.compile(r"^\s*(?:\*\*)?(?:Option\s+)?\(?([0-9]+|[A-Za-z])[.):](?:\*\*)?\s+(.*)$", re.I)
BUILT = re.compile(r"\bas built\b|\(the default\)|\bthe default\b|\bis built\b|\(built\)", re.I)
RECOMMENDATION = re.compile(r"\*\*Recommendation\.?\*\*:?\s*(?:Option\s+)?\(?([0-9]+|[A-Za-z])\b", re.I)
PR_MERGE = re.compile(r"^Merge pull request #(\d+) from [^/\s]+/(\S+)")


def git(root, *args):
    code, out = plan_status.git(root, *args)
    if code != 0:
        raise RuntimeError(f"git {' '.join(args)} failed in {root} (exit code {code})")
    return out


def stamp(seconds):
    return datetime.datetime.fromtimestamp(int(seconds), UTC)


def monday(when):
    day = when.date() if isinstance(when, datetime.datetime) else when
    return day - datetime.timedelta(days=day.weekday())


# ---- git: the commits and the planning changes ----

class Commit:
    __slots__ = ("sha", "parents", "time", "authored", "subject")

    def __init__(self, sha, parents, time, authored, subject):
        self.sha, self.parents, self.time, self.authored, self.subject = sha, parents, time, authored, subject


def commits(root, *refs):
    """{sha: Commit} of every commit reachable from the refs, from one `git log`."""
    out = {}
    for record in git(root, "log", "--format=%H%x1f%P%x1f%ct%x1f%at%x1f%s%x1e", *refs).split("\x1e"):
        record = record.strip("\n")
        if not record:
            continue
        sha, parents, ct, at, subject = record.split("\x1f", 4)
        out[sha] = Commit(sha, parents.split(), stamp(ct), stamp(at), subject)
    return out


def planning_changes(root, ref):
    """[(sha, time, message, [(path, old blob, new blob)])] of the commits reachable from ref, merges left out, that changed a subject file
    directly under planning/, oldest first. A merge is left out because its rows were added by the commits it merges."""
    out = []
    text = git(root, "log", "--no-merges", "--topo-order", "--reverse", "--raw", "--no-renames", "--no-abbrev",
               "--format=%x1e%H%x1f%ct%x1f%B%x1f", ref, "--", "planning/")
    for record in text.split("\x1e")[1:]:
        sha, ct, message, raw = record.split("\x1f", 3)
        files = []
        for line in raw.splitlines():
            if not line.startswith(":"):
                continue
            meta, path = line.split("\t", 1)
            _, _, old, new, _ = meta.split()
            name = path[len("planning/"):] if path.startswith("planning/") else ""
            if name.endswith(".md") and "/" not in name and name not in check_plans.NOT_SUBJECTS:
                files.append((name[:-3], None if set(old) == {"0"} else old, None if set(new) == {"0"} else new))
        if files:
            out.append((sha, stamp(ct), message.strip(), files))
    return out


def rows_of(text, slug):
    """{task id: row line} of the task rows of one subject's text."""
    out = {}
    for line in text.splitlines():
        row = check_plans.TASK_ROW.match(line + "\n")
        if row and (row.group(1) == slug or check_plans.is_id_prefix(row.group(1), {slug})):
            out[f"{row.group(1)}-{row.group(2)}"] = line
    return out


def proposal_sections(text):
    """{proposal id: its section's text} of one subject's text."""
    out, heads = {}, list(re.finditer(r"^(#{2,6})\s+([A-Z][A-Z0-9]*-P\d+)\b.*$", text, re.M))
    for head in heads:
        end = len(text)
        for later in re.finditer(r"^#{1,6}\s", text[head.end():], re.M):
            end = head.end() + later.start()
            break
        out.setdefault(head.group(2), text[head.start():end])
    return out


# ---- (1) where each new task row comes from ----

def classify(message, slug, ident, row):
    """The origin of a task row added by a commit with this message."""
    subject = message.splitlines()[0] if message else ""
    if OWNER.search(message):
        return "owner"
    lead = LEADING_TASK.match(subject)
    if lead and lead.group(1) != ident:
        return "follow-up"
    if lead:
        return "new work"
    if subject.startswith("Planning:") or SLUG_PREFIX.match(subject):
        return "new work"
    return "unknown"


def new_rows(changes, read):
    """([(time, origin, id, sha)] of every task row the first time it appears, backlog count). The rows of the first commit that wrote a
    subject file are the backlog planning/ started with, not new rows."""
    seen, out, backlog = set(), [], 0
    for index, (sha, when, message, files) in enumerate(changes):
        for slug, old, new in files:
            if not new:
                continue
            before = set(rows_of(read(old), slug)) if old else set()
            for ident, row in rows_of(read(new), slug).items():
                if ident in seen or ident in before:
                    seen.add(ident)
                    continue
                seen.add(ident)
                if index == 0:
                    backlog += 1
                else:
                    out.append((when, classify(message, slug, ident, row), ident, sha))
    return out, backlog


# ---- (2) answered proposals: what was built, or something else ----

def proposal_ids(text, known=None):
    """The proposal ids a commit's message names before "answered by the owner": full ids, short P<n> after one, and ranges "X-P5 to P9"
    (a range keeps only the ids in `known`, the proposals of the subject files the commit changed, when it has any)."""
    head = ANSWERED.split(text, 1)[0]
    refs, slug = [], None
    for m in PROPOSAL_REF.finditer(head):
        slug = m.group(1) or slug
        if slug:
            refs.append((slug, int(m.group(2)), m.start(), m.end()))
    out = []
    for i, (slug, n, _, end) in enumerate(refs):
        out.append(f"{slug}-P{n}")
        if i + 1 < len(refs) and re.match(r"\s+to\s+$", head[end:refs[i + 1][2]]) and refs[i + 1][0] == slug:
            for k in range(n + 1, refs[i + 1][1]):
                ident = f"{slug}-P{k}"
                if not known or ident in known:
                    out.append(ident)
    return list(dict.fromkeys(out))


STARTS_WITH_PROPOSAL = re.compile(r"(?:\n\s*-\s+|\n\s*(?=(?:[A-Z][A-Z0-9]*-)?P\d+\b)|(?<=\.)\s+(?=(?:[A-Z][A-Z0-9]*-)?P\d+\b))")
TRAILER = re.compile(r"^(?:Co-Authored-By|Claude-Session|Signed-off-by):.*$", re.M | re.I)


def segments(answer):
    """The answer split at each semicolon outside parentheses, at each bullet, and where a line or sentence starts with a proposal id."""
    out = []
    for part in STARTS_WITH_PROPOSAL.split(TRAILER.sub("", answer)):
        depth, current = 0, ""
        for ch in part:
            depth += ch == "("
            depth -= ch == ")" and depth > 0
            if ch == ";" and depth == 0:
                out.append(current)
                current = ""
            else:
                current += ch
        out.append(current)
    return [" ".join(p.split()) for p in out if p.strip()]


def built_option(section):
    """(the option the proposal says is built, the recommended option), each None when the text does not say."""
    built = None
    for line in section.splitlines():
        m = OPTION_LINE.match(line)
        if m and BUILT.search(m.group(2)) and built is None:
            built = m.group(1).lower()
    rec = RECOMMENDATION.search(section)
    return built, rec.group(1).lower() if rec else None


QUOTED = re.compile(r"[\"\u201c]([^\"\u201d]+)[\"\u201d]")


def verdict(text, section):
    """confirmed, changed or unknown: the answer text against the proposal's section (empty when it was not found). The owner's own words
    are the first quoted text when there is one."""
    plain = re.sub(r"^.*?\banswered by the owner\b", "", PROPOSAL_REF.sub("", text), flags=re.I).strip(" :,.\"'-")
    quoted = QUOTED.search(plain)
    plain = (quoted.group(1) if quoted else plain).strip(" :,.\"'-")
    if not re.search(r"[A-Za-z0-9]", plain):
        return "unknown"
    built, recommended = built_option(section) if section else (None, None)
    named = NAMED_OPTION.search(plain) or BARE_OPTION.match(plain)
    option = named.group(1).lower() if named else (recommended if AS_RECOMMENDED.search(plain) or re.match(r"^\W*yes\b", plain, re.I) else None)
    if option and built:
        return "confirmed" if option == built else "changed"
    if CONFIRMED.search(plain):
        return "confirmed"
    if option or AS_RECOMMENDED.search(plain) or re.match(r"^\W*yes\b", plain, re.I):
        return "unknown"
    return "changed"


def bodies(root, shas):
    """{sha: the body of its message} of the commits."""
    out = {}
    if shas:
        for record in git(root, "log", "--no-walk=unsorted", "--format=%x1e%H%x1f%b", *shas).split("\x1e")[1:]:
            sha, body = record.split("\x1f", 1)
            out[sha] = body
    return out


def answered(graph, changes, read, root):
    """[(time, verdict, proposal id, sha)] of each proposal the first time a commit answers it. The answer is the subject's text after
    "answered by the owner"; when the subject has none, the message's body, read part by part."""
    olds = {sha: files for sha, _, _, files in changes}
    candidates = [c for c in graph.values() if len(c.parents) == 1 and ANSWERED.search(c.subject)]
    body = bodies(root, [c.sha for c in candidates if not ANSWERED.split(c.subject, 1)[1].strip(" :.")])
    out, seen = [], set()
    for c in sorted(candidates, key=lambda c: c.time):
        sections = {}
        for slug, old, _ in olds.get(c.sha, []):
            if old:
                sections.update(proposal_sections(read(old)))
        ids = proposal_ids(c.subject, set(sections))
        if not ids:
            continue
        answer = ANSWERED.split(c.subject, 1)[1].lstrip(" :")
        if c.sha in body:
            answer = body[c.sha]
        parts = segments(answer)
        named = {}
        for part in parts:
            head = part.split(":", 1)[0] if ":" in part else part
            for ident in ids:
                number = ident.rsplit("-P", 1)[1]
                ref = rf"(?<![A-Za-z0-9-])(?:{re.escape(ident)}|P{number})(?!\d)"
                # A part that starts with the proposal (before its first colon) answers it; one that names it further on, only when no part does.
                if re.search(ref, head):
                    if named.get(ident, (None, False))[1] is False:
                        named[ident] = (part, True)
                elif re.search(ref, part) and ident not in named:
                    named[ident] = (part, False)
        named = {k: v for k, (v, _) in named.items()}
        unnamed = next((p for p in parts if not PROPOSAL_REF.search(p)), "" if c.sha in body else answer)
        for ident in ids:
            if ident in seen:
                continue
            seen.add(ident)
            out.append((c.time, verdict(named.get(ident, unnamed), sections.get(ident, "")), ident, c.sha))
    return out


# ---- (3) to (5): pull requests, promotions and tasks ----

def task_slugs(changes):
    return {slug for _, _, _, files in changes for slug, _, _ in files}


def task_commits(graph, slugs):
    """{task id: [Commit]} of the non-merge commits whose message starts with the task id (more ids may follow before the colon)."""
    out = {}
    for c in graph.values():
        if len(c.parents) > 1 or not LEADING_TASK.match(c.subject):
            continue
        prefix = c.subject.split(":", 1)[0] if ":" in c.subject else LEADING_TASK.match(c.subject).group(1)
        for slug, n in TASK_ID.findall(prefix):
            if slug in slugs:
                out.setdefault(f"{slug}-{n}", []).append(c)
    return out


def ancestors(graph, sha):
    """The commits reachable from sha, itself included."""
    out, stack = set(), [sha]
    while stack:
        x = stack.pop()
        if x in out or x not in graph:
            continue
        out.add(x)
        stack.extend(graph[x].parents)
    return out


def pull_merges(root, graph, since):
    """[{number, branch, merge, merged, first, commits}] of the merges of pull requests since `since`, oldest first: the commits each brought
    (reachable from its second parent and not from its first) and the time of the first commit of its branch (the oldest first-parent commit of
    the branch it brought)."""
    out = []
    for c in sorted(graph.values(), key=lambda c: c.time):
        m = PR_MERGE.match(c.subject)
        if not m or len(c.parents) < 2 or c.time < since:
            continue
        brought = git(root, "rev-list", c.parents[1], "^" + c.parents[0]).split()
        branch = git(root, "rev-list", "--first-parent", c.parents[1], "^" + c.parents[0]).split()
        out.append({"number": int(m.group(1)), "branch": m.group(2), "merge": c.sha, "merged": c.time,
                    "first": graph[branch[-1]].time if branch and branch[-1] in graph else c.time, "commits": brought})
    return out


class GitHub:
    """`gh api` GET with a cache and a ceiling on the number of calls of one run."""

    def __init__(self, repo, get=None, limit=300):
        self.repo, self.get_json, self.limit, self.calls, self.cache = repo, get or promotion.gh_json, limit, 0, {}
        self.lock = threading.Lock()

    def get(self, path):
        with self.lock:
            if path in self.cache:
                return self.cache[path]
            if self.calls >= self.limit:
                raise ValueError(f"more than {self.limit} GitHub API calls in one run")
            self.calls += 1
        data = self.get_json(f"repos/{self.repo}/{path}")
        with self.lock:
            self.cache[path] = data
        return data

    def pages(self, path, key, stop=None):
        """The items of every page of a list (per_page=100), until a page is short or `stop(item)` holds for every item of a page."""
        out, page = [], 1
        while True:
            data = self.get(f"{path}{'&' if '?' in path else '?'}per_page=100&page={page}")
            items = (data.get(key) if isinstance(data, dict) else data) or []
            out += items
            if len(items) < 100 or (stop and all(stop(i) for i in items)):
                return out
            page += 1


def parse_time(text):
    return promotion.parse_time(text) if text else None


# The branch pull requests merge into, under its old name and its current one.
INTEGRATION = ("next", "dev")
# The branches tier 3 ran on and moved main from: `next` before the branch `test` existed, `test` since.
PROMOTED_FROM = ("next", "test")


def pulls_into(api, base, since):
    """{number} of the pull requests into `base` closed since `since`."""
    items = api.pages(f"pulls?state=closed&base={base}&sort=created&direction=desc", None,
                      stop=lambda p: parse_time(p.get("created_at")) < since - datetime.timedelta(days=30))
    return {p["number"] for p in items if p.get("merged_at")}


def promotion_runs(api, since):
    """[(run, created, ended)] of the Promotion runs on the branches of PROMOTED_FROM started by hand or by the schedule's dispatch, since
    `since`, oldest first."""
    out = []
    for branch in PROMOTED_FROM:
        runs = api.pages(f"actions/workflows/promotion.yml/runs?branch={branch}", "workflow_runs", stop=lambda r: parse_time(r["created_at"]) < since)
        out += [(r, parse_time(r["created_at"]), parse_time(r["updated_at"])) for r in runs
                if r.get("head_branch") == branch and r.get("event") == "workflow_dispatch" and r.get("status") == "completed"]
    return sorted(out, key=lambda x: x[1])


def ci_rounds(api, branch, start, end):
    """(rounds, reruns) of a pull request's branch between start and end: the rounds are each head commit CI ran on for the pull request,
    plus each rerun."""
    runs = api.pages(f"actions/runs?branch={urllib.parse.quote(branch, safe='')}&event=pull_request", "workflow_runs")
    attempts = {}
    for r in runs:
        when = parse_time(r["created_at"])
        if start - datetime.timedelta(hours=1) <= when <= end + datetime.timedelta(minutes=10):
            attempts[r["head_sha"]] = max(attempts.get(r["head_sha"], 1), int(r.get("run_attempt") or 1))
    reruns = sum(a - 1 for a in attempts.values())
    return len(attempts) + reruns, reruns


# ---- (6) flaky tests ----

def flake_rows(text):
    """{test cell: (first seen date or None, fix cell)} of the table of docs/ci-flakes.md."""
    out = {}
    for line in text.splitlines():
        if not line.startswith("| ") or line.startswith("| ---") or line.startswith("| Test |"):
            continue
        cells = [c.strip() for c in re.split(r"(?<!\\)\|", line.strip().strip("|"))]
        if len(cells) < 4:
            continue
        seen = None
        if re.fullmatch(r"\d{4}-\d{2}-\d{2}", cells[-2]):
            seen = datetime.datetime.strptime(cells[-2], "%Y-%m-%d").replace(tzinfo=UTC)
        out[cells[0]] = (seen, cells[-1])
    return out


def flake_events(root, ref, read, fetch=None):
    """[(time, kind, value)]: flake found (1), flake fixed (days open), flake span ((found, closed or None)) for each entry of
    docs/ci-flakes.md, from the commits of ref that changed it, oldest first. An entry closes when its fix merged or it left the file.
    `fetch(commits, blobs, path)` gets the file's old versions in one request when the checkout is a partial clone."""
    events, found, fixed, closed = [], {}, set(), {}
    text = git(root, "log", "--no-merges", "--topo-order", "--reverse", "--raw", "--no-renames", "--no-abbrev",
               "--format=%x1e%H%x1f%ct%x1f", ref, "--", FLAKES_FILE)
    versions = []
    for record in text.split("\x1e")[1:]:
        sha, ct, raw = record.split("\x1f", 2)
        blob = None
        for line in raw.splitlines():
            if line.startswith(":") and line.split("\t", 1)[1] == FLAKES_FILE:
                new = line.split("\t", 1)[0].split()[3]
                blob = None if set(new) == {"0"} else new
        versions.append((sha, stamp(ct), blob))
    if fetch:
        fetch([sha for sha, _, blob in versions if blob], {blob for _, _, blob in versions if blob}, path="")
    before = {}
    for _, when, blob in versions:
        rows = flake_rows(read(blob)) if blob else {}
        for test, (seen, fix) in rows.items():
            if test not in found:
                found[test] = (when, seen)
                events.append((when, "flake found", 1))
            if test not in fixed and FIX_MERGED.match(fix):
                fixed.add(test)
                start = min(t for t in found[test] if t is not None)
                events.append((when, "flake fixed", max(0.0, (when - start).total_seconds() / 86400)))
                closed.setdefault(test, when)
        for test in set(before) - set(rows):
            closed.setdefault(test, when)
        before = rows
    events += [(start, "flake span", (start, closed.get(test))) for test, (start, _) in found.items()]
    return events


def flaky_commits(root, ref, fetch=None):
    """[(time, "flaky commit", lines changed)] of the commits of ref, merges left out, whose message holds "Flaky test:".

    The commits are chosen by their message first, and only theirs are diffed: a diff needs the files' old and new contents, which a partial
    clone (the status page's checkout) fetches one commit at a time, so diffing every commit of the history took longer than the job's limit.
    `fetch(commits, blobs, path)` gets the chosen commits' files in one request."""
    shas = git(root, "log", "--no-merges", "--fixed-strings", f"--grep={FLAKY_COMMIT}", "--format=%H", ref).split()
    if not shas:
        return []
    if fetch:
        raw = git(root, "log", "--no-walk=unsorted", "--raw", "--no-renames", "--no-abbrev", "--format=%x1e%H %P", *shas)
        commits, blobs = set(), set()
        for record in raw.split("\x1e")[1:]:
            head, _, changes = record.partition("\n")
            commits.update(head.split()[:2])
            for line in changes.splitlines():
                if line.startswith(":"):
                    blobs.update(b for b in line.split("\t", 1)[0].split()[2:4] if set(b) != {"0"})
        fetch(sorted(commits), blobs, path="")
    out = []
    text = git(root, "log", "--no-walk=unsorted", "--numstat", "--format=%x1e%H%x1f%ct%x1f%B%x1f", *shas)
    for record in text.split("\x1e")[1:]:
        _, ct, message, stat = record.split("\x1f", 3)
        if FLAKY_COMMIT not in message:
            continue
        lines = 0
        for line in stat.splitlines():
            parts = line.split("\t")
            if len(parts) == 3:
                lines += sum(int(n) for n in parts[:2] if n.isdigit())
        out.append((stamp(ct), "flaky commit", lines))
    return out


def retried_jobs(api, since):
    """[(time, "retry", 1)] of the retry reports (artifacts retry-report-*) since `since`, and the time from which they are all counted (None
    when the API holds no artifact): the oldest artifact it holds, or `since` when it holds older ones. Weeks before that cannot be counted."""
    items = api.pages("actions/artifacts", "artifacts", stop=lambda a: parse_time(a["created_at"]) < since)
    times = [parse_time(a["created_at"]) for a in items]
    events = [(t, "retry", 1) for t, a in zip(times, items) if t >= since and a["name"].startswith(promotion.REPORT_PREFIX)]
    return events, (max(min(times), since) if times else None)


# ---- the events and their sums ----

def hours(delta):
    return delta.total_seconds() / 3600


def no_phase(name):
    """The default of `phase`: names nothing and times nothing."""
    return contextlib.nullcontext()


def collect(root, ref="HEAD", main_ref="refs/remotes/origin/main", api=None, since=None, read=None, fetch=None, phase=no_phase, now=None):
    """(events, notes): every event the measures count, as (time, kind, value) with kind row (origin), proposal (verdict), review
    ({hours, rounds, reruns, tasks}), promotion (wait hours), failed promotion, task (lead days), and the flaky tests' (flake_events,
    flaky_commits, retried_jobs); notes say what could not be read. `phase(name)` is entered around each part, so the caller can time it
    and name the part that runs too long."""
    with phase("history and planning changes"):
        graph, changes, graph_refs = history(root, ref, main_ref, fetch)
    with phase("task rows and answers"):
        events, notes = [], []
        rows, backlog = new_rows(changes, read)
        events += [(when, "row", origin) for when, origin, _, _ in rows]
        events += [(when, "proposal", v) for when, v, _, _ in answered(graph, changes, read, root)]
    with phase("flaky tests from git"):
        events += flake_events(root, ref, read, fetch) + flaky_commits(root, ref, fetch)
    with phase("pull requests, promotions and lead times (git and the GitHub API)"):
        return measured(root, ref, main_ref, api, since, graph, changes, graph_refs, events, notes, backlog, now or datetime.datetime.now(UTC))


def history(root, ref, main_ref, fetch):
    """(graph, planning changes, {ref name: sha}) of ref and main_ref, with the old planning files fetched in one request."""
    graph_refs = {}
    for name in (ref, main_ref):
        code, out = plan_status.git(root, "rev-parse", "--verify", "--quiet", name + "^{commit}")
        if code == 0:
            graph_refs[name] = out.strip()
    graph = commits(root, *graph_refs.values())
    changes = planning_changes(root, ref)
    if fetch:
        fetch([sha for sha, _, _, _ in changes] + [graph[sha].parents[0] for sha, _, _, files in changes if any(o for _, o, _ in files)],
              {b for _, _, _, files in changes for _, o, n in files for b in (o, n) if b})
    return graph, changes, graph_refs


def measured(root, ref, main_ref, api, since, graph, changes, graph_refs, events, notes, backlog, now):
    """The rest of collect: the review pull requests, the promotion runs and the lead times (git and the API)."""
    since = since or (changes[0][1] if changes else datetime.datetime.now(UTC))

    pulls = pull_merges(root, graph, since - WINDOW)
    reviews = [r for r in pulls if r["branch"].startswith("work/")]
    tasks = task_commits(graph, task_slugs(changes))
    task_of = {c.sha: ident for ident, cs in tasks.items() for c in cs}
    for r in reviews:
        r["tasks"] = len({task_of[s] for s in r["commits"] if s in task_of})
        r["rounds"] = r["reruns"] = None

    into_next, promotions, failed = None, [], []
    if api is None:
        notes.append("no repository was given (`--repo`)")
    else:
        try:
            into_next = set().union(*(pulls_into(api, base, since - WINDOW) for base in INTEGRATION))
            runs = promotion_runs(api, since - WINDOW)
            failed = [created for run, created, _ in runs if run.get("conclusion") == "failure"]
            promotions = sorted((ended, run["head_sha"]) for run, _, ended in runs if run.get("conclusion") == "success" and run["head_sha"] in graph)
            # Shut down without waiting for the calls not started: a run stopped at its time limit leaves at once.
            pool = concurrent.futures.ThreadPoolExecutor(max_workers=8)
            try:
                for r, (rounds, reruns) in zip(reviews, pool.map(lambda r: ci_rounds(api, r["branch"], r["first"], r["merged"]), reviews)):
                    r["rounds"], r["reruns"] = rounds, reruns
            finally:
                pool.shutdown(wait=False, cancel_futures=True)
            retries, oldest = retried_jobs(api, max(since - WINDOW, now - RETRY_DAYS))
            events += retries
            if oldest is not None:
                events.append((oldest, "retry start", 1))
        except API_ERRORS as error:
            notes.append(f"the GitHub API could not be read: {promotion._cell(error, 300)}")
            into_next, promotions, failed = None, [], []
            events = [e for e in events if e[1] not in ("retry", "retry start")]
            for r in reviews:
                r["rounds"] = r["reruns"] = None
    for r in reviews:
        events.append((r["merged"], "review", {"hours": hours(r["merged"] - r["first"]), "rounds": r["rounds"], "reruns": r["reruns"],
                                               "tasks": r["tasks"]}))
    events += [(when, "failed promotion", 1) for when in failed]

    if into_next is not None:
        on_main = set()
        if main_ref in graph_refs:
            on_main = ancestors(graph, graph_refs[main_ref])
        else:
            notes.append(f"`{main_ref}` is not in the checkout, so what reached main without a promotion is not counted")
        # The first promotion run that held each merge of a pull request into next, and what each run brought.
        held_by = [(ended, ancestors(graph, sha)) for ended, sha in promotions]
        brought, first_promoted = {}, {}
        for r in pulls:
            if r["number"] in into_next:
                ended = next((e for e, held in held_by if r["merge"] in held), None)
                first_promoted[r["merge"]] = ended
                if ended is not None:
                    brought.setdefault(ended, []).append(r["merged"])
        for ended, _ in promotions[1:]:
            if brought.get(ended):
                events.append((ended, "promotion", hours(ended - min(brought[ended]))))
        pull_of = {}
        for r in pulls:
            for sha in r["commits"]:
                pull_of.setdefault(sha, r)

        def on_main_at(c):
            r = pull_of.get(c.sha)
            if r is None:
                return c.time if c.sha in on_main else None
            return first_promoted.get(r["merge"]) if r["number"] in into_next else r["merged"]

        for ident, cs in tasks.items():
            landed = sorted(((t, c) for c in cs for t in [on_main_at(c)] if t), key=lambda x: x[0])
            if not landed:
                continue
            first_landing = landed[0][0]
            start = min(c.authored for c in cs if c.authored <= first_landing)
            events.append((first_landing, "task", max(0.0, hours(first_landing - start) / 24)))
    if not promotions and into_next is not None:
        notes.append("no Promotion run moved main in this period")
    return events, notes, backlog


def summary(events, start, end):
    """The numbers of the events from start (included) to end (excluded)."""
    inside = [(t, k, v) for t, k, v in events if start <= t < end]

    def of(kind):
        return [v for _, k, v in inside if k == kind]

    rows, props, reviews = of("row"), of("proposal"), of("review")
    rounds = [r["rounds"] for r in reviews if r["rounds"] is not None]
    reruns = [r["reruns"] for r in reviews if r["reruns"] is not None]
    retry_start = [t for t, k, _ in events if k == "retry start"]
    spans = [v for _, k, v in events if k == "flake span"]
    fixed = of("flake fixed")
    origin = {o: sum(1 for r in rows if r == o) for o in ORIGINS}
    verdicts = {v: sum(1 for p in props if p == v) for v in VERDICTS}
    decided = verdicts["confirmed"] + verdicts["changed"]
    return {
        "rows": len(rows), **{f"origin {o}": n for o, n in origin.items()},
        "follow-up share": (origin["owner"] + origin["follow-up"]) / len(rows) if rows else None,
        "proposals": len(props), **verdicts, "rework": verdicts["changed"] / decided if decided else None,
        "reviews": len(reviews), "review hours": statistics.median(r["hours"] for r in reviews) if reviews else None,
        "rounds": float(statistics.mean(rounds)) if rounds else None,
        "tasks per review": float(statistics.mean(r["tasks"] for r in reviews)) if reviews else None,
        "promotions": len(of("promotion")), "wait hours": statistics.median(of("promotion")) if of("promotion") else None,
        "failed promotions": len(of("failed promotion")),
        "tasks": len(of("task")), "lead days": statistics.median(of("task")) if of("task") else None,
        "flakes found": len(of("flake found")), "flakes fixed": len(fixed), "days open": statistics.median(fixed) if fixed else None,
        "flakes open": sum(1 for s, e in spans if s < end and (e is None or e >= end)),
        "flaky commits": len(of("flaky commit")), "flaky lines": sum(of("flaky commit")),
        "retried jobs": len(of("retry")) if retry_start and end > retry_start[0] else None,
        "reruns": sum(reruns) if reruns or not reviews else None,
    }


def weeks(events, first, now):
    """[(monday, summary)] for each week from the week of `first` to the week of `now`."""
    out, day = [], monday(first)
    while day <= monday(now):
        start = datetime.datetime.combine(day, datetime.time(), UTC)
        out.append((day, summary(events, start, start + datetime.timedelta(days=7))))
        day += datetime.timedelta(days=7)
    return out


def instruction_commits(root, ref, since):
    """[(sha, time, subject)] of the non-merge commits since `since` that changed CLAUDE.md, planning/ROLES.md or .claude/agents/*.md, newest first."""
    out = []
    for line in git(root, "log", "--no-merges", "--format=%H%x1f%ct%x1f%s", ref, "--", *INSTRUCTION_PATHS).splitlines():
        sha, ct, subject = line.split("\x1f", 2)
        if stamp(ct) >= since:
            out.append((sha, stamp(ct), subject))
    return out


# ---- the Markdown ----

def fmt(value, digits=1, percent=False):
    if value is None:
        return "–"
    if percent:
        return f"{round(value * 100)}%"
    return str(value) if isinstance(value, int) else f"{value:.{digits}f}"


def chart(mermaid_xy, title, labels, series, y_title):
    return mermaid_xy(title, labels, [(kind, [round(v or 0, 1) if isinstance(v, float) else (v or 0) for v in values]) for kind, values in series],
                      y_title)


COMPARED = (
    ("New task rows", "rows", {}),
    ("Of them follow-ups (owner, task)", "follow-up share", {"percent": True}),
    ("Proposals answered", "proposals", {}),
    ("Answered otherwise than built", "rework", {"percent": True}),
    ("Review pull requests", "reviews", {}),
    ("Hours from first push to merge (median)", "review hours", {}),
    ("CI rounds per review (mean)", "rounds", {}),
    ("Tasks per review (mean)", "tasks per review", {}),
    ("Hours a merge into dev waits for main (median)", "wait hours", {}),
    ("Promotion runs that failed", "failed promotions", {}),
    ("Tasks on main", "tasks", {}),
    ("Lead time in days (median)", "lead days", {}),
    ("Flaky tests found", "flakes found", {}),
    ("Flaky tests fixed", "flakes fixed", {}),
    ("Lines changed by Flaky test: commits", "flaky lines", {}),
    ("CI jobs that retried a test", "retried jobs", {}),
)


def headline(events, now):
    """One line for the top of the status page: the new task rows of this week and of the week before, by origin."""
    this = datetime.datetime.combine(monday(now), datetime.time(), UTC)
    out = []
    for name, start in (("this week", this), ("last week", this - datetime.timedelta(days=7))):
        s = summary(events, start, start + datetime.timedelta(days=7))
        out.append(f"{name} {s['rows']} (" + ", ".join(f"{o} {s[f'origin {o}']}" for o in ORIGINS) + ")")
    return f"New task rows, by where they come from: {'; '.join(out)}. Weeks start on Monday, UTC; \"How the work goes\" has every week."


def markdown(events, notes, backlog, marked, first, now, mermaid_xy, repo=""):
    table = weeks(events, first, now)
    labels = [d.strftime("%m-%d") for d, _ in table]
    api_note = ("; ".join(notes) + ".") if notes else ""
    lines = [f"Weekly, from the week of {monday(first).isoformat()} (weeks start on Monday, UTC), from the git history of `dev` and the GitHub API. "
             "Nothing here is filled in by hand. How each number is read: `scripts/status_measures.py`.", ""]
    if api_note:
        lines += [f"Not read in this run: {api_note} The numbers that need the API show –.", ""]

    def col(key, **kw):
        return [s[key] for _, s in table]

    # (1)
    lines += ["### Where new task rows come from", "",
              "Each task row the first time it appears in a subject, by the commit that added it: **owner**, the message holds the owner's marker "
              "(\"(approved by the owner)\" or \"answered by the owner\"); **follow-up**, the message starts with another task's id; **new work**, a "
              "`Planning:` commit, one that starts with a subject's slug, or one that starts with the row's own id; **unknown**, anything else. "
              f"The {backlog} rows of the first commit of `planning/` are the backlog it started with.", ""]
    lines += chart(mermaid_xy, "New task rows (bars) and follow-ups among them (line)", labels,
                   [("bar", col("rows")), ("line", [s["origin owner"] + s["origin follow-up"] for _, s in table])], "Rows")
    lines += ["", "| Week | New rows | Owner | Follow-up | New work | Unknown |", "| --- | --- | --- | --- | --- | --- |"]
    lines += [f"| {d.isoformat()} | {s['rows']} | " + " | ".join(str(s[f'origin {o}']) for o in ORIGINS) + " |" for d, s in reversed(table)]
    # (2)
    lines += ["", "### Answers that changed what was built", "",
              "Each proposal an owner's answer names (a commit \"<ids>: answered by the owner: <answer>\"), the first time: **confirmed** when the "
              "answer says confirmed, as built, agreed or as it is, or names the option the proposal said was built; **changed** when it names "
              "another option or says something else; **unknown** when the commit gives no answer, or names an option and the proposal's built "
              "option cannot be read. The rate is changed against confirmed and changed.", ""]
    lines += chart(mermaid_xy, "Proposals answered (bars) and changed (line)", labels, [("bar", col("proposals")), ("line", col("changed"))],
                   "Proposals")
    lines += ["", "| Week | Answered | Confirmed | Changed | Unknown | Rate changed |", "| --- | --- | --- | --- | --- | --- |"]
    lines += [f"| {d.isoformat()} | {s['proposals']} | {s['confirmed']} | {s['changed']} | {s['unknown']} | {fmt(s['rework'], percent=True)} |"
              for d, s in reversed(table)]
    # (3)
    lines += ["", "### Review pull requests", "",
              "Each merged pull request from a branch `work/*` (the reviewer's batches, into `dev` (named `next` before), and into `main` before it existed), in "
              "the week it merged: the hours from the first commit of its branch to the merge, the CI rounds it took (each head commit CI ran on "
              "for the pull request, plus each rerun; API) and the tasks it brought (the task ids that start its commits' messages).", ""]
    lines += chart(mermaid_xy, "Hours from a review branch's first commit to its merge (median)", labels, [("bar", col("review hours"))], "Hours")
    lines += ["", "| Week | Reviews | Hours to merge (median) | CI rounds (mean) | Tasks per review (mean) |", "| --- | --- | --- | --- | --- |"]
    lines += [f"| {d.isoformat()} | {s['reviews']} | {fmt(s['review hours'])} | {fmt(s['rounds'])} | {fmt(s['tasks per review'])} |"
              for d, s in reversed(table)]
    # (4)
    lines += ["", "### From dev to main", "",
              "Each Promotion run on `test` (on `next` before `test` existed) that moved `main` (API), in the week it ended: the hours from the "
              "oldest merge of a pull request into `dev` (named `next` before) it brought to the run's end. The first run of the period is left "
              "out, since what it brought is not known. Failed: the Promotion runs that ended in failure, in the week they started.", ""]
    lines += chart(mermaid_xy, "Hours a merge into dev waits for main (median)", labels, [("bar", col("wait hours"))], "Hours")
    lines += ["", "| Week | Promotions | Wait in hours (median) | Failed runs |", "| --- | --- | --- | --- |"]
    lines += [f"| {d.isoformat()} | {s['promotions']} | {fmt(s['wait hours'])} | {s['failed promotions']} |" for d, s in reversed(table)]
    # (5)
    lines += ["", "### Lead time of a task", "",
              "Each task, in the week `main` first held it: the days from the first commit whose message starts with its id to that moment (the "
              "merge of a pull request into `main`, or the Promotion run that brought a merge into `dev`; API).", ""]
    lines += chart(mermaid_xy, "Days from a task's first commit to main (median)", labels, [("bar", col("lead days"))], "Days")
    lines += ["", "| Week | Tasks on main | Lead time in days (median) |", "| --- | --- | --- |"]
    lines += [f"| {d.isoformat()} | {s['tasks']} | {fmt(s['lead days'])} |" for d, s in reversed(table)]
    # (6)
    lines += ["", "### Flaky tests", "",
              f"From `{FLAKES_FILE}`: **found**, the entries added; **fixed**, the entries whose Fix cell first says \"fix merged\", with the days "
              "from the entry's First seen date to that commit (median); **open**, the entries listed and not fixed at the end of the week. "
              f"**Commits** and **lines**: the commits whose message holds `{FLAKY_COMMIT}` and the lines they changed. **Retried jobs**: the CI "
              "jobs that retried a test (their retry reports; the API keeps them for a limited time, so older weeks show –). **Reruns**: the "
              "reruns of the review pull requests' runs, which the reviewer starts only for a failure that matches a known flake (API).", ""]
    lines += chart(mermaid_xy, "Flaky tests found (bars) and fixed (line)", labels, [("bar", col("flakes found")), ("line", col("flakes fixed"))],
                   "Tests")
    lines += ["", "| Week | Found | Fixed | Days open (median) | Open at the end | Commits | Lines | Retried jobs | Reruns |",
              "| --- | --- | --- | --- | --- | --- | --- | --- | --- |"]
    lines += [f"| {d.isoformat()} | {s['flakes found']} | {s['flakes fixed']} | {fmt(s['days open'])} | {s['flakes open']} | {s['flaky commits']} | "
              f"{s['flaky lines']} | {fmt(s['retried jobs'])} | {fmt(s['reruns'])} |" for d, s in reversed(table)]
    # Before and after
    lines += ["", "### Changes of the working instructions", "",
              "Each commit since the first week that changed `CLAUDE.md`, `planning/ROLES.md` or `.claude/agents/*.md`, with each measure for the 14 "
              "days before it and the 14 days after it (fewer when it is recent; the column says how many). Several changes close together share "
              "their days.", ""]
    if not marked:
        return lines + ["No commit changed them in this period."]

    def link(sha):
        return f"[{sha[:9]}](https://github.com/{repo}/commit/{sha})" if repo else sha[:9]

    def pair(sha, when):
        days = min(14, max(0, (now - when).days))
        return summary(events, when - WINDOW, when), summary(events, when, min(when + WINDOW, now + datetime.timedelta(seconds=1))), days

    sha, when, subject = marked[0]
    before, after, days = pair(sha, when)
    lines += [f"The newest, {link(sha)} on {when.strftime('%Y-%m-%d %H:%M')} UTC: {promotion._cell(subject, 120)}", "",
              f"| Measure | 14 days before | {days} days after |", "| --- | --- | --- |"]
    lines += [f"| {name} | {fmt(before[key], **kw)} | {fmt(after[key], **kw)} |" for name, key, kw in COMPARED]
    lines += ["", f"<details><summary>All {len(marked)} changes, newest first (before → after)</summary>", "",
              "| Commit | Day | Change | Days after | " + " | ".join(name for name, _, _ in COMPARED) + " |",
              "| --- | --- | --- | --- |" + " --- |" * len(COMPARED)]
    for sha, when, subject in marked:
        before, after, days = pair(sha, when)
        lines.append(f"| {link(sha)} | {when.strftime('%Y-%m-%d')} | {promotion._cell(subject, 80)} | {days} | "
                     + " | ".join(f"{fmt(before[key], **kw)} → {fmt(after[key], **kw)}" for _, key, kw in COMPARED) + " |")
    return lines + ["", "</details>"]


def section(root, now, mermaid_xy, read, fetch=None, repo="", get=None, ref="HEAD", main_ref="refs/remotes/origin/main", top=None,
            phase=no_phase):
    """The lines of the section "How the work goes". With a list `top`, the headline line for the top of the page is appended to it."""
    api = GitHub(repo, get) if repo else None
    events, notes, backlog = collect(root, ref, main_ref, api, read=read, fetch=fetch, phase=phase, now=now)
    if top is not None:
        top.append(headline(events, now))
    changes_first = git(root, "log", "--reverse", "--format=%ct", ref, "--", "planning/").split()
    if not changes_first:
        return ["No commit changed planning/, so there is nothing to measure."]
    first = stamp(changes_first[0])
    marked = instruction_commits(root, ref, first)
    lines = markdown(events, notes, backlog, marked, first, now, mermaid_xy, repo)
    if api is not None:
        lines += ["", f"GitHub API calls in this run: {api.calls}."]
    return lines
