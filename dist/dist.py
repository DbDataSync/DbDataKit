#!/usr/bin/env python3
"""Binds the standard distribution files to one product and one release.

Every product is distributed the same way (dist/README.md): per-platform zip files and a SHA256SUMS on its GitHub release, plus three entry
points that all work from the same facts: a Scoop manifest, a PowerShell installer and a bash installer. The facts that differ between
products live in <Product>/dist.json; this script turns the generic templates in this directory into that product's files.

    dist.py bind --meta DbDataBuild/dist.json --version 2026.10.19.1200 --sums SHA256SUMS --out out/

writes out/<product>.json (Scoop), out/install.ps1 and out/install.sh (each only if the product has a platform it applies to; a product
that registers a Windows service installs with Scoop alone, so it has no install.ps1). With no --version/--sums (the installers only), the Scoop
manifest is skipped: a manifest pins one release.

The suite's four services (the console, the Gateway, the Runner and the Workspace) run in containers under the host service: their dist.json
names no service and no Windows platform, and one that does is refused (docs/host-service.md).
"""
import argparse
import base64
import importlib.util
import hashlib
import json
import pathlib
import re
import sys

HERE = pathlib.Path(__file__).resolve().parent
DEFAULT_REPO = "DbDataSync/DbDataKit"
BEGIN = ">>> bound by dist/dist.py"
END = "<<< end bound"


def zip_name(product, version, rid):
    return f"{product}-v{version}-{rid}.zip"


def _suite_services():
    """dist/suite_services.py, loaded by its path: `python3 -I` puts no script folder on the import path."""
    spec = importlib.util.spec_from_file_location("suite_services", HERE / "suite_services.py")
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


suite_services = _suite_services()


def service_of(meta, path, services=None):
    """The meta's `service` with its Windows `name`. A service of the suite runs in a container under the host service, so its dist.json names no
    service and no Windows platform; the ODBC proxy's programs take their name from the suite's table (SuiteServices.cs), and a dist.json that spells
    another one is refused; any other product names its own service."""
    services = suite_services.by_release() if services is None else services
    suite = services.get(meta["product"])
    if suite and suite["hosted"]:
        for key in ("service", "announces", "msi"):
            if key in meta:
                raise SystemExit(f"{path}: '{key}' is not a setting of {meta['product']}: the suite's services run in containers under the host service "
                                 "(docs/host-service.md), with no Windows service, systemd unit, MSI or announcement of their own")
        windows = [rid for rid in meta["platforms"] if rid.startswith("win-")]
        if windows:
            raise SystemExit(f"{path}: {meta['product']} has no Windows platform ({', '.join(windows)}): on Windows the host service runs the suite in the VM keeper's VM (docs/host-service.md)")
        return
    service = meta.get("service")
    if not service:
        return
    if suite:
        if service.get("name") not in (None, suite["windowsName"]):
            raise SystemExit(f"{path}: service.name '{service['name']}' is not the suite's name for {meta['product']}, '{suite['windowsName']}' "
                             f"({suite_services.TABLE.as_posix()}); remove service.name, the name is read from there")
        service["name"] = suite["windowsName"]
    elif not service.get("name"):
        raise SystemExit(f"{path}: service.name is required ({meta['product']} is not a service of the suite, {suite_services.TABLE.as_posix()})")


def load_meta(path, services=None):
    meta = json.loads(pathlib.Path(path).read_text(encoding="utf-8"))
    for key in ("product", "displayName", "description", "homepage", "license", "platforms"):
        if not meta.get(key):
            raise SystemExit(f"{path}: '{key}' is required")
    if not re.fullmatch(r"[a-z][a-z0-9]*(?:-[a-z0-9]+)*", meta["product"]):
        raise SystemExit(f"{path}: 'product' must be a lowercase name, words joined by '-' (it is the tag prefix, the zips' prefix and the install folder)")
    for rid, p in meta["platforms"].items():
        if not p.get("exe"):
            raise SystemExit(f"{path}: platform {rid} needs an 'exe'")
    notes = meta.get("notes")
    if isinstance(notes, dict) and (set(notes) - set(NOTES_KEYS) or not all(isinstance(v, str) for v in notes.values())):
        raise SystemExit(f"{path}: 'notes' is a text, or an object with the texts {' and '.join(repr(k) for k in NOTES_KEYS)} (the text each platform's install prints)")
    service_of(meta, path, services)
    return meta


NOTES_KEYS = ("linux", "windows")


def notes_for(meta, platform):
    """The notes an install of one platform ('linux' or 'windows') prints: the `notes` text, or that platform's text of a `notes` object."""
    notes = meta.get("notes", "")
    return notes.get(platform, "") if isinstance(notes, dict) else notes


def parse_sums(text):
    sums = {}
    for line in text.splitlines():
        parts = line.split()
        if len(parts) >= 2:
            sums[parts[-1].lstrip("*")] = parts[0].lower()
    return sums


def _check_global_env(entries):
    for e in entries:
        name, folder = e.get("name"), e.get("programData")
        if not (isinstance(name, str) and re.fullmatch(r"[A-Za-z_][A-Za-z0-9_]*", name)):
            raise SystemExit(f"globalEnv: '{name}' is not an environment variable name")
        if not (isinstance(folder, str) and folder and not folder.startswith(("\\", "/")) and ":" not in folder):
            raise SystemExit(f"globalEnv: '{folder}' must be a folder under %ProgramData%, written without a drive or a leading slash")


def _program_data_text(entry):
    return "%ProgramData%\\" + entry["programData"]


def _program_data_ps(entry):
    return f"(Join-Path $env:ProgramData {_ps(entry['programData'])})"


# Machine variables every product's manifest sets to the same value and no uninstall removes: another product still installed reads it (plan 33 SC31).
SHARED_GLOBAL_ENV = ("DBDATAKIT_DATA",)


def _distinct_env(entries):
    """One entry per variable name, in first-seen order; the same name with two different folders is an error naming it (the manifests of the members must agree)."""
    seen = {}
    for e in entries:
        if e["name"] in seen and seen[e["name"]]["programData"] != e["programData"]:
            raise SystemExit(f"globalEnv: '{e['name']}' is set to both '{seen[e['name']]['programData']}' and '{e['programData']}'")
        seen.setdefault(e["name"], e)
    return list(seen.values())


def _global_env_set(entries):
    """Scoop runs these lines after a global install only: `$global` is Scoop's own flag for `scoop install -g`, which is also elevated, so
    the machine-level variable can be written. A per-user install leaves the program's own defaults alone."""
    _check_global_env(entries)
    lines = ["if ($global) {"]
    for e in _distinct_env(entries):
        lines.append(f"  [Environment]::SetEnvironmentVariable({_ps(e['name'])}, {_program_data_ps(e)}, 'Machine')")
    lines.append("}")
    return lines


def _global_env_unset(entries):
    """Removes only a value this manifest set, so one an administrator pointed elsewhere survives an uninstall or an update. The shared variables
    (`SHARED_GLOBAL_ENV`) are never removed: every product's manifest sets the same one, and uninstalling one product must not take it from another.
    Returns no lines when nothing is left to remove (the manifest then has no `pre_uninstall`)."""
    lines = ["if ($global) {"]
    for e in _distinct_env(entries):
        if e["name"] in SHARED_GLOBAL_ENV:
            continue
        name = _ps(e["name"])
        lines.append(
            f"  if ([Environment]::GetEnvironmentVariable({name}, 'Machine') -eq {_program_data_ps(e)}) "
            f"{{ [Environment]::SetEnvironmentVariable({name}, $null, 'Machine') }}"
        )
    lines.append("}")
    return lines if len(lines) > 2 else []


def _global_env_notes(entries):
    listed = ", ".join(f"{e['name']}={_program_data_text(e)}" for e in _distinct_env(entries))
    kept = [e["name"] for e in _distinct_env(entries) if e["name"] in SHARED_GLOBAL_ENV]
    text = f"A global install (scoop install -g) also sets, for the machine: {listed}."
    if kept:
        text += f" {', '.join(kept)} is left in place when a product is uninstalled, because the other DbDataKit products read it too; remove it by hand when the last one is gone."
    return text


# The Windows platforms of a dist.json and the Scoop architectures each one installs on. A program built for 32-bit Windows (the ODBC proxy's x32
# program) runs on 64-bit Windows too, so its zip is the manifest's 64bit and 32bit architecture both: Scoop refuses a manifest that has no entry for
# the machine's architecture.
SCOOP_ARCHITECTURES = {"win-x64": ("64bit",), "win-x86": ("64bit", "32bit")}


def _windows_platform(meta):
    """The platform the Scoop manifest installs: win-x64 when the product has it, else win-x86; None when it has neither."""
    return next((rid for rid in SCOOP_ARCHITECTURES if rid in meta["platforms"]), None)


def _release_url(meta, version, name, repo, base_url):
    return f"{base_url.rstrip('/')}/{meta['product']}/v{version}/{name}" if base_url else f"https://github.com/{repo}/releases/download/{meta['product']}/v{version}/{name}"


def _sha256(path):
    return hashlib.sha256(pathlib.Path(path).read_bytes()).hexdigest()


def _with_files(meta, version, sums, beside):
    """What a product's Scoop package carries beside its program (`scoopWith` in its dist.json), as (url file name, saved as, hash) in order: the zips of
    other platforms, saved under the extension `.zip_` so that Scoop copies them whole (its post_install gives them their name back), and the release's
    files. A file the sums list takes its hash from them; one they do not list (the sums' own and the attestation's) takes it from the file beside
    the sums. An optional file that is not beside the sums is left out."""
    with_ = meta.get("scoopWith") or {}
    found = []
    for rid in with_.get("zips", []):
        name = zip_name(meta["product"], version, rid)
        if name not in sums:
            raise SystemExit(f"SHA256SUMS does not list {name}")
        found.append((name, name + "_", sums[name]))
    for optional, names in ((False, with_.get("files", [])), (True, with_.get("optionalFiles", []))):
        for name in names:
            on_disk = pathlib.Path(beside) / name if beside else None
            if on_disk is None or not on_disk.is_file():
                if optional:
                    continue
                raise SystemExit(f"{name} is not beside SHA256SUMS: the Scoop package of {meta['product']} carries it")
            actual = _sha256(on_disk)
            if name in sums and sums[name] != actual:
                raise SystemExit(f"{name} has the SHA-256 {actual}, and SHA256SUMS lists {sums[name]}")
            found.append((name, name, actual))
    return found


# The extensions of the files a Scoop package saves under a trailing `_` so that Scoop copies them instead of unpacking them; its post_install
# (service-scripts.ps1, keep_post_install) gives them their name back
KEPT_WHOLE = (".zip", ".bz2")


def _read_pin(path):
    """A pin file's `name=value` lines, as install-gvisor.sh reads them: comments and blank lines skipped."""
    values = {}
    for line in pathlib.Path(path).read_text(encoding="utf-8").splitlines():
        if line and not line.startswith("#") and "=" in line:
            name, value = line.split("=", 1)
            values[name] = value
    return values


def _pinned_files(meta, pinned_base=None):
    """The outside downloads a product's Scoop package carries beside its program (`scoopWith.pinned` in its dist.json), as (url, saved as, hash):
    each from the address its pin names, checked by Scoop against the pin's sha512, so the package never holds a copy of its own. A pin is a
    repository file of `name=value` lines (`<arch>.url`, `<arch>.sha512`); `pinned_base` serves each from <pinned_base>/<its file name> instead
    (the Windows install test serves it from that machine). Design: docs/vm-keeper.md#gvisor"""
    found = []
    for entry in (meta.get("scoopWith") or {}).get("pinned", []):
        pin = HERE.parent / entry["pin"]
        values = _read_pin(pin)
        arch = entry["arch"]
        url, sha = values.get(f"{arch}.url"), values.get(f"{arch}.sha512")
        if not url or not sha:
            raise SystemExit(f"{entry['pin']} has no {arch}.url and {arch}.sha512: the Scoop package of {meta['product']} downloads from them")
        if len(sha) != 128 or any(c not in "0123456789abcdefABCDEF" for c in sha):
            raise SystemExit(f"{entry['pin']} has the {arch}.sha512 {sha!r}, which is not a sha512")
        name = url.rsplit("/", 1)[-1]
        if not name.endswith(KEPT_WHOLE):
            raise SystemExit(f"{entry['pin']} names {name}; the Scoop package keeps whole only files ending in {' or '.join(KEPT_WHOLE)}")
        found.append(((pinned_base.rstrip("/") + "/" + name) if pinned_base else url, name + "_", "sha512:" + sha.lower()))
    return found


def scoop_manifest(meta, version, repo, sums, base_url=None, beside=None, pinned_base=None):
    rid = _windows_platform(meta)
    if not rid:
        return None
    name = zip_name(meta["product"], version, rid)
    if name not in sums:
        raise SystemExit(f"SHA256SUMS does not list {name}")
    carried = _with_files(meta, version, sums, beside)
    pinned = _pinned_files(meta, pinned_base)

    def pair(arch):
        url = _release_url(meta, version, name, repo, base_url)
        if not carried and not pinned:
            return {"url": url, "hash": sums[name]}
        # one url a file; Scoop unpacks an archive and copies anything else, and `#/<name>` is the name it saves a file as
        return {"url": [url] + [_release_url(meta, version, n, repo, base_url) + ("" if n == saved else f"#/{saved}") for n, saved, _ in carried]
                + [f"{u}#/{saved}" for u, saved, _ in pinned],
                "hash": [sums[name]] + [h for _, _, h in carried] + [h for _, _, h in pinned]}

    manifest = {
        "version": version,
        "description": meta["description"],
        "homepage": meta["homepage"],
        "license": meta["license"],
        "architecture": {arch: pair(arch) for arch in SCOOP_ARCHITECTURES[rid]},
        "bin": meta["platforms"][rid]["exe"],
    }
    if meta.get("preserve"):
        manifest["persist"] = meta["preserve"]
    notes = notes_for(meta, "windows")
    env = meta.get("globalEnv") or []
    if meta.get("scoopService"):
        manifest["post_install"], manifest["pre_uninstall"] = service_scripts(meta, rid, env)
        if env:
            notes = (notes + "\n" if notes else "") + _global_env_notes(env) + " Open a new terminal to see it."
    elif meta.get("scoopKeepsService"):
        manifest["post_install"], manifest["pre_uninstall"] = keep_scripts(meta, rid)
    elif env:
        manifest["post_install"] = _global_env_set(env)
        if unset := _global_env_unset(env):
            manifest["pre_uninstall"] = unset
        notes = (notes + "\n" if notes else "") + _global_env_notes(env) + " Open a new terminal to see it."
    if notes:
        manifest["notes"] = notes
    if meta.get("requiresVcRuntime"):
        manifest["suggest"] = {"Visual C++ Redistributable": ["extras/vcredist2022"]}
    return manifest


def _script_regions(file="service-scripts.ps1"):
    """A scripts file (service-scripts.ps1) cut into its regions: {name: [lines]}; the lines outside every region are the 'bound' block, which this file writes."""
    regions, current = {}, None
    for line in (HERE / file).read_text(encoding="utf-8").splitlines():
        if line.startswith("#region "):
            current = line[len("#region "):].strip()
            regions[current] = []
        elif line.startswith("#endregion"):
            current = None
        elif current:
            regions[current].append(line)
    return regions


def _code_lines(lines):
    return [line for line in lines if line.strip() and not line.lstrip().startswith("#")]


def service_scripts(meta, rid, env):
    """(post_install, pre_uninstall) of a product's own manifest that registers its service (`scoopService`, dist/service-scripts.ps1): a global, elevated
    install only; the program is copied under %ProgramData%, registered with its `service.register` command, given an inbound firewall rule for the
    domain and private networks when `firewall` is set, started and checked; an uninstall unregisters it and removes the rule, an update only stops it."""
    service = meta.get("service") or {}
    if not service.get("register") or not service.get("unregister"):
        raise SystemExit(f"{meta['product']}: scoopService needs service.register and service.unregister")
    if meta.get("windowsScope") != "machine":
        raise SystemExit(f"{meta['product']}: scoopService needs windowsScope 'machine' (a service belongs to the machine)")
    if not meta.get("joinProduct"):
        raise SystemExit(f"{meta['product']}: scoopService needs joinProduct, the name the console's setup invite takes for it")
    regions = _script_regions()
    helpers = _code_lines(regions["helpers"])
    bound = [
        f"$Product = {_ps(meta['product'])}",
        f"$Exe = {_ps(meta['platforms'][rid]['exe'])}",
        f"$Service = {_ps(service['name'])}",
        f"$Register = {_ps(service['register'].replace('{name}', service['name']))}",
        f"$Unregister = {_ps(service['unregister'].replace('{name}', service['name']))}",
        f"$JoinProduct = {_ps(meta['joinProduct'])}",
        f"$FirewallRule = {_ps(service['name'] if meta.get('firewall') else '')}",
        f"$FirewallName = {_ps(meta['displayName'])}",
        "$MachineVars = @(" + ", ".join(f"@{{ Name = {_ps(e['name'])}; Folder = {_ps(e['programData'])} }}" for e in _distinct_env(env)) + ")",
    ]
    common = bound + helpers + _code_lines(regions["common"])
    post = common + _code_lines(regions["post_install_check"]) + (_global_env_set(env) if env else []) + _code_lines(regions["post_install"])
    undo = common + _code_lines(regions["pre_uninstall"]) + (_global_env_unset(env) if env else [])
    return post, undo


def keep_scripts(meta, rid):
    """(post_install, pre_uninstall) of the manifest of a product whose own command registers its Windows service (`scoopKeepsService`, dist/service-scripts.ps1,
    the regions keep_*): a global install only; the service runs from the installed version, is started again by an update that was begun with it stopped, and is stopped
    and unregistered on an uninstall, which keeps the product's data."""
    service = meta.get("service") or {}
    if not service.get("name") or not service.get("unregister"):
        raise SystemExit(f"{meta['product']}: scoopKeepsService needs service.name and service.unregister")
    if meta.get("windowsScope") != "machine":
        raise SystemExit(f"{meta['product']}: scoopKeepsService needs windowsScope 'machine' (a service belongs to the machine)")
    regions = _script_regions()
    helpers = _code_lines(regions["helpers"])
    bound = [
        f"$Product = {_ps(meta['product'])}",
        f"$Exe = {_ps(meta['platforms'][rid]['exe'])}",
        f"$Service = {_ps(service['name'])}",
        f"$Unregister = {_ps(service['unregister'])}",
    ]
    common = bound + helpers + _code_lines(regions["keep_common"])
    return common + _code_lines(regions["keep_check"]) + _code_lines(regions["keep_post_install"]), common + _code_lines(regions["keep_pre_uninstall"])


def _replace_block(template, begin_comment, body):
    """Swaps everything between the BEGIN and END marker lines (the markers stay)."""
    lines = template.splitlines()
    start = next(i for i, line in enumerate(lines) if BEGIN in line)
    end = next(i for i, line in enumerate(lines) if END in line and i > start)
    return "\n".join(lines[: start + 1] + body.splitlines() + lines[end:]) + "\n"


def _ps(value):
    return "'" + str(value).replace("'", "''") + "'"


def bind_ps1(template, meta, repo):
    rid = _windows_platform(meta)
    body = "\n".join([
        "$Bound = @{",
        f"  Product = {_ps(meta['product'])}",
        f"  DisplayName = {_ps(meta['displayName'])}",
        f"  Repo = {_ps(repo)}",
        f"  Rid = {_ps(rid)}",
        f"  Exe = {_ps(meta['platforms'][rid]['exe'])}",
        f"  WindowsScope = {_ps(meta.get('windowsScope', 'user'))}",
        f"  Preserve = @({', '.join(_ps(p) for p in meta.get('preserve', []))})",
        f"  RequiresDotnet = {_ps(meta.get('requiresDotnet', ''))}",
        f"  RequiresVcRuntime = ${'true' if meta.get('requiresVcRuntime') else 'false'}",
        f"  ExportComponent = ${'true' if meta.get('exportComponent') else 'false'}",
        f"  Notes = {_ps(notes_for(meta, 'windows'))}",
        "}",
    ])
    return _replace_block(template, BEGIN, body)


def _sh(value):
    return "'" + str(value).replace("'", "'\\''") + "'"


RELEASE_TRUST = HERE / "release-trust.json"


def _pem(der_b64):
    lines = [der_b64[i:i + 64] for i in range(0, len(der_b64), 64)]
    return "-----BEGIN CERTIFICATE-----\n" + "\n".join(lines) + "\n-----END CERTIFICATE-----"


def release_trust_lines(path=RELEASE_TRUST):
    """The host service's release trust (dbdatakit-release-trust/1) as install.sh's bound variables: the signer's workflow, the refs it is trusted on (a ref,
    or a prefix ending in *), its issuer, the OIDs of the Fulcio extensions the check reads (issuer, commit, ref), the certificate
    authorities' roots and intermediates as PEM, the transparency logs' keys (one `<key id hex> <kind> <DER key in base64>` line each) and the
    timestamp authorities' roots and intermediates. Design: docs/host-service.md#signed-releases"""
    trust = json.loads(pathlib.Path(path).read_text(encoding="utf-8"))
    if trust.get("schema") != "dbdatakit-release-trust/1":
        raise SystemExit(f"{path}: schema is {trust.get('schema')!r}, and dist.py binds dbdatakit-release-trust/1")
    signer, root = trust["signer"], trust["sigstore"]

    def chains(key):
        roots, between = [], []
        for authority in root.get(key, []):
            certs = [c["rawBytes"] for c in authority["certChain"]["certificates"]]
            roots.append(_pem(certs[-1]))
            between.extend(_pem(c) for c in certs[:-1])
        return "\n".join(dict.fromkeys(roots)), "\n".join(dict.fromkeys(between))

    ca_roots, ca_between = chains("certificateAuthorities")
    tsa_roots, tsa_between = chains("timestampAuthorities")
    logs = []
    for log in root.get("tlogs", []):
        kind = "ed25519" if "ED25519" in log["publicKey"].get("keyDetails", "") else "ecdsa"
        key_id = base64.b64decode(log["logId"]["keyId"]).hex()
        logs.append(f"{key_id} {kind} {log['publicKey']['rawBytes']}")
    workflow = 'https://github.com/' + signer['repository'] + '/' + signer['workflow']
    refs = signer["refs"]
    if not refs:
        raise SystemExit(f"{path}: the signer names no refs")
    certificate = trust["certificate"]
    return [
        f"TRUST_WORKFLOW={_sh(workflow)}",
        f"TRUST_REFS={_sh(chr(10).join(refs))}",
        f"TRUST_SIGNER={_sh(workflow + ' on ' + ' or '.join(refs))}",
        f"TRUST_COMMIT_URL={_sh('https://github.com/' + signer['repository'] + '/commit/')}",
        f"TRUST_ISSUER={_sh(signer['issuer'])}",
        f"TRUST_OID_ISSUER={_sh(certificate['issuer'])}",
        f"TRUST_OID_COMMIT={_sh(certificate['sourceRepositoryDigest'])}",
        f"TRUST_OID_REF={_sh(certificate['sourceRepositoryRef'])}",
        f"TRUST_CA_ROOTS={_sh(ca_roots)}",
        f"TRUST_CA_INTERMEDIATES={_sh(ca_between)}",
        f"TRUST_LOGS={_sh(chr(10).join(logs))}",
        f"TRUST_TSA_ROOTS={_sh(tsa_roots)}",
        f"TRUST_TSA_INTERMEDIATES={_sh(tsa_between)}",
    ]


def bind_sh(template, meta, repo, trust=RELEASE_TRUST):
    unix = {rid: p for rid, p in meta["platforms"].items() if not rid.startswith("win-")}
    body = "\n".join([
        f"PRODUCT={_sh(meta['product'])}",
        f"DISPLAY_NAME={_sh(meta['displayName'])}",
        f"DEFAULT_REPO={_sh(repo)}",
        f"PLATFORMS={_sh(' '.join(f'{rid}={p['exe']}' for rid, p in unix.items()))}",
        f"PRESERVE={_sh(' '.join(meta.get('preserve', [])))}",
        f"REQUIRES_DOTNET={_sh(meta.get('requiresDotnet') or next((p['requiresDotnet'] for p in unix.values() if p.get('requiresDotnet')), ''))}",
        f"NOTES={_sh(notes_for(meta, 'linux'))}",
        f"EXPORT_COMPONENT={'1' if meta.get('exportComponent') else '0'}",
        f"HOST_SERVICE={'1' if meta.get('hostService') else '0'}",
        # the host service's release is attested: install.sh checks the zip and images.json against this trust before it copies anything
        *(release_trust_lines(trust) if meta.get("hostService") else []),
    ])
    return _replace_block(template, BEGIN, body)


def bind(args):
    if not args.meta:
        raise SystemExit("--meta is required")
    meta = load_meta(args.meta)
    out = pathlib.Path(args.out)
    out.mkdir(parents=True, exist_ok=True)
    written = []

    if args.version:
        if not args.sums:
            raise SystemExit("--sums is required with --version")
        sums = parse_sums(pathlib.Path(args.sums[0]).read_text(encoding="utf-8"))
        manifest = scoop_manifest(meta, args.version, args.repo, sums, args.base_url, pathlib.Path(args.sums[0]).parent, args.pinned_base)
        if manifest:
            target = out / f"{meta['product']}.json"
            target.write_text(json.dumps(manifest, indent=4) + "\n", encoding="utf-8", newline="\n")
            written.append(target.name)

    # a product that registers a Windows service (the ODBC proxy) installs with Scoop alone, whose scripts register it (service-scripts.ps1)
    if _windows_platform(meta) and not meta.get("service"):
        text = bind_ps1((HERE / "install.ps1").read_text(encoding="utf-8"), meta, args.repo)
        (out / "install.ps1").write_text(text, encoding="utf-8", newline="\n")
        written.append("install.ps1")
    if any(not rid.startswith("win-") for rid in meta["platforms"]):
        text = bind_sh((HERE / "install.sh").read_text(encoding="utf-8"), meta, args.repo, args.trust)
        target = out / "install.sh"
        target.write_text(text, encoding="utf-8", newline="\n")
        target.chmod(0o755)
        written.append("install.sh")

    print("bound " + meta["product"] + ": " + ", ".join(written))


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    sub = parser.add_subparsers(dest="command", required=True)
    b = sub.add_parser("bind", help="write a product's Scoop manifest and installers")
    b.add_argument("--meta", required=True, help="path to <Product>/dist.json")
    b.add_argument("--version", help="the release version (no leading v); needed for the Scoop manifest")
    b.add_argument("--sums", nargs=1, help="the release's SHA256SUMS; needed with --version")
    b.add_argument("--repo", default=DEFAULT_REPO)
    b.add_argument("--trust", default=str(RELEASE_TRUST), help="the host service's release trust (dbdatakit-release-trust/1) install.sh checks a release against; a test binds its own")
    b.add_argument("--base-url", help="serve the zips from <base-url>/<product>/v<version>/<zip> instead of the GitHub releases (the Windows install tests serve them from that machine)")
    b.add_argument("--pinned-base", help="serve each pinned outside download (scoopWith.pinned) from <pinned-base>/<its file name> instead of its own address, checked against the same pinned hash (the Windows install test serves gVisor's archive from that machine)")
    b.add_argument("--out", required=True)
    b.set_defaults(func=bind)
    args = parser.parse_args()
    args.func(args)


if __name__ == "__main__":
    sys.exit(main())
