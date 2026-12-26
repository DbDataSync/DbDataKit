#!/usr/bin/env python3
"""Sign-in through the identity home on the host's containers: run after DbDataGateway/templates/apps/start-apps-host.sh, as root.

The host service started the console and a Gateway (the identity home and the apps host under /-/ on its public listener, 7820, the sample app `notes`) and joined the Gateway to the
console. This script checks, with a software passkey in place of a browser's:
  1. the console set its identity home up at the Gateway by itself: its sign-in screen offers the home;
  2. a break-glass administrator, invited with `dbdatakit-console user invite` in the console's container, makes a passkey at the console;
  3. that administrator invites a person at the home on the Users screen's calls (through the console's relay) and gives them a role on the app `notes`;
  4. the person makes a passkey at the home's invitation page, signs in to the console through the home, and opens the app `notes` through the home;
  5. with the host service and the Gateway stopped, the break-glass administrator signs in to the console with their passkey, and the person is refused.

    sudo python3 -I DbDataHost/tests/check_identity.py [--folders /tmp/apps-host]

Standard library only: the passkey is an ECDSA P-256 key computed here, its attestation the format "none".
"""

import argparse
import base64
import hashlib
import json
import os
import re
import secrets
import signal
import ssl
import subprocess
import sys
import time
import urllib.error
import urllib.parse
import urllib.request

CONSOLE = "https://localhost:7800"
GATEWAY = "https://localhost:7820"

# ---- the passkey: ECDSA over P-256 ----

P = 0xFFFFFFFF00000001000000000000000000000000FFFFFFFFFFFFFFFFFFFFFFFF
N = 0xFFFFFFFF00000000FFFFFFFFFFFFFFFFBCE6FAADA7179E84F3B9CAC2FC632551
A = P - 3
G = (0x6B17D1F2E12C4247F8BCE6E563A440F277037D812DEB33A0F4A13945D898C296, 0x4FE342E2FE1A7F9B8EE7EB4A7C0F9E162BCE33576B315ECECBB6406837BF51F5)


def add(p1, p2):
    if p1 is None:
        return p2
    if p2 is None:
        return p1
    if p1[0] == p2[0] and (p1[1] + p2[1]) % P == 0:
        return None
    if p1 == p2:
        slope = (3 * p1[0] * p1[0] + A) * pow(2 * p1[1], -1, P) % P
    else:
        slope = (p2[1] - p1[1]) * pow(p2[0] - p1[0], -1, P) % P
    x = (slope * slope - p1[0] - p2[0]) % P
    return x, (slope * (p1[0] - x) - p1[1]) % P


def times(k, point):
    result = None
    while k:
        if k & 1:
            result = add(result, point)
        point = add(point, point)
        k >>= 1
    return result


def der_integer(value):
    raw = value.to_bytes(32, "big").lstrip(b"\x00") or b"\x00"
    if raw[0] & 0x80:
        raw = b"\x00" + raw
    return b"\x02" + bytes([len(raw)]) + raw


def b64url(data):
    return base64.urlsafe_b64encode(data).rstrip(b"=").decode()


def unb64url(text):
    return base64.urlsafe_b64decode(text + "=" * (-len(text) % 4))


class Passkey:
    """One credential: its id, its private key, and the public key in COSE form."""

    def __init__(self):
        self.id = secrets.token_bytes(16)
        self.key = secrets.randbelow(N - 1) + 1
        x, y = times(self.key, G)
        self.cose = bytes([0xA5, 0x01, 0x02, 0x03, 0x26, 0x20, 0x01, 0x21, 0x58, 0x20]) + x.to_bytes(32, "big") + bytes([0x22, 0x58, 0x20]) + y.to_bytes(32, "big")

    def sign(self, data):
        z = int.from_bytes(hashlib.sha256(data).digest(), "big")
        while True:
            k = secrets.randbelow(N - 1) + 1
            r = times(k, G)[0] % N
            s = pow(k, -1, N) * (z + r * self.key) % N
            if r and s:
                body = der_integer(r) + der_integer(s)
                return b"\x30" + bytes([len(body)]) + body

    def create(self, options, origin):
        """The browser's answer to navigator.credentials.create: attestation 'none'."""
        rp = options["rp"].get("id") or urllib.parse.urlsplit(origin).hostname
        client = json.dumps({"type": "webauthn.create", "challenge": options["challenge"], "origin": origin, "crossOrigin": False}).encode()
        auth = hashlib.sha256(rp.encode()).digest() + bytes([0x45]) + bytes(4) + bytes(16) + len(self.id).to_bytes(2, "big") + self.id + self.cose
        # CBOR {"fmt": "none", "attStmt": {}, "authData": auth}
        attestation = (bytes([0xA3, 0x63]) + b"fmt" + bytes([0x64]) + b"none" + bytes([0x67]) + b"attStmt" + bytes([0xA0]) + bytes([0x68]) + b"authData"
                       + (bytes([0x58, len(auth)]) if len(auth) < 256 else bytes([0x59]) + len(auth).to_bytes(2, "big")) + auth)
        return {"id": b64url(self.id), "rawId": b64url(self.id), "type": "public-key", "extensions": {},
                "response": {"attestationObject": b64url(attestation), "clientDataJson": b64url(client)}}

    def get(self, options, origin):
        """The browser's answer to navigator.credentials.get."""
        rp = options.get("rpId") or urllib.parse.urlsplit(origin).hostname
        client = json.dumps({"type": "webauthn.get", "challenge": options["challenge"], "origin": origin, "crossOrigin": False}).encode()
        auth = hashlib.sha256(rp.encode()).digest() + bytes([0x05]) + bytes(4)
        return {"id": b64url(self.id), "rawId": b64url(self.id), "type": "public-key", "clientExtensionResults": {},
                "response": {"authenticatorData": b64url(auth), "clientDataJSON": b64url(client), "signature": b64url(self.sign(auth + hashlib.sha256(client).digest()))}}


# ---- a browser: cookies kept per origin, redirects followed by hand ----

class NoRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, *args, **kwargs):
        return None


class Browser:
    def __init__(self, name):
        self.name = name
        self.cookies = {}
        context = ssl.create_default_context()
        context.check_hostname = False
        context.verify_mode = ssl.CERT_NONE   # the suite's certificates are self-signed on this machine
        self.opener = urllib.request.build_opener(urllib.request.HTTPSHandler(context=context), NoRedirect())

    def send(self, method, url, body=None, headers=None):
        origin = urllib.parse.urlsplit(url).netloc
        request = urllib.request.Request(url, method=method, data=None if body is None else (body if isinstance(body, bytes) else json.dumps(body).encode()))
        if body is not None:
            request.add_header("Content-Type", "application/json")
        for name, value in (headers or {}).items():
            request.add_header(name, value)
        jar = self.cookies.setdefault(origin, {})
        if jar:
            request.add_header("Cookie", "; ".join(f"{k}={v}" for k, v in jar.items()))
        try:
            response = self.opener.open(request, timeout=60)
        except urllib.error.HTTPError as e:
            response = e
        for header in response.headers.get_all("Set-Cookie") or []:
            name, _, rest = header.partition("=")
            value = rest.split(";")[0]
            if value == "" or "expires=Thu, 01 Jan 1970" in rest:
                jar.pop(name, None)
            else:
                jar[name] = value
        text = response.read().decode("utf-8", "replace")
        return response.status, response.headers.get("Location"), text

    def json(self, method, url, body=None, expect=200):
        status, _, text = self.send(method, url, body)
        if status != expect:
            fail(f"{self.name}: {method} {url} answered {status}, not {expect}: {text[:400]}")
        return json.loads(text) if text else None

    def follow(self, url, limit=10):
        """GET with redirects followed; the last status, address and body."""
        for _ in range(limit):
            status, location, text = self.send("GET", url)
            if status not in (301, 302, 303, 307, 308):
                return status, url, text
            url = urllib.parse.urljoin(url, location)
        fail(f"{self.name}: too many redirects, the last to {url}")


def fail(message):
    print(f"FAIL: {message}", file=sys.stderr)
    sys.exit(1)


def say(message):
    print(message, flush=True)


def enrol(browser, passkey, page_url, name):
    """Redeems an invitation at its page (the console's or the home's), as the page's script does."""
    split = urllib.parse.urlsplit(page_url)
    origin = f"{split.scheme}://{split.netloc}"
    code = urllib.parse.unquote(split.fragment)
    _, _, page = browser.send("GET", page_url.split("#")[0])
    # the home's page names where its API is (/-/identity/api/v1 on the Gateway's public listener); the console's is at /api
    api = (re.search(r'const API = "([^"]*)"', page) or [None, "/api"])[1]
    options = browser.json("POST", f"{origin}{api}/invites/begin-registration", {"code": code, "displayName": name, "email": None})
    options = options.get("publicKey", options)
    query = urllib.parse.urlencode({"code": code, "displayName": name, "email": ""})
    return browser.json("POST", f"{origin}{api}/invites/complete-registration?{query}", passkey.create(options, origin))


def passkey_sign_in(browser, passkey, origin):
    options = browser.json("POST", f"{origin}/api/auth/passkey/begin")
    options = options.get("publicKey", options)
    status, _, text = browser.send("POST", f"{origin}/api/auth/passkey/complete", passkey.get(options, origin))
    return status, text


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--folders", default="/tmp/apps-host")
    folders = parser.parse_args().folders
    stamp = str(int(time.time()))

    # 1. the console set its home up at the Gateway that joined it
    anyone = Browser("a visitor")
    text = ""
    for _ in range(60):
        try:
            status, _, text = anyone.send("GET", f"{CONSOLE}/api/auth/status")
        except urllib.error.URLError as error:
            status, text = 0, str(error.reason)
        if status == 200 and "identity-home" in json.loads(text).get("methods", []):
            break
        time.sleep(3)
    else:
        fail(f"the console's sign-in never offered the identity home: {text[:300]}")
    say("The console offers sign-in through the identity home of the Gateway it joined.")

    # 2. a break-glass administrator, invited on the console's machine
    made = subprocess.run(["docker", "exec", "dbdatakit-console", "dbdatakit-console", "user", "invite", "--email", f"break-glass-{stamp}@example.invalid", "--url", CONSOLE],
                          capture_output=True, text=True, check=True).stdout
    link = re.search(r"(https://\S+/invite#\S+)", made).group(1)
    admin, admin_key = Browser("the break-glass administrator"), Passkey()
    enrol(admin, admin_key, link, "Break Glass")
    refused = subprocess.run(["docker", "exec", "dbdatakit-console", "dbdatakit-console", "user", "invite", "--email", f"viewer-{stamp}@example.invalid", "--role", "viewer"],
                             capture_output=True, text=True)
    if refused.returncode == 0:
        fail("the console made an invitation for a viewer of its own accounts")
    say("A break-glass administrator made a passkey at the console; an invitation for a viewer of the console's own accounts is refused.")

    # 3. the administrator invites a person at the home, through the relay, and gives them a role on the app notes
    home = admin.json("GET", f"{CONSOLE}/api/identity/home")
    relay = f"{CONSOLE}/relay/{urllib.parse.quote(home['server'])}/api/v1/identity"
    email = f"ada-{stamp}@example.invalid"
    invited = admin.json("POST", f"{relay}/people", {"email": email, "role": "viewer", "app": home["app"], "server": home["server"]})

    # 4. she makes a passkey at the home, then signs in to the console and to the app through it
    ada, ada_key = Browser("the person"), Passkey()
    enrol(ada, ada_key, invited["url"], "Ada Home")
    person = next(p for p in admin.json("GET", f"{relay}/people")["people"] if p["email"] == email)
    admin.json("POST", f"{relay}/assignments", {"user": person["id"], "app": "notes", "roles": ["viewer"]})
    status, where, _ = ada.follow(f"{CONSOLE}/api/identity/sign-in")
    if status != 200 or urllib.parse.urlsplit(where).netloc != "localhost:7800":
        fail(f"the sign-in through the home ended at {where} with {status}")
    signed = ada.json("GET", f"{CONSOLE}/api/auth/status")
    if not signed.get("authenticated") or signed.get("displayName") != "Ada Home":
        fail(f"the person is not signed in to the console: {signed}")
    accounts = admin.json("GET", f"{CONSOLE}/api/users")
    if any(u["displayName"] == "Ada Home" for u in accounts):
        fail("the person is an account of the console")
    say("The person invited at the console made a passkey at the home and signed in to the console through it, and is no account of the console.")
    status, where, text = ada.follow(f"{GATEWAY}/-/apps/notes/")
    if status != 200 or urllib.parse.urlsplit(where).netloc != "localhost:7820":
        fail(f"the app notes answered {status} at {where}: {text[:300]}")
    say("The person opened the Gateway's app notes through the home.")

    # 5. the Gateway stopped: the break-glass administrator signs in, the person cannot
    pid_file = os.path.join(folders, "host.pid")
    if os.path.exists(pid_file):
        try:
            os.kill(int(open(pid_file).read().strip()), signal.SIGTERM)
        except ProcessLookupError:
            pass
        time.sleep(5)
    subprocess.run(["docker", "stop", "dbdatakit-gateway"], check=True, capture_output=True)
    again, ada_again = Browser("the break-glass administrator, again"), Browser("the person, again")
    status, text = passkey_sign_in(again, admin_key, CONSOLE)
    if status != 200 or not again.json("GET", f"{CONSOLE}/api/auth/status").get("authenticated"):
        fail(f"the break-glass administrator could not sign in with the Gateway stopped: {status} {text[:300]}")
    status, text = passkey_sign_in(ada_again, ada_key, CONSOLE)
    if status == 200:
        fail("the person's passkey of the home signed in at the console")
    try:
        status, where, _ = ada_again.follow(f"{CONSOLE}/api/identity/sign-in")
        ended = f"{status} at {where}"
    except urllib.error.URLError as error:
        # the console sends her on to the home, which no longer answers
        ended = str(error.reason)
    if ada_again.json("GET", f"{CONSOLE}/api/auth/status").get("authenticated"):
        fail(f"the person signed in to the console with the home stopped ({ended})")
    say("With the Gateway stopped, the break-glass administrator signed in to the console with their passkey, and the person was refused.")


if __name__ == "__main__":
    main()
