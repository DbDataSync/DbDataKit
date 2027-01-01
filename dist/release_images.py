#!/usr/bin/env python3
"""The images of one suite release, and the runtime image the sandbox launcher's files name.

The suite release pushes an image per service (the console, the Gateway, the Runner and the Workspace), the runtime image of sandboxed runs, the
egress sidecar's image (the host service's way out with `network: gateway`), the host service's own image and the Gateway's export variant, each to ghcr.io/<owner>/<image>, and copies there the PostgreSQL image the host service starts as its state database
(`state`, ghcr.io/<owner>/dbdatakit-state). This script writes the file that lists them, `images.json`, which the host service's release carries:
each image named by its digest and all of them in one registry, so a machine that installs or upgrades the services pulls exactly the images that
were released, from one place.

    release_images.py write --version 2026.12.13.1415 --commit <sha> --out images.json \\
        console=ghcr.io/example/dbdatakit-console@sha256:<digest> gateway=... runner=... workspace=... runtime=... egress=... gateway-export=... \\
        host=ghcr.io/example/dbdatakit-host@sha256:<digest> state=ghcr.io/example/dbdatakit-state@sha256:<digest>
    release_images.py check images.json
    release_images.py subjects images.json
    release_images.py pin-runtime --file sandbox/runtimes.yaml --image ghcr.io/example/dbdatakit-runtime@sha256:<digest>

`images.json`:

    {
      "schema": "dbdatakit-release-images/3",
      "version": "2026.12.13.1415",
      "commit": "<the released commit>",
      "images": {
        "console": "ghcr.io/example/dbdatakit-console@sha256:<digest>",
        ...
      }
    }

`subjects` prints each image as `<sha256 hex>  <image without its digest>`, the lines of the subject checksums the release's attestation is
signed over beside the release's files (docs/host-service.md, "Signed releases").

`pin-runtime` writes the runtime image under `dotnet` in the launcher's runtimes file (runtimes.yaml on Linux, runtimes.wslc.yaml on Windows), in
place of the image the file named, and keeps the file's comments.
Design: docs/releases.md#the-images-of-a-release
"""
import argparse
import json
import pathlib
import re
import sys

SCHEMA = "dbdatakit-release-images/3"
# the services' images, the runtime image, the egress sidecar's image, the state database's image and the host service's own image, which the host
# runs from, are in every release; the export variant only when the commit has the export layer; `vault`, the OpenBao image of the zones' nodes
# (dist/images/openbao.pin), in every release from the one that first carries it, and absent from a file written before
REQUIRED = ("console", "gateway", "runner", "workspace", "runtime", "egress", "state", "host")
OPTIONAL = ("gateway-export", "vault")
PINNED = re.compile(r"[a-z0-9]+(?:[._-][a-z0-9]+)*(?::\d+)?(?:/[a-z0-9]+(?:[._-][a-z0-9]+)*)+@sha256:[0-9a-f]{64}")
VERSION = re.compile(r"\d{4}\.\d+\.\d+\.\d+(?:-beta|-snapshot\.g[0-9a-f]+)?")
COMMIT = re.compile(r"[0-9a-f]{40}")
RUNTIME_ENTRY = re.compile(r"^dotnet\s*:")


def problems_of(document):
    """What is wrong with an images.json document, as sentences; empty when it is well formed."""
    found = []
    if not isinstance(document, dict):
        return ["the file is not a JSON object"]
    if document.get("schema") != SCHEMA:
        found.append(f"`schema` is {document.get('schema')!r}, and this file must be {SCHEMA!r}")
    if not VERSION.fullmatch(str(document.get("version", ""))):
        found.append(f"`version` is {document.get('version')!r}, which is not a release version (YYYY.M.D.HHmm, with -beta or -snapshot.g<sha>)")
    if not COMMIT.fullmatch(str(document.get("commit", ""))):
        found.append(f"`commit` is {document.get('commit')!r}, which is not a full commit id")
    images = document.get("images")
    if not isinstance(images, dict):
        return found + ["`images` is not an object of names and images"]
    for name in REQUIRED:
        if name not in images:
            found.append(f"`images` has no `{name}`")
    for name, image in images.items():
        if name not in REQUIRED + OPTIONAL:
            found.append(f"`images` names `{name}`, which is not one of {', '.join(REQUIRED + OPTIONAL)}")
        elif not isinstance(image, str) or not PINNED.fullmatch(image):
            found.append(f"`images.{name}` is {image!r}, which is not an image named by its digest (<registry>/<name>@sha256:<64 hex digits>)")
    # an install pulls every image of a release from the place the console's comes from
    home = repository_of(images.get("console"))
    for name, image in images.items():
        if home and isinstance(image, str) and PINNED.fullmatch(image) and repository_of(image) != home:
            found.append(f"`images.{name}` is in {repository_of(image)}, and every image of a release is in {home}, where the console's is")
    return found


def repository_of(image):
    """The registry and owner an image is under (`ghcr.io/example` of `ghcr.io/example/dbdatakit-runner@sha256:...`), or None."""
    if not isinstance(image, str) or "/" not in image.split("@", 1)[0]:
        return None
    return image.split("@", 1)[0].rsplit("/", 1)[0]


def write(args):
    images = {}
    for pair in args.images:
        name, sep, image = pair.partition("=")
        if not sep:
            raise SystemExit(f"'{pair}' is not <name>=<image>")
        if name in images:
            raise SystemExit(f"the image `{name}` is named twice")
        images[name] = image
    document = {"schema": SCHEMA, "version": args.version, "commit": args.commit, "images": images}
    problems = problems_of(document)
    if problems:
        raise SystemExit("the release's images cannot be written:\n  " + "\n  ".join(problems))
    out = pathlib.Path(args.out)
    out.write_text(json.dumps(document, indent=2) + "\n", encoding="utf-8", newline="\n")
    print(f"{out}: " + ", ".join(f"{name} {image}" for name, image in images.items()))


def check(args):
    path = pathlib.Path(args.file)
    try:
        document = json.loads(path.read_text(encoding="utf-8"))
    except (OSError, ValueError) as ex:
        raise SystemExit(f"{path}: cannot be read: {ex}") from ex
    problems = problems_of(document)
    if problems:
        raise SystemExit(f"{path}:\n  " + "\n  ".join(problems))
    for name, image in document["images"].items():
        print(f"{name:15} {image}")


def subjects(args):
    path = pathlib.Path(args.file)
    try:
        document = json.loads(path.read_text(encoding="utf-8"))
    except (OSError, ValueError) as ex:
        raise SystemExit(f"{path}: cannot be read: {ex}") from ex
    problems = problems_of(document)
    if problems:
        raise SystemExit(f"{path}:\n  " + "\n  ".join(problems))
    for image in document["images"].values():
        name, _, digest = image.partition("@sha256:")
        print(f"{digest}  {name}")


def pin_runtime(args):
    if not PINNED.fullmatch(args.image):
        raise SystemExit(f"'{args.image}' is not an image named by its digest (<registry>/<name>@sha256:<64 hex digits>)")
    path = pathlib.Path(args.file)
    lines = [line for line in path.read_text(encoding="utf-8").splitlines() if not RUNTIME_ENTRY.match(line)]
    lines.append(f"dotnet: {args.image}")
    path.write_text("\n".join(lines) + "\n", encoding="utf-8", newline="\n")
    print(f"{path}: dotnet: {args.image}")


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    sub = parser.add_subparsers(dest="command", required=True)
    w = sub.add_parser("write", help="write images.json for one release")
    w.add_argument("--version", required=True)
    w.add_argument("--commit", required=True)
    w.add_argument("--out", required=True)
    w.add_argument("images", nargs="+", help="<name>=<image>@sha256:<digest>, one per image")
    w.set_defaults(func=write)
    c = sub.add_parser("check", help="check an images.json and print its images")
    c.add_argument("file")
    c.set_defaults(func=check)
    s = sub.add_parser("subjects", help="print each image of an images.json as a subject checksum line (<sha256 hex>  <image>)")
    s.add_argument("file")
    s.set_defaults(func=subjects)
    p = sub.add_parser("pin-runtime", help="name the runtime image under `dotnet` in a runtimes file of the sandbox launcher")
    p.add_argument("--file", required=True)
    p.add_argument("--image", required=True)
    p.set_defaults(func=pin_runtime)
    args = parser.parse_args()
    args.func(args)


if __name__ == "__main__":
    sys.exit(main())
