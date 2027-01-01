#!/usr/bin/env python3
"""A stand-in for Sigstore and the release workflow, for the install tests: a Fulcio root and a Rekor key made for the test, written as a trust file
(dbdatakit-release-trust/1, as dist/release-trust.json is), and a release attestation (release.sigstore.json) signed as GitHub's artifact attestations sign:
an in-toto statement of the subjects, a DSSE signature with a key whose certificate names the workflow at its ref and the commit it ran at, and a
log entry with the log's signed entry timestamp. The signer, its refs and the certificate's extensions are the suite's, from dist/release-trust.json.
Standard library and the openssl command only.

    python3 -I dist/tests/sign_release.py trust <folder>                      writes <folder>/trust.json and the keys beside it
    python3 -I dist/tests/sign_release.py sign <folder> <out> [--signer <workflow>@<ref>] [--commit <commit>] [--file <path>]... [--image <name>@sha256:<hex>]...

Design: docs/host-service.md#signed-releases
"""
import argparse
import base64
import hashlib
import json
import pathlib
import subprocess
import tempfile
import time

SUITE_TRUST = json.loads((pathlib.Path(__file__).resolve().parent.parent / "release-trust.json").read_text(encoding="utf-8"))
SUITE = SUITE_TRUST["signer"]
EXTENSIONS = SUITE_TRUST["certificate"]
WORKFLOW = f"https://github.com/{SUITE['repository']}/{SUITE['workflow']}"
# the commit a test release is built from, as its images.json records it
COMMIT = "26d16513386ffaa790b1c32f927544f1322e4194"
PAYLOAD_TYPE = "application/vnd.in-toto+json"
LOG_INDEX = 1234


def openssl(*args, data=None):
    return subprocess.run(["openssl", *args], input=data, check=True, capture_output=True).stdout


def der_b64(pem_file):
    return base64.b64encode(openssl("x509", "-in", str(pem_file), "-outform", "der")).decode()


def make_trust(folder):
    folder = pathlib.Path(folder)
    folder.mkdir(parents=True, exist_ok=True)
    openssl("ecparam", "-name", "prime256v1", "-genkey", "-noout", "-out", str(folder / "root.key"))
    openssl("req", "-x509", "-new", "-key", str(folder / "root.key"), "-subj", "/O=sigstore.test/CN=sigstore", "-days", "365",
            "-addext", "basicConstraints=critical,CA:TRUE", "-addext", "keyUsage=critical,keyCertSign", "-out", str(folder / "root.pem"))
    openssl("ecparam", "-name", "prime256v1", "-genkey", "-noout", "-out", str(folder / "log.key"))
    log_der = openssl("ec", "-in", str(folder / "log.key"), "-pubout", "-outform", "der")
    trust = {
        "schema": "dbdatakit-release-trust/1",
        "signer": SUITE,
        "certificate": EXTENSIONS,
        "sigstore": {
            "mediaType": "application/vnd.dev.sigstore.trustedroot+json;version=0.1",
            "tlogs": [{
                "baseUrl": "https://rekor.sigstore.test",
                "hashAlgorithm": "SHA2_256",
                "publicKey": {"rawBytes": base64.b64encode(log_der).decode(), "keyDetails": "PKIX_ECDSA_P256_SHA_256",
                              "validFor": {"start": "2020-01-01T00:00:00Z"}},
                "logId": {"keyId": base64.b64encode(hashlib.sha256(log_der).digest()).decode()},
            }],
            "certificateAuthorities": [{
                "uri": "https://fulcio.sigstore.test",
                "certChain": {"certificates": [{"rawBytes": der_b64(folder / "root.pem")}]},
                "validFor": {"start": "2020-01-01T00:00:00Z"},
            }],
            "ctlogs": [],
            "timestampAuthorities": [],
        },
    }
    (folder / "trust.json").write_text(json.dumps(trust, indent=2) + "\n", encoding="utf-8")
    return folder / "trust.json"


def sign(folder, out, subjects, signer=None, commit=COMMIT):
    folder = pathlib.Path(folder)
    identity = signer or f"{WORKFLOW}@refs/heads/main"
    ref = identity.split("@", 1)[1]
    statement = json.dumps({
        "_type": "https://in-toto.io/Statement/v1",
        "subject": [{"name": name, "digest": {"sha256": hex_digest}} for name, hex_digest in subjects],
        "predicateType": "https://slsa.dev/provenance/v1",
        "predicate": {},
    }, separators=(",", ":")).encode()
    pae = b"DSSEv1 %d %s %d %s" % (len(PAYLOAD_TYPE), PAYLOAD_TYPE.encode(), len(statement), statement)
    with tempfile.TemporaryDirectory() as work:
        work = pathlib.Path(work)
        openssl("ecparam", "-name", "prime256v1", "-genkey", "-noout", "-out", str(work / "leaf.key"))
        openssl("req", "-new", "-key", str(work / "leaf.key"), "-subj", "/", "-out", str(work / "leaf.csr"))
        (work / "ext.cnf").write_text(
            f"subjectAltName=critical,URI:{identity}\n"
            f"{EXTENSIONS['issuer']}=ASN1:UTF8String:{SUITE['issuer']}\n"
            f"{EXTENSIONS['sourceRepositoryRef']}=ASN1:UTF8String:{ref}\n"
            f"{EXTENSIONS['sourceRepositoryDigest']}=ASN1:UTF8String:{commit}\n"
            "extendedKeyUsage=codeSigning\nkeyUsage=critical,digitalSignature\n", encoding="utf-8")
        openssl("x509", "-req", "-in", str(work / "leaf.csr"), "-CA", str(folder / "root.pem"), "-CAkey", str(folder / "root.key"), "-CAcreateserial",
                "-days", "1", "-extfile", str(work / "ext.cnf"), "-out", str(work / "leaf.pem"))
        (work / "pae").write_bytes(pae)
        signature = openssl("dgst", "-sha256", "-sign", str(work / "leaf.key"), str(work / "pae"))
        leaf = der_b64(work / "leaf.pem")
        leaf_pem = (work / "leaf.pem").read_bytes()
    sig = base64.b64encode(signature).decode()
    body = base64.b64encode(json.dumps({
        "apiVersion": "0.0.1", "kind": "dsse",
        "spec": {"payloadHash": {"algorithm": "sha256", "value": hashlib.sha256(statement).hexdigest()},
                 "signatures": [{"signature": sig, "verifier": base64.b64encode(leaf_pem).decode()}]},
    }, separators=(",", ":")).encode()).decode()
    log_der = openssl("ec", "-in", str(folder / "log.key"), "-pubout", "-outform", "der")
    log_id = hashlib.sha256(log_der).digest()
    integrated = int(time.time())
    signed = f'{{"body":"{body}","integratedTime":{integrated},"logID":"{log_id.hex()}","logIndex":{LOG_INDEX}}}'.encode()
    with tempfile.NamedTemporaryFile() as data:
        data.write(signed)
        data.flush()
        entry_signature = openssl("dgst", "-sha256", "-sign", str(folder / "log.key"), data.name)
    bundle = {
        "mediaType": "application/vnd.dev.sigstore.bundle.v0.3+json",
        "verificationMaterial": {
            "certificate": {"rawBytes": leaf},
            "tlogEntries": [{
                "logIndex": str(LOG_INDEX),
                "logId": {"keyId": base64.b64encode(log_id).decode()},
                "kindVersion": {"kind": "dsse", "version": "0.0.1"},
                "integratedTime": str(integrated),
                "inclusionPromise": {"signedEntryTimestamp": base64.b64encode(entry_signature).decode()},
                "canonicalizedBody": body,
            }],
        },
        "dsseEnvelope": {"payload": base64.b64encode(statement).decode(), "payloadType": PAYLOAD_TYPE, "signatures": [{"sig": sig}]},
    }
    pathlib.Path(out).write_text(json.dumps(bundle), encoding="utf-8")


def main():
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    sub = parser.add_subparsers(dest="command", required=True)
    t = sub.add_parser("trust")
    t.add_argument("folder")
    s = sub.add_parser("sign")
    s.add_argument("folder")
    s.add_argument("out")
    s.add_argument("--signer")
    s.add_argument("--commit", default=COMMIT)
    s.add_argument("--file", action="append", default=[])
    s.add_argument("--image", action="append", default=[])
    args = parser.parse_args()
    if args.command == "trust":
        print(make_trust(args.folder))
        return
    subjects = [(pathlib.Path(f).name, hashlib.sha256(pathlib.Path(f).read_bytes()).hexdigest()) for f in args.file]
    subjects += [(i.split("@", 1)[0], i.split("@sha256:", 1)[1]) for i in args.image]
    sign(args.folder, args.out, subjects, args.signer, args.commit)


if __name__ == "__main__":
    main()
