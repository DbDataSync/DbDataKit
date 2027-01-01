"""The rules for a new file format, checked on the example its entry in docs/formats.json names (used by check_formats.py, whose docstring
says what is checked). Design: docs/formats.md#rules-for-a-new-file-format

The YAML reader here reads only the keys: block and flow mappings, lists, comments and block scalars. It does not follow anchors, aliases or
merge keys, so an example writes them out.
"""
import json
import os
import re

BASELINE = "scripts/format_rules_baseline.txt"
SNAKE = re.compile(r"[a-z][a-z0-9_]*\Z")
SCHEMA = re.compile(r"[a-z][a-z0-9-]*/(\d+)\Z")
KEY = re.compile(r"""("(?:[^"\\]|\\.)*"|'(?:[^']|'')*'|[^\s"'{\[#][^#]*?)\s*:(?=\s|\Z)""")
QUOTE_OPENS_AFTER = " \t[{,:-"


def baseline(root):
    """The formats that existed before the rules: id -> how it differs from them ("" when no difference is recorded)."""
    path = os.path.join(root, *BASELINE.split("/"))
    found = {}
    if os.path.exists(path):
        with open(path, encoding="utf-8") as f:
            for line in f:
                line = line.strip()
                if line and not line.startswith("#"):
                    name, _, difference = line.partition(":")
                    found[name.strip()] = difference.strip()
    return found


def differing(root):
    """(id, difference) of each format that predates the rules and differs from them."""
    return [(name, difference) for name, difference in baseline(root).items() if difference]


def check(root, entries, registry):
    """The problems of the formats of `entries` (the registry's list) that are held to the rules."""
    exempt = baseline(root)
    entries = [e for e in entries if isinstance(e, dict) and isinstance(e.get("id"), str)]
    ids = {e["id"] for e in entries}
    problems = [f"{BASELINE}: '{name}' is not a format of {registry}: remove its line" for name in exempt if name not in ids]
    for entry in entries:
        where = f"{registry}: format '{entry['id']}'"
        example, reason = entry.get("example"), entry.get("no_example")
        if entry["id"] in exempt:
            if example is not None:
                problems.append(f"{where}: names an `example`, so it keeps the rules: remove its line from {BASELINE}")
            continue
        if reason is not None and example is None:
            if not isinstance(reason, str) or not reason.strip():
                problems.append(f"{where}: `no_example` says why the format is no document")
            continue
        if not isinstance(example, str) or reason is not None:
            problems.append(f"{where}: a new format names an `example` file of it, or says in `no_example` why it is no document (not both) "
                            f"(docs/formats.md, \"Rules for a new file format\")")
            continue
        names = entry.get("name_keys", [])
        if not isinstance(names, list) or not all(isinstance(n, str) and n for n in names):
            problems.append(f"{where}: `name_keys` is a list of dotted paths")
            continue
        path = os.path.join(root, *example.split("/"))
        if not os.path.exists(path):
            problems.append(f"{where}: its example {example} does not exist")
            continue
        with open(path, encoding="utf-8-sig") as f:
            text = f.read()
        patterns = [tuple(n.split(".")) for n in names]
        problems.extend(f"{example}: {p} (format '{entry['id']}')" for p in check_example(example, text, entry.get("current"), patterns))
    return problems


def check_example(name, text, current, name_keys):
    """The rules `text`, the example called `name`, breaks; `name_keys` are the paths (tuples) of the sections keyed by names."""
    if name.endswith(".json"):
        try:
            first, keys = read_json(text)
        except ValueError as e:
            return [f"not valid JSON: {e}"]
    else:
        first, keys = read_yaml(text)
    problems = []
    match = SCHEMA.match(first) if first else None
    if not match:
        problems.append("a file of a new format starts with `schema: name/N`, before any other key")
    elif match.group(1) != str(current):
        problems.append(f"it says version {match.group(1)}, and the format's current version is {current}")
    seen = set()
    for mapping, path, key in keys:
        if (mapping, key) in seen:
            problems.append(f"the key `{key}` is written twice in one mapping")
        seen.add((mapping, key))
        named = any(len(p) == len(path) and all(a in ("*", b) for a, b in zip(p, path)) for p in name_keys)
        if not named and not SNAKE.match(key):
            where = f" under `{'.'.join(path)}`" if path else ""
            problems.append(f"the key `{key}`{where} is not snake_case (a key that is a name belongs to a section listed in `name_keys`)")
    return problems


def read_json(text):
    """(the value of `schema` when it is the first member, [(mapping, path, key)]) of a JSON document."""
    keys = []

    class Pairs(list):
        pass

    def walk(value, path):
        if isinstance(value, Pairs):
            mapping = object()
            for key, child in value:
                keys.append((mapping, path, key))
                walk(child, path + (key,))
        elif isinstance(value, list):
            for child in value:
                walk(child, path)

    document = json.loads(text, object_pairs_hook=Pairs)
    walk(document, ())
    first = None
    if isinstance(document, Pairs) and document and document[0][0] == "schema" and isinstance(document[0][1], str):
        first = document[0][1]
    return first, keys


def strip_comment(line):
    quote = None
    for i, c in enumerate(line):
        if quote:
            if c == quote:
                quote = None
        elif c in "\"'" and (i == 0 or line[i - 1] in QUOTE_OPENS_AFTER):
            quote = c
        elif c == "#" and (i == 0 or line[i - 1] in " \t"):
            return line[:i].rstrip()
    return line.rstrip()


def unquote(key):
    return key[1:-1] if len(key) > 1 and key[0] == key[-1] and key[0] in "\"'" else key


def depth(text):
    """How many flow brackets `text` leaves open."""
    open_, quote = 0, None
    for i, c in enumerate(text):
        if quote:
            if c == quote:
                quote = None
        elif c in "\"'" and (i == 0 or text[i - 1] in QUOTE_OPENS_AFTER):
            quote = c
        elif c in "[{":
            open_ += 1
        elif c in "]}":
            open_ -= 1
    return open_


def flow(text, path, keys):
    """Adds the keys of a flow collection (`{...}` or `[...]`) at `path`."""
    stack, token, quote = [], "", None  # stack of [bracket, mapping, path of the collection, path of the value being read]
    for i, c in enumerate(text):
        if quote:
            token += c
            if c == quote:
                quote = None
        elif c in "\"'" and not token.strip():
            quote = c
            token += c
        elif c in "[{":
            here = stack[-1][3] if stack else path
            stack.append([c, object(), here, here])
            token = ""
        elif c == ":" and stack and stack[-1][0] == "{" and (text[i + 1:i + 2] in ("", " ", "{", "[") or token.strip()[-1:] in "\"'"):
            frame = stack[-1]
            key = unquote(token.strip())
            keys.append((frame[1], frame[2], key))
            frame[3] = frame[2] + (key,)
            token = ""
        elif c in "]},":
            if c != "," and stack:
                stack.pop()
            elif stack:
                stack[-1][3] = stack[-1][2]
            token = ""
        else:
            token += c


def read_yaml(text):
    """(the value of `schema` when it is the first key, [(mapping, path, key)]) of a YAML document."""
    keys, stack, first, seen_content = [], [], None, False  # stack of [column, mapping, path, path of the last key]
    lines = text.split("\n")
    i = 0
    while i < len(lines):
        line = strip_comment(lines[i])
        i += 1
        content = line.lstrip()
        if not content or content in ("---", "..."):
            continue
        column = len(line) - len(content)
        if not seen_content:
            seen_content = True
            if column == 0 and content.startswith("schema: "):
                first = unquote(content[len("schema: "):].strip())
        while content == "-" or content.startswith("- "):
            while stack and stack[-1][0] > column:
                stack.pop()
            rest = content[1:].lstrip()
            column += len(content) - len(rest)
            content = rest
        if not content:
            continue
        match = KEY.match(content)
        if match:
            while stack and stack[-1][0] > column:
                stack.pop()
            if not stack or stack[-1][0] < column:
                path = stack[-1][3] if stack else ()
                stack.append([column, object(), path, path])
            frame = stack[-1]
            key = unquote(match.group(1))
            keys.append((frame[1], frame[2], key))
            frame[3] = frame[2] + (key,)
            value = content[match.end():].strip()
            path = frame[3]
        else:
            value = content
            path = stack[-1][3] if stack else ()
        if value[:1] in ("{", "["):
            while depth(value) > 0 and i < len(lines):
                value += " " + strip_comment(lines[i]).strip()
                i += 1
            flow(value, path, keys)
        elif re.match(r"[|>][+-]?\d*\Z", value):
            while i < len(lines) and (not lines[i].strip() or len(lines[i]) - len(lines[i].lstrip()) > column):
                i += 1
    return first, keys
