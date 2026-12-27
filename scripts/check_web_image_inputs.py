#!/usr/bin/env python3
"""Every file the web apps' build reads from outside Shared/web reaches the stage `web` of dist/images/Dockerfile.base.

The stage copies only some folders of the repository into its build context, so the images do not rebuild the web apps on every change to the
.NET code. A web package that reads a file from elsewhere in the repository (a schema, a registry, a limit defined once for .NET and the web, a
module's docs) gets it only when the stage copies it and dist/images/Dockerfile.base.dockerignore lets it through. When it does not, a static
import fails the image's build (TS2307) and an `import.meta.glob` quietly finds nothing, so the image's screens miss what the checkout's have.
docs/ci-lessons.md, "Console image / publish".

The files read are found the way the build reads them, in each web package's sources (src/ and build/, test files left out):

  * a static import or export from a relative path that leaves Shared/web,
  * each pattern of an `import.meta.glob(...)` that leaves Shared/web (a `!` pattern only narrows another),
  * each docs folder a package registers (`"dbdatakit": {"docs": ...}` in its package.json) and the screenshots folder beside it, which the
    console's build turns into its docs pages (Shared/web/console/build/moduleDocs.mjs).

This fails when such a path names no file in the repository (the build would read nothing), or when a file it names is not under a COPY of the
stage `web` or is left out by the .dockerignore.

Run from anywhere: python3 -I scripts/check_web_image_inputs.py [root]
"""
import glob
import json
import os
import re
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import repo_files  # noqa: E402

DOCKERFILE = "dist/images/Dockerfile.base"
DOCKERIGNORE = "dist/images/Dockerfile.base.dockerignore"
STAGE = "web"
WEB = "Shared/web"
SOURCE = re.compile(r"\.(?:ts|tsx|js|mjs)$")
TEST = re.compile(r"\.test\.(?:ts|tsx|js|mjs)$")
STATIC = re.compile(r"""(?:^|[;\s])(?:import|export)\s[^'";]*?\sfrom\s*['"](\.{1,2}/[^'"]+)['"]|(?:^|[;\s])import\s*['"](\.{1,2}/[^'"]+)['"]""", re.M)
GLOB_CALL = re.compile(r"import\.meta\.glob(?:<[^>]*>)?\(\s*(\[[^\]]*\]|'[^']*'|\"[^\"]*\")", re.S)
STRING = re.compile(r"""'([^']*)'|"([^"]*)\"""")


def read(path):
    with open(path, encoding="utf-8") as f:
        return f.read()


def norm(path):
    return os.path.normpath(path).replace(os.sep, "/")


def outside_web(path):
    return not (path == WEB or path.startswith(WEB + "/"))


def expand_braces(pattern):
    """`a/{b,c}/d` as `a/b/d` and `a/c/d`, as the glob of Vite reads it."""
    m = re.search(r"\{([^{}]*)\}", pattern)
    if not m:
        return [pattern]
    return [x for part in m.group(1).split(",") for x in expand_braces(pattern[:m.start()] + part + pattern[m.end():])]


def files_of(root, path):
    """The repository files a path names: a file, every file below a folder, or what a glob pattern matches."""
    found = []
    for one in expand_braces(path):
        for hit in glob.glob(os.path.join(root, one), recursive=True):
            rel = norm(os.path.relpath(hit, root))
            if os.path.isfile(hit):
                found.append(rel)
            elif os.path.isdir(hit):
                found += [norm(os.path.relpath(os.path.join(d, n), root))
                          for d, _, names in repo_files.walk(hit) for n in names]
    return sorted(set(found))


def package_folders(root):
    web = os.path.join(root, WEB)
    if not os.path.isdir(web):
        return []
    return sorted(n for n in os.listdir(web) if os.path.isfile(os.path.join(web, n, "package.json")))


def inputs(root):
    """(where it is read, the path or pattern relative to the root) for every read that leaves Shared/web."""
    reads = []
    for package in package_folders(root):
        folder = os.path.join(root, WEB, package)
        for sub in ("src", "build"):
            for d, _, names in repo_files.walk(os.path.join(folder, sub)):
                for name in sorted(names):
                    if not SOURCE.search(name) or TEST.search(name):
                        continue
                    path = os.path.join(d, name)
                    here = norm(os.path.relpath(d, root))
                    where = norm(os.path.relpath(path, root))
                    text = read(path)
                    for m in STATIC.finditer(text):
                        target = norm(os.path.join(here, (m.group(1) or m.group(2)).split("?", 1)[0]))
                        if outside_web(target):
                            reads.append((where, target))
                    for m in GLOB_CALL.finditer(text):
                        for s in STRING.finditer(m.group(1)):
                            pattern = s.group(1) if s.group(1) is not None else s.group(2)
                            if pattern.startswith("!") or not pattern.startswith("."):
                                continue
                            target = norm(os.path.join(here, pattern))
                            if outside_web(target):
                                reads.append((where, target))
        manifest = os.path.join(folder, "package.json")
        docs = (json.loads(read(manifest)).get("dbdatakit") or {}).get("docs")
        for one in (docs if isinstance(docs, list) else [docs] if docs else []):
            target = norm(os.path.join(WEB, package, one.get("dir", "")))
            reads.append((f"{WEB}/{package}/package.json", target))
            screenshots = norm(os.path.join(target, "..", "screenshots"))
            if os.path.isdir(os.path.join(root, screenshots)):
                reads.append((f"{WEB}/{package}/package.json", screenshots))
    return reads


def stage_copies(root):
    """The sources of the COPY instructions of the stage, relative to the build context (the repository's root)."""
    sources, inside = [], False
    for line in read(os.path.join(root, DOCKERFILE)).splitlines():
        words = line.split()
        if words[:1] == ["FROM"]:
            inside = len(words) >= 4 and words[2].upper() == "AS" and words[3] == STAGE
            continue
        if inside and words[:1] == ["COPY"]:
            args = [w for w in words[1:] if not w.startswith("--")]
            sources += [norm(a) for a in args[:-1]]
    return sources


def ignore_rules(root):
    rules = []
    for line in read(os.path.join(root, DOCKERIGNORE)).splitlines():
        line = line.strip()
        if not line or line.startswith("#"):
            continue
        keep = line.startswith("!")
        pattern = line[1:] if keep else line
        rules.append((keep, pattern_regex(pattern.strip("/"))))
    return rules


def pattern_regex(pattern):
    """A .dockerignore pattern as a regular expression: `**` any number of folders, `*` and `?` within one name."""
    out, i = "", 0
    while i < len(pattern):
        if pattern.startswith("**/", i):
            out, i = out + "(?:.*/)?", i + 3
        elif pattern.startswith("**", i):
            out, i = out + ".*", i + 2
        elif pattern[i] == "*":
            out, i = out + "[^/]*", i + 1
        elif pattern[i] == "?":
            out, i = out + "[^/]", i + 1
        else:
            out, i = out + re.escape(pattern[i]), i + 1
    return re.compile(out + r"\Z")


def ignored(rules, path):
    """Docker's rule: the last pattern that matches the file or a folder above it decides; a `!` pattern keeps it."""
    parts = path.split("/")
    prefixes = ["/".join(parts[:n]) for n in range(1, len(parts) + 1)]
    result = False
    for keep, regex in rules:
        if any(regex.match(p) for p in prefixes):
            result = not keep
    return result


def copied(sources, path):
    return any(source == "." or path == source or path.startswith(source + "/") or
               (any(c in source for c in "*?[") and re.match(pattern_regex(source), path)) for source in sources)


def check(root):
    problems = []
    if not os.path.isfile(os.path.join(root, DOCKERFILE)):
        return problems
    sources = stage_copies(root)
    rules = ignore_rules(root) if os.path.isfile(os.path.join(root, DOCKERIGNORE)) else []
    for where, target in inputs(root):
        files = files_of(root, target)
        if not files:
            problems.append(f"{where}: reads {target}, which names no file in the repository, so the build reads nothing there")
            continue
        missing = [f for f in files if not copied(sources, f)]
        left_out = [f for f in files if f not in missing and ignored(rules, f)]
        if missing:
            problems.append(f"{where}: reads {target}, but the stage {STAGE} of {DOCKERFILE} copies no folder that holds {missing[0]}"
                            f"{f' (and {len(missing) - 1} more)' if len(missing) > 1 else ''}; add a COPY of it to the stage")
        if left_out:
            problems.append(f"{where}: reads {target}, but {DOCKERIGNORE} leaves out {left_out[0]}"
                            f"{f' (and {len(left_out) - 1} more)' if len(left_out) > 1 else ''}; let it through with a ! line")
    return problems


def main(argv):
    root = os.path.abspath(argv[1]) if len(argv) > 1 else os.path.abspath(os.path.join(os.path.dirname(__file__), ".."))
    problems = check(root)
    for problem in problems:
        print(problem)
    if problems:
        print(f"{len(problems)} problem(s)")
        return 1
    print(f"every file the web apps read from outside {WEB} reaches the stage {STAGE} of {DOCKERFILE}")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
