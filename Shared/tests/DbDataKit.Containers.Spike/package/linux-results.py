#!/usr/bin/env python3
"""Judges what linux-check.sh collected and writes a record per check, in the shape of the spike's records (<id>.linux.json), which spike.ps1
collect joins with the others:

  S19  the keytab from the password, kinit -k, and an AES ticket
  S20  each sign-in named (SQL Server, PostgreSQL, LDAP tokenGroups) and the service account's own HTTP Negotiate sign-in to the endpoint
  S21  a person's ticket accepted by the Negotiate endpoint in the container, with their groups from LDAP
  S23  the three together, under Docker on Linux
  S11  the container's profile under Docker, recorded

  python3 linux-results.py <folder>      prints one line per check and exits 1 when one did not pass

Standard library only.
"""
import datetime
import json
import os
import platform
import sys

TITLES = {
    "S11": "A container's capabilities, seccomp, AppArmor, no_new_privs, root, and setuid files",
    "S19": "A keytab made from the service account's password in a container, kinit -k, and the ticket's encryption type",
    "S20": "With that ticket from .NET in the container: SQL Server, PostgreSQL, HTTP Negotiate, LDAP tokenGroups",
    "S21": "A Negotiate endpoint in a container accepting a person's ticket for HTTP/<name>, with groups from LDAP",
    "S23": "S19 to S21 under Docker on Linux",
}
RANK = {"error": 5, "fail": 4, "pass": 3, "measured": 2, "skipped": 1}


def load(folder, name):
    path = os.path.join(folder, name)
    if not os.path.exists(path):
        return None
    text = open(path, encoding="utf-8", errors="replace").read()
    start = text.find("{")
    try:
        return json.loads(text[start:]) if start >= 0 else None
    except json.JSONDecodeError:
        return None


def record(check, status, measurements, reasons=()):
    return {"id": check, "source": "linux", "title": TITLES[check], "status": status, "reasons": list(reasons),
            "measurements": {k: str(v) for k, v in measurements.items()}, "details": [],
            "at": datetime.datetime.now(datetime.timezone.utc).isoformat(), "machine": platform.node()}


def judge(folder):
    records = []
    profile = {}
    for name, label in (("S11.docker-defaults.json", "Docker's defaults"), ("S11.docker-service-options.json", "every capability dropped")):
        data = load(folder, name) or {}
        for key in ("uid", "capEff", "noNewPrivs", "seccomp", "apparmor", "rootWritable"):
            profile[f"{label}: {key}"] = data.get(key, "(not read)")
    records.append(record("S11", "measured", profile))

    check = load(folder, "S23.kerberos-check.json")
    if check is None:
        records.append(record("S19", "skipped", {}, ["no domain was given (--no-domain)"]))
        return records
    steps = check.get("steps", {})
    s19 = {"ticket encryption": check.get("ticketEncryption", ""), "keytab": steps.get("keytab", ""),
           "kvno of the SPN": steps.get("kvno of the SPN", steps.get("kvno", "")), "kinit -k": steps.get("kinit -k from the keytab", "")}
    reasons = [] if check.get("ok") else ["kinit -k from the keytab did not give an AES ticket"]
    records.append(record("S19", "pass" if check.get("ok") else "fail", s19, reasons))

    s20, reasons, ran = {}, [], 0
    for name, value in (check.get("signIns") or {}).items():
        if value.get("skipped"):
            s20[name] = "skipped: " + value["skipped"]
            continue
        ran += 1
        s20[name] = json.dumps(value) if value.get("ok") else "failed: " + str(value.get("error", "")).split(" | ")[0]
        if not value.get("ok"):
            reasons.append(f"{name} did not sign in with the ticket")
        if name == "ldap" and value.get("ok") and not value.get("groupCount"):
            reasons.append("LDAP read no tokenGroups")
    http = load(folder, "S23.http-service-account.json")
    if http is not None:
        ran += 1
        s20["HTTP Negotiate as the service account"] = f"status {http.get('status')}" if http.get("ok") else "failed: " + str(http.get("error", "")).split(" | ")[0]
        if not http.get("ok"):
            reasons.append("the service account's HTTP Negotiate sign-in failed")
    records.append(record("S20", "skipped" if ran == 0 else ("fail" if reasons else "pass"), s20, reasons or (["no server named"] if ran == 0 else [])))

    person = load(folder, "S23.as-user.json")
    if person is None:
        records.append(record("S21", "skipped", {}, ["no person signed in from Linux (--user); the endpoint was opened from Windows, if at all"]))
    else:
        body = {}
        try:
            body = json.loads((person.get("http") or {}).get("body") or "{}")
        except json.JSONDecodeError:
            pass
        s21 = {"person": person.get("user", ""), "the endpoint saw": f"{body.get('user')} by {body.get('authenticationType')}",
               "groups from LDAP": ", ".join(body.get("roles") or [])}
        reasons = []
        if not person.get("ok"):
            reasons.append("the person's ticket was not accepted: " + str(person.get("kinit", "")) + str((person.get("http") or {}).get("error", "")).split(" | ")[0])
        elif not body.get("roles"):
            reasons.append("the endpoint read none of the person's groups from LDAP")
        records.append(record("S21", "fail" if reasons else "pass", s21, reasons))

    parts = [r for r in records if r["id"] in ("S19", "S20", "S21")]
    worst = max((r["status"] for r in parts), key=lambda s: RANK[s])
    records.append(record("S23", worst, {r["id"]: r["status"] for r in parts}, [f"{r['id']}: {'; '.join(r['reasons'])}" for r in parts if r["reasons"]]))
    return records


def main(argv):
    folder = argv[1]
    failed = False
    for r in judge(folder):
        with open(os.path.join(folder, f"{r['id']}.linux.json"), "w", encoding="utf-8") as f:
            json.dump(r, f, indent=2)
        print(f"{r['id']} {r['status']} {'; '.join(r['reasons'])}")
        failed = failed or r["status"] in ("fail", "error")
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
