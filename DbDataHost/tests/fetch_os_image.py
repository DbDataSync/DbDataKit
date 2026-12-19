"""Downloads an operating system image the VM keeper pins (Shared/src/DbDataKit.VmKeeper/os-images.json) into a folder and checks it.

    python3 -I DbDataHost/tests/fetch_os_image.py <os> <version> <folder>

It prints the path of the image the keeper reads: <folder>/<os>-<version>-qemu.img. A file already there with the pinned SHA-256 is kept, so a
folder restored from a cache is not downloaded again. A compressed download is checked against its own pinned SHA-256 before it is unpacked, and
the unpacked file against the image's. A hash that differs fails naming both. A failed download is tried twice more.
Design: docs/vm-keeper.md#the-operating-system-images
"""
import hashlib
import json
import lzma
import os
import sys
import time
import urllib.request

PINS = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..", "Shared", "src", "DbDataKit.VmKeeper", "os-images.json")
CHUNK = 1 << 20


def sha256_of(path):
    digest = hashlib.sha256()
    with open(path, "rb") as f:
        for block in iter(lambda: f.read(CHUNK), b""):
            digest.update(block)
    return digest.hexdigest()


def download(url, path):
    for attempt in range(1, 4):
        try:
            with urllib.request.urlopen(url, timeout=60) as answer, open(path, "wb") as out:
                while block := answer.read(CHUNK):
                    out.write(block)
            return
        except OSError as e:
            print(f"the download of {url} failed (attempt {attempt} of 3): {e}", file=sys.stderr)
            if attempt == 3:
                raise
            time.sleep(10 * attempt)


def fetch(os_name, version, folder):
    with open(PINS, encoding="utf-8") as f:
        pins = json.load(f)["images"]
    found = [p for p in pins if p["os"] == os_name and p["version"] == version and p["platform"] == "qemu"]
    if not found:
        known = ", ".join(f"{p['os']} {p['version']}" for p in pins)
        raise SystemExit(f"{os_name} {version} is not a pinned image; the pinned ones are {known}")
    pin = found[0]
    os.makedirs(folder, exist_ok=True)
    image = os.path.join(folder, f"{os_name}-{version}-qemu.img")
    if os.path.exists(image) and sha256_of(image) == pin["sha256"]:
        return image
    part = image + ".download"
    download(pin["url"], part)
    if pin["compression"] is not None:
        got = sha256_of(part)
        if got != pin["download_sha256"]:
            os.remove(part)
            raise SystemExit(f"the download of {pin['url']} has the SHA-256 {got}, not the pinned {pin['download_sha256']}")
        if pin["compression"] != "xz":
            raise SystemExit(f"the image {os_name} {version} is compressed with {pin['compression']}, which this script does not unpack")
        unpacked = image + ".unpacked"
        with lzma.open(part, "rb") as source, open(unpacked, "wb") as out:
            while block := source.read(CHUNK):
                out.write(block)
        os.remove(part)
        part = unpacked
    got = sha256_of(part)
    if got != pin["sha256"]:
        os.remove(part)
        raise SystemExit(f"the image {os_name} {version} has the SHA-256 {got}, not the pinned {pin['sha256']}")
    os.replace(part, image)
    return image


if __name__ == "__main__":
    if len(sys.argv) != 4:
        raise SystemExit("usage: fetch_os_image.py <os> <version> <folder>")
    print(fetch(*sys.argv[1:]))
