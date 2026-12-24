#!/usr/bin/env python3
"""An exception is handled at an edge, through the one failure path; an inner `catch` only recovers, retries or adds context.

An edge is the point just before an exception would end a request, a run, a step or a background loop, or reach a person. There the exception goes
through `FailureLog` (`Shared/src/DbDataKit.Failures`): it gets an id and the words a person is shown, its detail is kept, and one log entry holds
the whole exception. The files that hold an edge are listed in `scripts/failure_edges.txt`, each with what it guards.

This check reads the product code (every tracked C# file under a `src/` folder that is not under `tests/`) and fails, naming the file and the line:

- for a `catch` that logs (any `.Log...(` call) or builds a person's answer for a failure (a `(failure ...` text, `FailureLog`, `FailureDetail.From`)
  and neither hands the exception on (`throw;`, a `throw` of a new exception, which `check_caught_exceptions.py` makes carry the caught one, or
  `SetException` on the task a caller awaits) nor says why it carries on with a comment that starts `recovery:` or `retry:`, inside it or on the
  lines just above it. A catch in a listed file passes when it goes through `FailureLog`;
- for a use of `FailureLog` in a file that is not listed: register the edge, or let the exception reach one;
- for `FailureDetail.From` outside `Shared/src/DbDataKit.Failures`: the detail is made by `FailureLog`.

    catch (IOException ex)
    {
        log.LogWarning(ex, "The cache could not be written.");                 // found: an inner catch that only logs
    }
    catch (IOException ex)
    {
        // recovery: the cache is rebuilt on the next read
        log.LogWarning(ex, "The cache could not be written; it is rebuilt on the next read.");   // passes
    }
    catch (Exception ex)
    {
        var detail = FailureLog.Fail(log, ex, "the look at the containers");  // passes in a listed file
    }

A catch nested in another is read on its own: the outer one is judged by what it does outside the inner one. Strings and comments are not code, so a
`catch` in a message is not one; the `(failure ` of an answer is found in the strings of the catch.

`scripts/failure_edges_baseline.txt` lists, as `path: count`, files with catches the check refuses that a planned task deletes whole; nothing else goes
there, and a line leaves with its file.

Design: docs/error-handling.md#exceptions-are-handled-at-the-edges
Run from anywhere: python3 -I scripts/check_failure_edges.py [root]
"""
import os
import re
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from check_caught_exceptions import blank, catches, tracked_cs_files  # noqa: E402

EDGES = "scripts/failure_edges.txt"
BASELINE = "scripts/failure_edges_baseline.txt"
PATH_LIBRARY = "Shared/src/DbDataKit.Failures/"

LOG = re.compile(r"\.Log[A-Za-z]*\s*\(")
PATH_USE = re.compile(r"\bFailureLog\s*\.\s*(Fail|Received|Detail)\b")
DETAIL_FROM = re.compile(r"\bFailureDetail\s*\.\s*From\s*\(")
HANDED_ON = re.compile(r"\bthrow\b|\.(Try)?SetException\s*\(")
MARKER = re.compile(r"//\s*(recovery|retry):|/\*\s*(recovery|retry):", re.I)
ANSWER_TEXT = re.compile(r"\(failure \{")


def is_product(path):
    parts = path.split("/")
    return path.endswith(".cs") and "src" in parts and "tests" not in parts


def load_list(root, name, with_count):
    """The paths of a list file (`path: what` or `path: count`); # lines and blank lines are comments."""
    result = {}
    full = os.path.join(root, name)
    if not os.path.exists(full):
        return result
    with open(full, encoding="utf-8") as f:
        for number, line in enumerate(f, 1):
            line = line.strip()
            if not line or line.startswith("#"):
                continue
            path, sep, rest = line.partition(":")
            if not sep or not path.strip() or not rest.strip():
                raise ValueError(f"{name}:{number}: expected `path: {'count' if with_count else 'what the edge guards'}`, got `{line}`")
            if with_count and not rest.strip().isdigit():
                raise ValueError(f"{name}:{number}: expected a count after the path, got `{line}`")
            result[path.strip()] = int(rest) if with_count else rest.strip()
    return result


def own_text(text, start, end, inner, own):
    """The text between `start` and `end` with the blocks of `inner` that lie inside it, other than `own` (the catch's own block), blanked."""
    out = list(text[start:end])
    for _, s, e in inner:
        if start <= s and e < end and s != own:
            for k in range(s - start, e - start + 1):
                if out[k] != "\n":
                    out[k] = " "
    return "".join(out)


def comment_start(text, clause):
    """The offset a catch's marker may start at: the catch itself, or the comment lines just above it (for a catch written on one line)."""
    start = text.rfind("\n", 0, clause) + 1
    while start > 0:
        previous = text.rfind("\n", 0, start - 1) + 1
        if not text[previous:start].strip().startswith("//"):
            break
        start = previous
    return start


def check_text(path, text, edge):
    """The problems of one product C# file: `path:line: ...`. `edge` says whether the file is listed as holding an edge."""
    code = blank(text)
    problems = []
    line_of = lambda offset: text.count("\n", 0, offset) + 1  # noqa: E731
    blocks = catches(code)
    for var, start, end in blocks:
        clause = code.rfind("catch", 0, start)
        body = own_text(code, start, end + 1, blocks, start)
        raw = own_text(text, comment_start(text, clause), end + 1, blocks, start)
        uses_path = PATH_USE.search(body) is not None
        logs = LOG.search(body) is not None
        answers = uses_path or DETAIL_FROM.search(body) is not None or ANSWER_TEXT.search(raw) is not None
        if not (logs or answers):
            continue
        if HANDED_ON.search(body) or MARKER.search(raw):
            continue
        if edge and uses_path:
            continue
        what = "logs" if logs else "builds a failure's answer"
        problems.append(f"{path}:{line_of(clause)}: a catch that {what} away from an edge: let the exception reach the edge, wrap it with context and "
                        f"rethrow, or say why it carries on with a comment starting `recovery:` or `retry:`" + ("" if edge else f" (an edge goes through FailureLog and is listed in {EDGES})"))
    if not edge:
        for m in PATH_USE.finditer(code):
            problems.append(f"{path}:{line_of(m.start())}: FailureLog.{m.group(1)} in a file {EDGES} does not list: add the edge there with what it guards, or let the exception reach one")
    if not path.startswith(PATH_LIBRARY):
        for m in DETAIL_FROM.finditer(code):
            problems.append(f"{path}:{line_of(m.start())}: FailureDetail.From outside the failure path: use FailureLog.Fail at the edge (FailureLog.Detail in a process with no log)")
    return problems


def findings(root, edges):
    found = {}
    own = []
    for path in tracked_cs_files(root):
        if not is_product(path):
            continue
        try:
            with open(os.path.join(root, *path.split("/")), encoding="utf-8-sig", errors="replace") as f:
                text = f.read()
        except OSError as error:
            own.append(f"{path}: cannot be read ({error})")
            continue
        problems = check_text(path, text, path in edges)
        if problems:
            found[path] = problems
    return found, own


def check(root):
    """Returns (problems, warnings)."""
    try:
        edges = load_list(root, EDGES, with_count=False)
        baseline = load_list(root, BASELINE, with_count=True)
    except ValueError as error:
        return [str(error)], []
    found, problems = findings(root, edges)
    warnings = []
    for path in sorted(edges):
        if not os.path.exists(os.path.join(root, *path.split("/"))):
            problems.append(f"{path}: listed in {EDGES} but there is no such file; delete the line")
    for path, lines in sorted(found.items()):
        allowed = baseline.get(path, 0)
        if len(lines) > allowed:
            if allowed:
                problems.append(f"{path}: {len(lines)} catches away from an edge, the baseline allows {allowed}:")
            problems.extend(lines)
        elif len(lines) < allowed:
            problems.append(f"{path}: {len(lines)} catches away from an edge left, the baseline says {allowed}; lower it in {BASELINE}")
        else:
            warnings.append(f"{path}: {len(lines)} (baseline)")
    for path in sorted(set(baseline) - set(found)):
        problems.append(f"{path}: in {BASELINE} but the check finds nothing in it now (or it is not tracked); delete the line")
    return problems, warnings


def main(argv):
    root = os.path.abspath(argv[1]) if len(argv) > 1 else os.path.abspath(os.path.join(os.path.dirname(__file__), ".."))
    problems, warnings = check(root)
    if warnings:
        print(f"{len(warnings)} file(s) still hold catches away from an edge, up to their count in {BASELINE} (code a planned task deletes)")
    for p in problems:
        print(p)
    if problems:
        print(f"{len(problems)} problem(s): exceptions are handled at the edges, through FailureLog; an inner catch only recovers, retries or adds context (docs/error-handling.md)")
        return 1
    print("check_failure_edges: every catch that logs or answers is an edge or says why it carries on.")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
