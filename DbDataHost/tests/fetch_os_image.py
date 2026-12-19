"""Downloads an operating system image the VM keeper pins (Shared/src/DbDataKit.VmKeeper/os-images.json) into a folder and checks it.

    python3 -I DbDataHost/tests/fetch_os_image.py <os> <version> <folder> [qemu|hyperv]

It prints the path of the image the keeper reads. The download is kept as the vendor published it in <folder>/downloads/, which is the folder a
CI cache keeps; a file there with the pinned SHA-256 is not downloaded again. An uncompressed download is the image itself. A compressed one is
checked against its own pinned SHA-256 and unpacked (xz, or the one file of a zip) to <folder>/<os>-<version>-<platform>.<img or vhdx>, which is
checked against the image's. A hash that differs fails naming both. A failed download is tried again by curl. The platform is qemu unless given.
Design: docs/vm-keeper.md#the-operating-system-images
"""
import hashlib
import json
import lzma
import os
import subprocess
import sys
import zipfile

PINS = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..", "Shared", "src", "DbDataKit.VmKeeper", "os-images.json")
CHUNK = 1 << 20


def sha256_of(path):
    digest = hashlib.sha256()
    with open(path, "rb") as f:
        for block in iter(lambda: f.read(CHUNK), b""):
            digest.update(block)
    return digest.hexdigest()


def download(url, path):
    # curl, as the repository's other fetch scripts use: Flatcar's server answers 403 to Python's own client
    subprocess.run(["curl", "-fsSL", "--connect-timeout", "30", "--max-time", "900", "--retry", "5", "--retry-all-errors", "--retry-delay", "5", "-o", path, url], check=True)


def fetch(os_name, version, folder, platform="qemu"):
    with open(PINS, encoding="utf-8") as f:
        pins = json.load(f)["images"]
    found = [p for p in pins if p["os"] == os_name and p["version"] == version and p["platform"] == platform]
    if not found:
        known = ", ".join(f"{p['os']} {p['version']}" for p in pins)
        raise SystemExit(f"{os_name} {version} is not a pinned image for {platform}; the pinned ones are {known}")
    pin = found[0]
    downloads = os.path.join(folder, "downloads")
    os.makedirs(downloads, exist_ok=True)
    compressed = pin["compression"] is not None
    expected = pin["download_sha256"] if compressed else pin["sha256"]
    # Flatcar names each release's image the same, so the download's name starts with the system and the version
    download_file = os.path.join(downloads, f"{os_name}-{version}-" + pin["url"].rsplit("/", 1)[1])
    if not (os.path.exists(download_file) and sha256_of(download_file) == expected):
        part = download_file + ".part"
        download(pin["url"], part)
        got = sha256_of(part)
        if got != expected:
            os.remove(part)
            raise SystemExit(f"the download of {pin['url']} has the SHA-256 {got}, not the pinned {expected}")
        os.replace(part, download_file)
    if not compressed:
        return download_file
    if pin["compression"] not in ("xz", "zip"):
        raise SystemExit(f"the image {os_name} {version} is compressed with {pin['compression']}, which this script does not unpack")
    image = os.path.join(folder, f"{os_name}-{version}-{platform}." + ("vhdx" if platform == "hyperv" else "img"))
    if os.path.exists(image) and sha256_of(image) == pin["sha256"]:
        return image
    unpacked = image + ".part"
    if pin["compression"] == "xz":
        with lzma.open(download_file, "rb") as source, open(unpacked, "wb") as out:
            while block := source.read(CHUNK):
                out.write(block)
    else:
        with zipfile.ZipFile(download_file) as archive:
            members = [m for m in archive.infolist() if not m.is_dir()]
            if len(members) != 1:
                raise SystemExit(f"the download of {os_name} {version} holds {len(members)} files, not the one image")
            with archive.open(members[0]) as source, open(unpacked, "wb") as out:
                while block := source.read(CHUNK):
                    out.write(block)
    got = sha256_of(unpacked)
    if got != pin["sha256"]:
        os.remove(unpacked)
        raise SystemExit(f"the image {os_name} {version} unpacked has the SHA-256 {got}, not the pinned {pin['sha256']}")
    os.replace(unpacked, image)
    return image


if __name__ == "__main__":
    if len(sys.argv) not in (4, 5):
        raise SystemExit("usage: fetch_os_image.py <os> <version> <folder> [qemu|hyperv]")
    print(fetch(*sys.argv[1:]))
