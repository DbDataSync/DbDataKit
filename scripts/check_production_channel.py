#!/usr/bin/env python3
"""No code decides that a channel is production by its name.

Whether a channel is production is its kind in the install's lifecycle (`lifecycles/default.yaml`, `ReleaseChannelList`), asked through
`ReleaseChannelNames.IsProduction(channels, name)` in .NET and `isProduction(channels, name)` of `@dbdatakit/shell` in the screens. The name `prod` is only
the channel a call that names none goes to and the production channel of a new install. This check fails on a comparison of a channel with `prod` or with a
constant that holds it (`ReleaseChannelNames.Production`, `DefinitionStore.Production`, the shell's `PRODUCTION`) in the
product code: `Shared/src`, each product's `src` and `Shared/web/<package>/src` (tests are left out). A default that compares on purpose is listed below in
ALLOWED with why; a new one is added there with its reason.

A definition that belongs to no channel is kept under a storage key (`DefinitionStore.StorageKeyPrefix` and a name), which no channel name can be. Each
storage key is listed below in STORAGE with what it keeps; the check fails on one made anywhere else.
Design: docs/publishing.md#the-lifecycle

Run from anywhere: python3 scripts/check_production_channel.py [root]
"""
import os
import re
import sys

# the constants that hold the name `prod`
CONSTANT = r"(?:[A-Za-z_][\w.]*\.)?(?:ReleaseChannelNames|DefinitionStore)\.Production\b"
PROD = r"(?:\"prod\"|'prod'|`prod`)"
CS = re.compile(
    rf"(?:==|!=)\s*(?:{CONSTANT}|{PROD})|(?:{CONSTANT}|{PROD})\s*(?:==|!=)|Equals\([^;]*?(?:{CONSTANT}|{PROD})"
)
TS = re.compile(rf"(?:===|!==|==|!=)\s*(?:\bPRODUCTION\b|{PROD})|(?:\bPRODUCTION\b|{PROD})\s*(?:===|!==|==|!=)")

# (path relative to the root, a text the line holds): why the comparison is right there
ALLOWED = {
    ("Shared/web/shell/src/channels.ts", "channel === PRODUCTION"):
        "the definition: until the list arrives, a screen answers as a new install's list, whose one production channel is prod",
    ("Shared/web/shell/src/channels.ts", "channel === PRODUCTION ? channel : PRODUCTION"):
        "the definition: a new install's list, read before the list arrives",
    ("Shared/web/shell/src/channels.ts", "channel === PRODUCTION ? 0 : 1"):
        "the definition: a new install's order, read before the list arrives",
    ("Shared/src/DbDataKit.Delivery/DeliveryTypes.cs", "DefinitionStore.Production"):
        "a set of delivery channels made by hand (tests, a host with no bindings) knows only the channel a message that names none goes to",
    ("Shared/src/DbDataKit.Delivery/DeliveryService.cs", "release == DbDataKit.State.DefinitionStore.Production ? null : release"):
        "a message in the channel that names none goes to is stored with no release channel, as one that names none",
    ("DbDataGateway/src/DbDataGateway.Server/Management/GatewayModelMoves.cs", "channel != DefinitionStore.Production"):
        "a Gateway serves its models from the channel a call that names none goes to, whatever the lifecycle calls it: a change in another channel changes nothing served",
    ("DbDataGateway/src/DbDataGateway.Server/Management/GatewayModelMoves.cs", "f.Channel == DefinitionStore.Production"):
        "the definitions that read the models a Gateway serves are those of the same channel the models are served from",
}

# (path relative to the root, a text the line holds): what the storage key made there keeps
STORAGE = {
    ("Shared/src/DbDataKit.Apps.Instances/AppInstances.cs", 'DefinitionStore.StorageKeyPrefix + "app-instances"'):
        "every app instance of a Gateway group, whatever channel it runs (its channel is a field of the instance)",
}
STORAGE_KEY = re.compile(r"StorageKeyPrefix\s*\+")

SOURCE_DIRS = ["Shared/src"]


def product_sources(root):
    out = list(SOURCE_DIRS)
    for name in sorted(os.listdir(root)):
        if name.startswith("DbData") and os.path.isdir(os.path.join(root, name, "src")):
            out.append(f"{name}/src")
    web = os.path.join(root, "Shared", "web")
    if os.path.isdir(web):
        for name in sorted(os.listdir(web)):
            if os.path.isdir(os.path.join(web, name, "src")):
                out.append(f"Shared/web/{name}/src")
    return out


def is_test(name):
    return ".test." in name or ".spec." in name or name.endswith("Tests.cs")


def files(root):
    for top in product_sources(root):
        base = os.path.join(root, top)
        if not os.path.isdir(base):
            continue
        for folder, dirs, names in os.walk(base):
            dirs[:] = [d for d in dirs if d not in ("node_modules", "bin", "obj", "dist")]
            for name in names:
                if is_test(name):
                    continue
                if name.endswith(".cs") or name.endswith(".ts") or name.endswith(".tsx"):
                    path = os.path.join(folder, name)
                    yield os.path.relpath(path, root).replace(os.sep, "/"), path


def problems(root):
    out = []
    for rel, path in files(root):
        pattern = CS if rel.endswith(".cs") else TS
        with open(path, encoding="utf-8", errors="replace") as f:
            for number, line in enumerate(f, 1):
                if rel.endswith(".cs") and STORAGE_KEY.search(line) and not any(rel == file and text in line for (file, text) in STORAGE):
                    out.append(f"{rel}:{number}: makes a storage key that STORAGE in scripts/check_production_channel.py does not list; add it there with what it keeps: {line.strip()[:160]}")
                if not pattern.search(line):
                    continue
                if any(rel == file and text in line for (file, text) in ALLOWED):
                    continue
                out.append(f"{rel}:{number}: compares a channel with the name prod; ask the channels list whether it is production "
                           f"(ReleaseChannelNames.IsProduction(channels, name), or isProduction(channels, name) in the screens): {line.strip()[:160]}")
    return out


def main(argv):
    root = os.path.abspath(argv[1]) if len(argv) > 1 else os.path.abspath(os.path.join(os.path.dirname(__file__), ".."))
    found = problems(root)
    for line in found:
        print(line)
    print("OK: no code decides production by the channel's name" if not found else f"{len(found)} problem(s)")
    return 1 if found else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
