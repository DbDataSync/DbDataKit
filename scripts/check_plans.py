#!/usr/bin/env python3
"""The planning folder stays consistent (planning/ROLES.md). Checks:

  index      planning/README.md links every subject file (planning/<SLUG>.md other than README.md, ROLES.md and PARKED.md), and every subject it
             links exists (it carries no task counts, so a subject PR never has to touch it)
  others     README.md, ROLES.md and PARKED.md (the parked work) are not subjects: they need no index row, may be linked from anywhere, and hold no
             task row or proposed-decision heading of their own; an id they name is checked like any other (refs)
  slug       a subject file's name is its slug: capitals and digits, starting with a letter, at most 12 characters (the longer slugs in
             LONG_SLUGS were named before the limit and stay)
  tasks      a task is a table row whose first cell is `<SLUG>-<n>`; every task id in a subject file starts with that file's slug, and no id is
             used twice anywhere
  proposals  a proposed decision is a heading that starts with `<SLUG>-P<n>`; it starts with its file's slug and is unique
  refs       every task or proposal id named anywhere under planning/ (a dependency, a need from another subject, a hand-off) exists
  follows    a task named after "Follows" in a row's text is also in the row's "Depends on" cell
  cycles     no tasks depend on each other in a cycle (the "Depends on" cell of each task row); a task that depends on a task of a subject ranked
             lower in the index is printed as a report after the result, not counted as a problem (the order may be meant)
  links      no markdown file in the repository names `docs/plans/` or links to a file under planning/ that does not exist (a link to
             planning/plans/, a plan of today, is allowed)
  plans      a file under planning/plans/ is a plan (planning/ROLES.md, "Plans"; its shape is in scripts/plan_status.py), not a subject: it needs no
             row in the index and its ids are not task rows. A plan has the shape plan_status.py reads, holds no task rows or proposed decisions of
             its own, and every id it lists is a task row of a subject or is merged: a commit subject on the checked-out history (HEAD) starts with
             `<ID>:` or `<ID> `. An id that is neither fails, naming the plan and the id
  adapters   a task row that adds an adapter says `Adapter removed by <SLUG>-<n>.` in its What cell (CLAUDE.md, "Adapter first, delete second").
             The named task is a task row of the same subject or is merged (as for a plan's ids, with the same --history-optional handling);
             a task of another subject fails, and so does a task that is neither. A task row whose What cell says "adapter" without the marker
             fails too, unless a marker names that task (it is the removal task), its What cell names the adapter it removes as
             `the adapter of <SLUG>-<n>` ("the adapter of" in any letter case, the id as written; it passes whether or not that task is still a
             row, since the adding task's row and its marker leave the subject when it merges, but the id must be a task row of a subject or
             merged, as for a marker), or scripts/adapter_rows_baseline.txt lists it (the rows that were there when this check was added; the
             list only shrinks, and a line whose row is gone or now passes is a warning to delete it)
  follow-up  follow-up work is done in the task that finds it, not queued (planning/ROLES.md, "Follow-up work"): no task row and no proposed
             decision (its heading and the text under it) of a subject uses a phrase of QUEUED_PHRASES ("a task of its own", "a later task" and
             the like, in any letter case); a task row added after the commit ROWS_SINCE, when the rule began, says "Why not now:" with a reason,
             unless the commit that added it carries an owner's marker (OWNER_MARKERS: "(approved by the owner)" or "answered by the owner"); and
             a "Why not now:" that is empty or only says the work is bigger (BIGGER) is refused wherever it is. A row that is not committed yet
             needs "Why not now:". The commits are read from git history (git log -p from ROWS_SINCE to HEAD), always: a missing or shallow
             history, or a HEAD that does not contain ROWS_SINCE, fails, whatever --history-optional says (CI checks out the whole history)
  wording    the rule files (RULE_FILES: CLAUDE.md, planning/ROLES.md, .claude/agents, .claude/skills, docs/agent-workflow.md,
             docs/ci-lessons.md) do not use retired wording (RETIRED): "never decide", "defaults it took", "every default", "one batch at a time",
             "fix task", `work/<slug>`, or `next` as a branch name (`next` in backticks, origin/next, refs/heads/next, --ref next, --base next).
             A line that says "old name" is history and is not read

Work-in-progress notes under planning/wip/ are not read here; scripts/premerge_no_wip.py refuses them on main.

Run from anywhere: python3 -I scripts/check_plans.py [root] [--history-optional]

The merged ids and the commits that added task rows are read from git history, and a shallow clone (CI's default checkout, fetch-depth 1) or a folder that is not a git repository does
not have it. Without --history-optional that fails like any other problem, so that a run on a full clone (the "before you push" list) is the real
check. With --history-optional, a plan's id that is in no subject is a warning, not a problem, when the history is missing; when the history is
complete it still fails. CI passes the flag (.github/workflows/repo-checks.yml).
"""
import os
import re
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))

SLUG = re.compile(r"^[A-Z][A-Z0-9]*$")
SLUG_MAX = 12
# Subjects named before the 12-character limit; they keep their names. Add a slug here only with the owner's word, never remove another's.
LONG_SLUGS = {
    "BACKUPRESTORE",
    "FABRICSERVING",
    "REPORTCATALOGS",
    "SUBSCRIPTIONS",
    "SYNCAUTHORING",
    "WORKSPACEISOLATION",
}
# A word of capitals and digits, a hyphen and a number reads as a task id (`P` before the number: a proposed decision) only when its prefix is the
# slug of a subject or is 8 characters or longer (`is_id_prefix`), so that `UTF-8`, `SHA-256` or `N-1` are not taken for ids of a short slug.
ID = re.compile(r"\b([A-Z][A-Z0-9]*)-(P?)(\d+)\b")
TASK_ROW = re.compile(r"^\|\s*\**([A-Z][A-Z0-9]*)-(\d+)\**\s*\|", re.M)
PROPOSAL_HEADING = re.compile(r"^#{2,6}\s+([A-Z][A-Z0-9]*)-P(\d+)\b", re.M)
ID_PREFIX_MIN = 8
INDEX_LINK = re.compile(r"\[[^\]]*\]\(([^)\s#]+\.md)\)")
MD_LINK = re.compile(r"\]\(([^)\s#]+\.md)(?:#[^)]*)?\)")
NOT_SUBJECTS = {"README.md", "ROLES.md", "PARKED.md"}
PLANS = "plans"
HISTORY_OPTIONAL = "--history-optional"
SKIP_DIRS = {".git", "node_modules", "bin", "obj", ".claude", "wip"}
ADAPTER_MARKER = re.compile(r"\bAdapter removed by ([A-Z][A-Z0-9]*-\d+)\b")
# A removal row names the adapter it deletes: "the adapter of SAMPLEDATA-1", "Remove the adapter of AGENTTOOLS-3".
ADAPTER_OF = re.compile(r"\b(?i:the adapter of) ([A-Z][A-Z0-9]*-\d+)\b")
ADAPTER_WORD = re.compile(r"\badapters?\b", re.I)
ADAPTER_BASELINE = "scripts/adapter_rows_baseline.txt"
# The commit that began the rule on follow-up work (planning/ROLES.md, "Follow-up work"); task rows that existed then are not checked.
ROWS_SINCE = "acc927808f1ece8afdee4f57a5daf218fdcfe569"
# Phrases that queue work for later instead of doing it.
QUEUED_PHRASES = ("a task of its own", "a separate task", "a later task", "a follow-up task", "as its own task")
QUEUED = re.compile("|".join(r"\b" + re.escape(p) + r"\b" for p in QUEUED_PHRASES), re.I)
WHY_NOT_NOW = "Why not now:"
# What a commit message carries when the owner asked for the row: the marker of an approved change, or of an answered proposal.
OWNER_MARKERS = ("(approved by the owner)", "answered by the owner")
# A reason that only says the work is bigger, which is never a reason (planning/ROLES.md, "Follow-up work").
BIGGER = re.compile(r"\b(?:bigger|larger|too (?:big|large|much)|more work|a lot of work|out of scope|outside (?:the|this) scope|"
                    r"takes? (?:longer|more time)|not enough time|no time)\b", re.I)
REASON_WORDS = 6   # a reason that names a word of BIGGER needs this many other words to say what is not at hand
# The files that state the working rules, and the wording they no longer use.
RULE_FILES = ("CLAUDE.md", "planning/ROLES.md", ".claude/agents", ".claude/skills", "docs/agent-workflow.md", "docs/ci-lessons.md")
RETIRED = [
    (re.compile(r"\bnever decid", re.I), "never decide"),
    (re.compile(r"\bdefaults it took\b", re.I), "defaults it took"),
    (re.compile(r"\bevery default\b", re.I), "every default"),
    (re.compile(r"\bone batch at a time\b", re.I), "one batch at a time"),
    (re.compile(r"\bfix task\b", re.I), "fix task"),
    (re.compile(r"work/<slug>"), "work/<slug>"),
    (re.compile(r"`next`|origin/next\b|refs/heads/next\b|--ref next\b|--base next\b"), "`next` as a branch name"),
]
HISTORY_NOTE = "old name"
HEADING = re.compile(r"^(#{1,6})\s")


def read(path):
    with open(path, encoding="utf-8") as f:
        return f.read()


def is_id_prefix(prefix, slugs):
    return prefix in slugs or len(prefix) >= ID_PREFIX_MIN


def slug_problem(slug):
    if not SLUG.match(slug):
        return f"the slug '{slug}' must be capitals and digits, starting with a letter"
    if len(slug) > SLUG_MAX and slug not in LONG_SLUGS:
        return f"the slug '{slug}' has {len(slug)} characters; a slug has at most {SLUG_MAX}"
    return None


def subject_files(planning):
    return sorted(n for n in os.listdir(planning) if n.endswith(".md") and n not in NOT_SUBJECTS and os.path.isfile(os.path.join(planning, n)))


def markdown_files(root):
    for folder, dirs, files in os.walk(root):
        dirs[:] = [d for d in dirs if d not in SKIP_DIRS]
        for name in files:
            if name.endswith(".md"):
                yield os.path.join(folder, name)


def problems(root, history_optional=False, warnings=None, rows_since=ROWS_SINCE):
    """The problems of the planning folder under root. With history_optional, a plan's id that only the missing git history could prove merged
    goes to warnings (a list, when given) instead, and so does a missing history of the task rows added since rows_since (None: those rows
    are not checked)."""
    out = []
    planning = os.path.join(root, "planning")
    if not os.path.isdir(planning):
        return ["planning/ does not exist"]
    readme_path = os.path.join(planning, "README.md")
    if not os.path.exists(readme_path):
        return ["planning/README.md does not exist"]
    subjects = subject_files(planning)
    slugs = {name[:-3] for name in subjects}
    tasks, proposals = {}, {}

    for name in subjects:
        slug = name[:-3]
        problem = slug_problem(slug)
        if problem:
            out.append(f"planning/{name}: {problem}")
        text = read(os.path.join(planning, name))
        for prefix, number in TASK_ROW.findall(text):
            if not is_id_prefix(prefix, slugs):
                continue
            ident = f"{prefix}-{number}"
            if prefix != slug:
                out.append(f"planning/{name}: task {ident} does not start with the slug {slug}")
            if ident in tasks:
                out.append(f"planning/{name}: task {ident} is also in planning/{tasks[ident]}")
            tasks[ident] = name
        for prefix, number in PROPOSAL_HEADING.findall(text):
            if not is_id_prefix(prefix, slugs):
                continue
            ident = f"{prefix}-P{number}"
            if prefix != slug:
                out.append(f"planning/{name}: proposed decision {ident} does not start with the slug {slug}")
            if ident in proposals:
                out.append(f"planning/{name}: proposed decision {ident} is also in planning/{proposals[ident]}")
            proposals[ident] = name

    for name in sorted(NOT_SUBJECTS):
        path = os.path.join(planning, name)
        if not os.path.isfile(path):
            continue
        text = read(path)
        for prefix, number in TASK_ROW.findall(text):
            out.append(f"planning/{name}: has the task row {prefix}-{number}; tasks are rows of a subject file only")
        for prefix, number in PROPOSAL_HEADING.findall(text):
            out.append(f"planning/{name}: has the proposed decision {prefix}-P{number}; proposed decisions are in a subject file only")

    readme = read(readme_path)
    listed = set()
    for line in readme.splitlines():
        for target in INDEX_LINK.findall(line):
            base = os.path.basename(target)
            if base in NOT_SUBJECTS or "/" in target.replace("./", ""):
                continue
            listed.add(base)
            if not os.path.exists(os.path.join(planning, base)):
                out.append(f"planning/README.md: links {base}, which does not exist")
                continue
    for name in subjects:
        if name not in listed:
            out.append(f"planning/README.md: does not list the subject planning/{name}")

    for name in sorted(n for n in os.listdir(planning) if n.endswith(".md")):
        # The task an adapter marker names may be merged, so the adapter check, not this one, decides whether it exists.
        text = without_adapter_markers(read(os.path.join(planning, name)))
        for prefix, p, number in ID.findall(text):
            if not is_id_prefix(prefix, slugs):
                continue
            ident = f"{prefix}-{p}{number}"
            known = proposals if p else tasks
            if ident not in known:
                out.append(f"planning/{name}: names {ident}, which is not a {'proposed decision' if p else 'task'} of any subject")

    warnings = warnings if warnings is not None else []
    merged = MergedIds(root)
    out.extend(plan_problems(root, tasks, history_optional, warnings, merged))
    out.extend(adapter_problems(root, planning, subjects, tasks, history_optional, warnings, merged))
    out.extend(queued_problems(planning, subjects))
    out.extend(reason_problems(planning, subjects))
    if rows_since:
        out.extend(new_row_problems(root, planning, subjects, rows_since))
    out.extend(wording_problems(root))

    deps = task_dependencies(planning, subjects)
    out.extend(cycle_problems(deps))
    out.extend(follows_problems(planning, subjects, deps))

    for path in markdown_files(root):
        rel = os.path.relpath(path, root).replace(os.sep, "/")
        text = read(path)
        if "docs/plans/" in text or any(not old_plans_link_is_a_plan(root, path, target) for target in OLD_PLANS_LINK.findall(text)):
            out.append(f"{rel}: names docs/plans/, which is gone (the open work is in planning/)")
        for target in MD_LINK.findall(text):
            if "://" in target:
                continue
            resolved = os.path.normpath(os.path.join(os.path.dirname(path), target))
            if os.path.relpath(resolved, root).replace(os.sep, "/").startswith("planning/") and not os.path.exists(resolved):
                out.append(f"{rel}: links {target}, which does not exist")
    return sorted(set(out))


OLD_PLANS_LINK = re.compile(r"\]\(((?:\.\./)*plans/[^)\s]*)\)")


def old_plans_link_is_a_plan(root, path, target):
    """Whether a link to a `plans/` folder resolves to planning/plans/ (a plan of today) rather than the old docs/plans/."""
    resolved = os.path.relpath(os.path.normpath(os.path.join(os.path.dirname(path), target)), root).replace(os.sep, "/")
    return resolved.startswith(f"planning/{PLANS}/")


class MergedIds:
    """Whether a task id is merged: a commit subject on the checked-out history (HEAD) starts with `<ID>:` or `<ID> `. The history is read once,
    on the first question; shallow is true when it is missing or shallow, so an id it does not name may still be merged."""

    def __init__(self, root):
        self.root = root
        self.history = False
        self.shallow = None

    def __call__(self, ident):
        import plan_status  # it imports this module; imported here so that neither import runs before the other is complete

        if self.history is False:
            self.history = plan_status.commit_subjects(self.root, "HEAD")
            self.shallow = self.history is None or plan_status.is_shallow(self.root)
        return self.history is not None and plan_status.named_by(ident, self.history)


def not_merged(message, merged, history_optional, out, warnings):
    """Records an id that is neither a task row nor named by the history: a problem, or a warning when the history is missing or shallow and
    history_optional is set."""
    if merged.shallow and history_optional:
        warnings.append(message + " - the git history is missing or shallow, so this is a warning")
    elif merged.shallow:
        out.append(message + f"; the git history is missing or shallow: run on a full clone, or pass {HISTORY_OPTIONAL}")
    else:
        out.append(message)


def plan_problems(root, tasks, history_optional, warnings, merged=None):
    """The problems of each plan under planning/plans/: its shape, task rows or proposed decisions of its own, and ids that are neither a task
    row of a subject (tasks) nor named by a commit subject on HEAD's history."""
    import plan_status  # it imports this module; imported here so that neither import runs before the other is complete

    merged = merged or MergedIds(root)
    folder = os.path.join(root, "planning", PLANS)
    if not os.path.isdir(folder):
        return []
    out = []
    for name in sorted(n for n in os.listdir(folder) if n.endswith(".md")):
        rel = f"planning/{PLANS}/{name}"
        text = read(os.path.join(folder, name))
        if TASK_ROW.search(text):
            out.append(f"{rel}: a plan holds no task rows; a task stays in its subject and the plan lists its id")
        if PROPOSAL_HEADING.search(text):
            out.append(f"{rel}: a plan holds no proposed decisions; they belong to a subject")
        _, _, listed, shape = plan_status.parse_plan(text)
        out.extend(f"{rel}: {problem}" for problem in shape)
        for ident in (ident for ident, _ in listed if ident not in tasks):
            if merged(ident):
                continue
            message = f"{rel}: names {ident}, which is neither a task of a subject nor merged (no commit subject starts with '{ident}:')"
            not_merged(message, merged, history_optional, out, warnings)
    return out


def task_rows(planning, subjects):
    """(subject file, task id, cells) for each task row of each subject."""
    slugs = {name[:-3] for name in subjects}
    for name in subjects:
        for line in read(os.path.join(planning, name)).splitlines():
            row = TASK_ROW.match(line + "\n")
            if not row or not is_id_prefix(row.group(1), slugs):
                continue
            cells = [c.strip() for c in line.strip().strip("|").split("|")]
            yield name, cells[0].strip("*"), cells


def without_adapter_markers(text):
    """The text with the adapter markers of its task rows, and their `the adapter of <SLUG>-<n>`, taken out."""
    return "\n".join(ADAPTER_OF.sub("", ADAPTER_MARKER.sub("", line)) if TASK_ROW.match(line + "\n") else line for line in text.split("\n"))


def adapter_baseline(root):
    """{task id: line number} from scripts/adapter_rows_baseline.txt (empty when the file does not exist)."""
    path = os.path.join(root, ADAPTER_BASELINE)
    if not os.path.isfile(path):
        return {}
    out = {}
    for number, line in enumerate(read(path).splitlines(), 1):
        line = line.strip()
        if not line or line.startswith("#"):
            continue
        rel, _, ident = line.partition(": ")
        if not rel.startswith("planning/") or not re.fullmatch(r"[A-Z][A-Z0-9]*-\d+", ident):
            raise ValueError(f"{ADAPTER_BASELINE}:{number}: expected `planning/<SLUG>.md: <SLUG>-<n>`, got `{line}`")
        out[(rel, ident)] = number
    return out


def adapter_problems(root, planning, subjects, tasks, history_optional, warnings, merged):
    """The problems of the adapter markers in task rows (a removal task that is in another subject, or neither a task row of the same subject nor
    merged), of `the adapter of <SLUG>-<n>` naming a task that is neither a task row nor merged, and of task rows whose What cell says "adapter"
    without a marker or a `the adapter of` and outside the baseline. A baseline line whose row is gone, has a marker, names the adapter it removes
    or no longer says "adapter" is a warning to delete the line."""
    out = []
    rows = list(task_rows(planning, subjects))
    removal = {ident for _, _, cells in rows if len(cells) > 1 for ident in ADAPTER_MARKER.findall(cells[1])}
    unmarked = set()
    for name, ident, cells in rows:
        what = cells[1] if len(cells) > 1 else ""
        slug = name[:-3]
        named = ADAPTER_MARKER.findall(what)
        for target in named:
            prefix = target.rsplit("-", 1)[0]
            if prefix != slug:
                out.append(f"planning/{name}: {ident} names {target} as the task that removes its adapter, but {target} is in another subject; "
                           f"the removal task is a task of {slug}")
            elif target in tasks or merged(target):
                continue
            else:
                message = (f"planning/{name}: {ident} names {target} as the task that removes its adapter, which is neither a task of {slug} "
                           f"nor merged (no commit subject starts with '{target}:')")
                not_merged(message, merged, history_optional, out, warnings)
        # A removal row names the adapter it removes; the adding task's row (and its marker) may be gone because that task merged.
        removes = ADAPTER_OF.findall(what)
        for target in removes:
            if target in tasks or merged(target):
                continue
            message = (f"planning/{name}: {ident} removes the adapter of {target}, which is neither a task of a subject nor merged "
                       f"(no commit subject starts with '{target}:')")
            not_merged(message, merged, history_optional, out, warnings)
        if not named and not removes and ident not in removal and ADAPTER_WORD.search(what):
            unmarked.add((f"planning/{name}", ident))
    baseline = adapter_baseline(root)
    for rel, ident in sorted(unmarked - set(baseline)):
        out.append(f"{rel}: {ident} says 'adapter' in its What cell but names no removal task; add `Adapter removed by <SLUG>-<n>.` naming a "
                   f"task of the same subject (CLAUDE.md, 'Adapter first, delete second')")
    for rel, ident in sorted(set(baseline) - unmarked):
        warnings.append(f"{ADAPTER_BASELINE}:{baseline[(rel, ident)]}: {rel}: {ident} no longer needs its line (the row is gone, has the marker, "
                        f"names the adapter it removes or no longer says 'adapter'); delete the line")
    return out


FOLLOW_UP = "do the work in the task that finds it (planning/ROLES.md, 'Follow-up work')"


def proposal_sections(text):
    """(proposal id, its heading and the text under it up to the next heading of the same or a higher level) for each proposed decision."""
    out, current, level = [], None, 0
    for line in text.splitlines():
        heading = HEADING.match(line)
        if heading and current and len(heading.group(1)) <= level:
            current = None
        found = PROPOSAL_HEADING.match(line + "\n")
        if found:
            current, level = [line], len(heading.group(1))
            out.append((f"{found.group(1)}-P{found.group(2)}", current))
        elif current is not None:
            current.append(line)
    return [(ident, "\n".join(lines)) for ident, lines in out]


def queued_problems(planning, subjects):
    """A problem for each task row or proposed decision of a subject that uses a phrase of QUEUED_PHRASES."""
    out = []
    for name, ident, cells in task_rows(planning, subjects):
        found = QUEUED.search(" | ".join(cells))
        if found:
            out.append(f"planning/{name}: {ident} says '{found.group(0)}'; {FOLLOW_UP}, or say under '{WHY_NOT_NOW}' in the row why it "
                       f"cannot be done now")
    for name in subjects:
        for ident, section in proposal_sections(read(os.path.join(planning, name))):
            found = QUEUED.search(section)
            if found:
                out.append(f"planning/{name}: {ident} says '{found.group(0)}'; {FOLLOW_UP}: say what is open instead of queuing a task")
    return out


def reason_of(cells):
    """The text after "Why not now:" in a task row (to the end of its cell), or None when the row has none."""
    text = " | ".join(cells)
    at = text.find(WHY_NOT_NOW)
    if at < 0:
        return None
    return text[at + len(WHY_NOT_NOW):].split(" | ", 1)[0].strip()


def weak_reason(reason):
    """True when a "Why not now:" reason is empty, or names only that the work is bigger."""
    words = re.findall(r"[A-Za-z0-9][\w'-]*", reason or "")
    if not words:
        return True
    if not BIGGER.search(reason):
        return False
    rest = re.findall(r"[A-Za-z0-9][\w'-]*", BIGGER.sub(" ", reason))
    small = {"the", "a", "an", "it", "is", "this", "that", "and", "or", "to", "of", "than", "now", "be", "would", "work", "task", "change",
             "much", "very", "here", "for", "in"}
    return len([w for w in rest if w.lower() not in small]) < REASON_WORDS


def reason_problems(planning, subjects):
    """A problem for each task row whose "Why not now:" is empty or only says the work is bigger."""
    out = []
    for name, ident, cells in task_rows(planning, subjects):
        reason = reason_of(cells)
        if reason is not None and weak_reason(reason):
            out.append(f"planning/{name}: {ident} says '{WHY_NOT_NOW}' without a reason the work cannot be done now (empty, or only that it is "
                       f"bigger); name what is not at hand, the area being changed, or the feature the owner should weigh, or {FOLLOW_UP}")
    return out


def wording_problems(root):
    """A problem for each line of the rule files that uses retired wording (RETIRED)."""
    out = []
    paths = []
    for entry in RULE_FILES:
        full = os.path.join(root, entry)
        if os.path.isdir(full):
            for folder, dirs, names in os.walk(full):
                dirs.sort()
                paths += [os.path.join(folder, n) for n in sorted(names) if n.endswith(".md")]
        elif os.path.isfile(full):
            paths.append(full)
    for path in paths:
        rel = os.path.relpath(path, root).replace(os.sep, "/")
        for number, line in enumerate(read(path).splitlines(), 1):
            if HISTORY_NOTE in line:
                continue
            for pattern, words in RETIRED:
                if pattern.search(line):
                    out.append(f"{rel}:{number}: retired wording '{words}'; say it as CLAUDE.md and planning/ROLES.md now do")
    return out


def row_ids(lines):
    """The task ids of the task rows among lines."""
    return {f"{m.group(1)}-{m.group(2)}" for m in (TASK_ROW.match(line + "\n") for line in lines) if m}


def rows_added_since(root, since):
    """({task id: (commit, subject of its message, whether the message says the row is the owner's)} for the task rows each commit after since
    added to a subject file, the latest addition winning, and the ids of the task rows of the subject files at since); None when the history
    does not have it."""
    import plan_status  # it imports this module; imported here so that neither import runs before the other is complete

    subjects_at = ":(glob)planning/*.md"
    code, out = plan_status.git(root, "grep", "-h", "-e", "^|", since, "--", subjects_at)
    if code not in (0, 1):
        return None
    existing = row_ids(out.splitlines())
    code, out = plan_status.git(root, "log", "-p", "--reverse", "--no-renames", "--format=%x00%H%n%B%x00", f"{since}..HEAD", "--",
                                subjects_at, *(f":(exclude)planning/{n}" for n in NOT_SUBJECTS))
    if code != 0:
        return None
    added = {}
    parts = out.split("\x00")
    for header, diff in zip(parts[1::2], parts[2::2]):
        commit, _, message = header.partition("\n")
        lines = diff.splitlines()
        plus = row_ids(line[1:] for line in lines if line.startswith("+") and not line.startswith("+++"))
        minus = row_ids(line[1:] for line in lines if line.startswith("-") and not line.startswith("---"))
        for ident in plus - minus:
            added[ident] = (commit[:9], message.strip().split("\n")[0], any(m in message for m in OWNER_MARKERS))
    return added, existing


def new_row_problems(root, planning, subjects, since):
    """A problem for each task row added after since without "Why not now:" by a commit whose message does not say it is the owner's."""
    import plan_status  # it imports this module; imported here so that neither import runs before the other is complete

    rows = [(name, ident, cells) for name, ident, cells in task_rows(planning, subjects) if WHY_NOT_NOW not in " | ".join(cells)]
    if not rows:
        return []
    out = []
    code, _ = plan_status.git(root, "rev-parse", "--verify", "--quiet", since + "^{commit}")
    history = None if code != 0 or plan_status.is_shallow(root) else rows_added_since(root, since)
    if history is None:
        out.append(f"planning/: the task rows added since {since[:9]} cannot be read from the git history, which is missing or shallow: run on "
                   f"a full clone (CI checks out with fetch-depth 0)")
        return out
    code, _ = plan_status.git(root, "merge-base", "--is-ancestor", since, "HEAD")
    if code != 0:
        out.append(f"planning/: HEAD does not contain {since[:9]}, when the rule on follow-up work began, so its new task rows cannot be "
                   f"checked; merge the current dev")
        return out
    added, existing = history
    for name, ident, _ in rows:
        if ident in existing:
            continue
        commit, subject, owners = added.get(ident, (None, None, False))
        if owners:
            continue
        where = f"added by {commit} '{subject}'" if commit else "not committed yet"
        out.append(f"planning/{name}: {ident} is a new task row ({where}) without '{WHY_NOT_NOW}'; {FOLLOW_UP}, or say under "
                   f"'{WHY_NOT_NOW}' in the row why it cannot be done now (it needs something not at hand, its area is being changed, or it is "
                   f"a new feature the owner should weigh), or add it in a commit whose message carries {' or '.join(repr(m) for m in OWNER_MARKERS)}")
    return out


def task_dependencies(planning, subjects):
    """{task id: (subject file, [task ids in its "Depends on" cell])}, from the third cell of each task row."""
    deps = {}
    slugs = {name[:-3] for name in subjects}
    for name in subjects:
        for ident, depends in text_task_dependencies(read(os.path.join(planning, name)), slugs).items():
            deps[ident] = (name, depends)
    return deps


def text_task_dependencies(text, slugs):
    """{task id: [task ids in its "Depends on" cell]} of the task rows of one subject's text; slugs are the subjects' slugs."""
    deps = {}
    for line in text.splitlines():
        row = TASK_ROW.match(line + "\n")
        if not row or not is_id_prefix(row.group(1), slugs):
            continue
        cells = [c.strip() for c in line.strip().strip("|").split("|")]
        if len(cells) < 3:
            continue
        ident = cells[0].strip("*")
        deps[ident] = [f"{a}-{n}" for a, p, n in ID.findall(cells[2]) if not p and is_id_prefix(a, slugs)]
    return deps


FOLLOWS = re.compile(r"\bFollows\b([^(.;:]*)")


def follows_problems(planning, subjects, deps):
    """A problem for each task named after "Follows" in a row's text that is not in the row's "Depends on" cell."""
    out = []
    slugs = {name[:-3] for name in subjects}
    for name in subjects:
        for line in read(os.path.join(planning, name)).splitlines():
            row = TASK_ROW.match(line + "\n")
            if not row or not is_id_prefix(row.group(1), slugs):
                continue
            cells = [c.strip() for c in line.strip().strip("|").split("|")]
            if len(cells) < 3:
                continue
            ident = cells[0].strip("*")
            for m in FOLLOWS.finditer(cells[1]):
                for a, p, n in ID.findall(m.group(1)):
                    named = f"{a}-{n}"
                    if not p and is_id_prefix(a, slugs) and named not in deps.get(ident, ("", []))[1]:
                        out.append(f"planning/{name}: {ident} follows {named} in its text but does not list it under Depends on")
    return out


def cycle_problems(deps):
    """A problem for each cycle of tasks that depend on each other, named once from its smallest id."""
    out, seen = [], set()

    def walk(node, path):
        if node in path:
            cycle = path[path.index(node):]
            start = cycle.index(min(cycle))
            key = tuple(cycle[start:] + cycle[:start])
            if key not in seen:
                seen.add(key)
                out.append(f"planning/{deps[key[0]][0]}: the tasks {' -> '.join(key + (key[0],))} depend on each other in a cycle")
            return
        for dep in deps.get(node, ("", []))[1]:
            if dep in deps:
                walk(dep, path + [node])

    for ident in sorted(deps):
        walk(ident, [])
    return out


def priority_report(root):
    """Each dependency of a task on a task of a subject ranked lower in planning/README.md. A report, not a problem: the order may be meant."""
    planning = os.path.join(root, "planning")
    rank = {}
    for line in read(os.path.join(planning, "README.md")).splitlines():
        m = re.match(r"\|\s*(\d+)\s*\|\s*\[([A-Z0-9]+)\]", line)
        if m:
            rank[m.group(2)] = int(m.group(1))
    deps = task_dependencies(planning, subject_files(planning))
    out = []
    for ident, (name, needs) in sorted(deps.items(), key=lambda kv: (rank.get(kv[1][0][:-3], 999), kv[0])):
        mine = name[:-3]
        for dep in needs:
            theirs = dep.rsplit("-", 1)[0]
            if mine in rank and theirs in rank and rank[theirs] > rank[mine]:
                out.append(f"{ident} (rank {rank[mine]}) depends on {dep} (rank {rank[theirs]})")
    return out


def main(argv):
    args = argv[1:]
    history_optional = HISTORY_OPTIONAL in args
    args = [a for a in args if a != HISTORY_OPTIONAL]
    root = os.path.abspath(args[0]) if args else os.path.abspath(os.path.join(os.path.dirname(os.path.abspath(__file__)), ".."))
    warnings = []
    found = problems(root, history_optional, warnings)
    for line in warnings:
        print(f"warning: {line}")
    for line in found:
        print(line)
    print(f"{len(found)} problem(s)" if found else "the planning folder is consistent")
    if not found:
        report = priority_report(root)
        if report:
            print(f"{len(report)} dependencies on a subject ranked lower in planning/README.md (a report, not a problem):")
            for line in report:
                print(f"  {line}")
    return 1 if found else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
