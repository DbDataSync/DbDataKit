#!/usr/bin/env python3
"""The products `.github/workflows/dist-republish.yml` offers are exactly the products that have a dist file (`<Product>/dist.json`,
`DbDataOdbcProxy/dist-x64.json`): a product added to the suite is republishable, and a product that was removed is no longer offered. The
workflow finds a product's dist file by the name inside it, so the list of options is the only place that names the products. Standard library
only. Exit code 1 when the two differ."""
import glob
import json
import os
import re
import sys

WORKFLOW = ".github/workflows/dist-republish.yml"


def products(root):
    names = set()
    for path in glob.glob(os.path.join(root, "*", "dist*.json")):
        with open(path, encoding="utf-8") as f:
            names.add(json.load(f)["product"])
    return names


def offered(root):
    with open(os.path.join(root, WORKFLOW), encoding="utf-8") as f:
        m = re.search(r"options:\s*\[([^\]]*)\]", f.read())
    return {n.strip() for n in m.group(1).split(",") if n.strip()} if m else set()


def problems(root):
    have, listed = products(root), offered(root)
    found = [f"{WORKFLOW}: the product {n} has a dist file and is not in the options" for n in sorted(have - listed)]
    found += [f"{WORKFLOW}: the option {n} names no product with a dist file" for n in sorted(listed - have)]
    return found


def main(root):
    found = problems(root)
    for line in found:
        print(line)
    if not found:
        print("dist-republish.yml offers every product that has a dist file")
    return 1 if found else 0


if __name__ == "__main__":
    sys.exit(main(os.path.dirname(os.path.dirname(os.path.abspath(__file__)))))
