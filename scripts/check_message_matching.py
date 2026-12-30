#!/usr/bin/env python3
"""No code decides what to do by the words of an exception's message.

The words are for the person who reads them: they change with a library's next release and with the next edit of a sentence, and a test that
throws another sentence does not notice. A failure of ours that a caller acts on has a type of its own, or a code set by the code that throws it;
a database error is told by the driver's error number.

This reads every tracked C# file of product code (not a folder named `tests` or ending `.Tests`, not a `DbDataKit.Testing.*` library) and finds:

  * a text method on a message (`ex.Message.Contains(...)`, `StartsWith`, `EndsWith`, `IndexOf`, `Equals`, also after `ToLowerInvariant()` or
    `Trim()`);
  * a message compared with a literal (`==`, `!=`, `is`), switched on, or matched by a property pattern (`{ Message: "..." }`); two messages
    compared with each other (a problem that has not changed since the last pass) are not found;
  * a message given to a regular expression (`Match`, `IsMatch`, `Matches`), to a call in a `when` filter, or to a call in an `if` or `while`
    whose name says it judges (`IsRefusal(ex.Message)`);
  * a local variable set to a message and then searched within the 40 lines below.

In product TypeScript (not a `*.test.*` file) it finds `includes`, `startsWith`, `endsWith`, `indexOf`, `match` and `search` on `.message`.

Some libraries say what went wrong in words only (no type, number or code). Code that has to read them says why in a comment with the words
`message text:`, on its line or one of the three lines above it.

Design: docs/error-handling.md#no-code-decides-by-the-words-of-a-message
Run from anywhere: python3 -I scripts/check_message_matching.py [root]
"""
import os
import re
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import repo_files  # noqa: E402
from check_caught_exceptions import blank, matching  # noqa: E402
from check_message_paths import is_product_source  # noqa: E402

MARK = re.compile(r"(?://|/\*|\*).*\bmessage text:")
LOOK_BACK = 3
LOCAL_REACH = 40

TEXT_METHODS = r"(?:Contains|StartsWith|EndsWith|IndexOf|LastIndexOf|Equals|CompareTo)"
SAME_TEXT = r"(?:\s*[!?]?\.\s*(?:ToLower|ToUpper|ToLowerInvariant|ToUpperInvariant|Trim)\s*\(\s*\))*"
MESSAGE = r"\.\s*Message\b"
SEARCHED = re.compile(MESSAGE + SAME_TEXT + r"\s*[!?]?\.\s*" + TEXT_METHODS + r"\s*\(")
COMPARED = re.compile(MESSAGE + r"\s*(?:==|!=|\bis\b(?:\s+not\b)?)")
SWITCHED = re.compile(MESSAGE + r"\s+switch\b|\bswitch\s*\(\s*[A-Za-z_][A-Za-z0-9_?!.]*?" + MESSAGE + r"\s*\)")
PATTERN = re.compile(r"[{,]\s*Message\s*:")
REGEXED = re.compile(r"\b(?:Match|IsMatch|Matches)\s*\(\s*[A-Za-z_][A-Za-z0-9_?!.]*?" + MESSAGE)
CONDITION = re.compile(r"\b(?P<word>if|while|when)\s*\(")
# a call in an `if` or `while` whose name says it judges what it is given; in a `when` filter every call does
JUDGES = re.compile(r"^(?:Is|Can|Cannot|Has|Classify|Match|Looks|Says)")
CALL = re.compile(r"(?P<name>[A-Za-z_][A-Za-z0-9_]*)\s*\(")
LOCAL = re.compile(r"\b(?:var|string\??)\s+(?P<name>[A-Za-z_][A-Za-z0-9_]*)\s*=\s*[A-Za-z_][A-Za-z0-9_?!.]*?" + MESSAGE + SAME_TEXT + r"\s*;")
NOT_MATCHING = {"IsNullOrEmpty", "IsNullOrWhiteSpace", "if", "while", "when"}
TS = re.compile(r"\.message\b\s*(?:\?\.|!\.|\.)\s*(?:includes|startsWith|endsWith|indexOf|match|search)\s*\(")


def is_product_ts(path):
    if not path.endswith((".ts", ".tsx")) or ".test." in path or ".spec." in path:
        return False
    parts = path.split("/")
    return not any(p in ("node_modules", "dist", "tests", "test") or p.endswith(".Tests") for p in parts[:-1])


def _literal(text, at):
    """Whether a string literal follows offset `at` of the source (the blanked code cannot say: a literal is blank there)."""
    return text[at:].lstrip().lstrip("$@").startswith('"')


def _argument_of_call(code, start, end, in_filter):
    """The offsets in code[start:end] of each `.Message` that is an argument of a call that could decide by it."""
    for call in CALL.finditer(code, start, end):
        name = call.group("name")
        if name in NOT_MATCHING or not (in_filter or JUDGES.match(name)):
            continue
        close = matching(code, call.end() - 1, "(", ")")
        if close < 0:
            continue
        for m in re.finditer(MESSAGE, code[call.end():close]):
            yield call.end() + m.start()


def found_in_cs(text):
    """{line number} of every place in one C# file that decides by a message's words."""
    code = blank(text)
    offsets = [m.start() for p in (SEARCHED, SWITCHED, REGEXED) for m in p.finditer(code)]
    offsets += [m.start() for m in COMPARED.finditer(code) if _literal(text, m.end())]
    offsets += [m.start() for m in PATTERN.finditer(code) if _literal(text, m.end())]
    for m in re.finditer(r'"\s*(?:==|!=)\s*[A-Za-z_][A-Za-z0-9_?!.]*?\.Message\b', text):
        if code[m.end() - 1] == "e":
            offsets.append(m.end() - 1)
    for condition in CONDITION.finditer(code):
        close = matching(code, condition.end() - 1, "(", ")")
        if close > 0:
            offsets.extend(_argument_of_call(code, condition.end(), close, condition.group("word") == "when"))
    for local in LOCAL.finditer(code):
        end = local.end()
        for _ in range(LOCAL_REACH):
            end = code.find("\n", end + 1)
            if end < 0:
                end = len(code)
                break
        name = re.escape(local.group("name"))
        use = re.compile(rf"(?<![A-Za-z0-9_.]){name}\b{SAME_TEXT}\s*[!?]?\.\s*{TEXT_METHODS}\s*\(|\b(?:Match|IsMatch|Matches)\s*\(\s*{name}\b")
        offsets.extend(m.start() for m in use.finditer(code, local.end(), end))
    return {code.count("\n", 0, o) + 1 for o in offsets}


def found_in_ts(text):
    return {text.count("\n", 0, m.start()) + 1 for m in TS.finditer(text)}


def check_text(path, text):
    """['path:line: ...'] for every unmarked place of one file."""
    lines = text.split("\n")
    found = found_in_cs(text) if path.endswith(".cs") else found_in_ts(text)
    return [f"{path}:{n}: decides by the words of a message: `{lines[n - 1].strip()[:100]}`"
            for n in sorted(found) if not any(MARK.search(l) for l in lines[max(0, n - 1 - LOOK_BACK):n])]


def check(root, files=None):
    problems = []
    for path in sorted(files if files is not None else repo_files.list_files(root)):
        if not (is_product_source(path) or is_product_ts(path)):
            continue
        try:
            with open(os.path.join(root, *path.split("/")), encoding="utf-8-sig", errors="replace") as f:
                text = f.read()
        except OSError:
            continue
        if ".Message" in text or "Message:" in text or ".message" in text:
            problems.extend(check_text(path, text))
    return problems


def main(argv):
    root = os.path.abspath(argv[1]) if len(argv) > 1 else os.path.abspath(os.path.join(os.path.dirname(__file__), ".."))
    problems = check(root)
    for p in problems:
        print(p)
    if problems:
        print(f"{len(problems)} problem(s): give the failure a type, a code or an error number and decide by that (docs/error-handling.md)")
        return 1
    print("check_message_matching: no code decides by the words of a message.")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
