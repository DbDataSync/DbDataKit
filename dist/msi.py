#!/usr/bin/env python3
"""Builds a product's Windows installer (.msi) from its release package, with wixl (msitools), not the WiX toolset.

    msi.py build --meta DbDataGateway/dist.json --version 2026.10.19.509 --payload <unzipped win-x64 package> --out dbdatakit-gateway-v2026.10.19.509-win-x64.msi
    msi.py wxs   (same arguments, no --out: prints the WiX-schema source)

The MSI copies the package to %ProgramFiles%\\<product> (%ProgramFiles%\\dbdatakit-gateway), the folder install.ps1 uses. For a product with a Windows service (`service` in dist.json) it also runs the
product's own `register` command after the files are copied (INSTALLSERVICE=0 skips it) and `unregister` on removal, so the service setup has
one implementation. An upgrade (same UpgradeCode, higher version) installs the new files first and removes the old product after InstallFinalize:
the other order lets Windows Installer skip files it still sees from the old version and then delete them. The registered service is kept,
stopped for the file copy and started again. A product with `msi.addToPath` gets its folder on the machine PATH. Settings and data live outside the package and are
never touched. A product with `exportComponent` takes `ADDPDFEXPORT=1` (and `EXPORTSOURCE=<folder or https address>`): the product installs its PDF export component after the files are copied
(`export install`, plan 32 DBR16). Double-click installs with the standard Windows Installer prompts; `msiexec /i x.msi /qn` is silent.

wixl is the msitools project's builder (LGPL, `apt install wixl`). It reads the WiX schema but is independent of the WiX toolset.
"""
import argparse
import hashlib
import importlib.util
import json
import os
import pathlib
import re
import shutil
import subprocess
import sys
import tempfile
import uuid
from xml.sax.saxutils import quoteattr as _quoteattr

NAMESPACE = "http://schemas.microsoft.com/wix/2006/wi"
MANUFACTURER = "DbDataSync"


def quoteattr(value):
    """An XML attribute value, with `$` doubled: wixl runs its own preprocessor over attribute text and drops a lone `$`, and `$$` is its literal one."""
    return _quoteattr(str(value).replace("$", "$$"))


def msi_version(version):
    """CalVer YYYY.M.D.HHmm (optionally -beta) as an MSI ProductVersion.

    Windows Installer compares three fields, the last of them up to 65535, so the day and time of day share it:
    2026.10.19.509 -> 26.10.27669 (19 * 1440 + 5 * 60 + 9). It sorts in release order, which is all an upgrade needs.
    """
    core = version.split("-", 1)[0]
    m = re.fullmatch(r"(\d{4})\.(\d{1,2})\.(\d{1,2})\.(\d{1,4})", core)
    if not m:
        raise SystemExit(f"'{version}' is not a CalVer version (YYYY.M.D.HHmm)")
    year, month, day, hm = (int(x) for x in m.groups())
    hour, minute = divmod(hm, 100)
    if not (2000 <= year <= 2255 and 1 <= month <= 12 and 1 <= day <= 31 and hour < 24 and minute < 60):
        raise SystemExit(f"'{version}' is not a valid date and time")
    return f"{year - 2000}.{month}.{day * 1440 + hour * 60 + minute}"


def _id(prefix, text):
    return prefix + hashlib.md5(text.encode("utf-8")).hexdigest()[:20]


def _command(template, name):
    return template.replace("{name}", name)


def _ps_quote(text):
    return "'" + text.replace("'", "''") + "'"


def _msi_escape(text):
    # Do not put a square bracket inside {braces} in a command: see _dotnet_check.
    """Square brackets start a property reference in an MSI command line; [\\[] and [\\]] are the literal ones."""
    return re.sub(r"[\[\]]", lambda m: "[\\[]" if m.group() == "[" else "[\\]]", text)


def _ps_command(script):
    # Properties ([INSTALLFOLDER]) are written as @{NAME} in the script and become MSI property references after the literal brackets are escaped.
    escaped = _msi_escape(script)
    escaped = re.sub(r"@\{([A-Z]+)\}", lambda m: "[" + m.group(1) + "]", escaped)
    return f'-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command "{escaped}"'


def _path_edit(add):
    """Edits the machine PATH without expanding the entries already there (%SystemRoot% stays %SystemRoot%)."""
    return (
        "$ErrorActionPreference = 'Stop'; "
        "$k = Get-Item 'HKLM:\\SYSTEM\\CurrentControlSet\\Control\\Session Manager\\Environment'; "
        "$d = '@{INSTALLFOLDER}'.TrimEnd('\\'); "
        "$p = $k.GetValue('Path', '', [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames); "
        "$parts = @($p -split ';' | Where-Object { $_ -ne '' -and $_.TrimEnd('\\') -ne $d }); "
        + ("$parts += $d; " if add else "")
        + "Set-ItemProperty -Path $k.PSPath -Name Path -Value ($parts -join ';') -Type ExpandString"
    )


ANNOUNCE_VARIABLE = "DBDATAKIT_ANNOUNCE_URL"


def _announce_set():
    """Validates the ANNOUNCEURL property and sets the machine variable a server announces itself with (plan 33 SC10). No braces around a bracket (see _dotnet_check)."""
    return (
        "$ErrorActionPreference = 'Stop'; $u = '@{ANNOUNCEURL}'; "
        "if ($u -notmatch '^https?://\\S+$' -or $u.Contains([string][char]39)) { Write-Error 'ANNOUNCEURL must be the console announce address, such as http://console:7801'; exit 1 }; "
        f"[Environment]::SetEnvironmentVariable('{ANNOUNCE_VARIABLE}', $u, 'Machine')"
    )


def _dotnet_check(major, message):
    """Fails (exit 1, with the message) unless a shared runtime of that major version is under Program Files\\dotnet or DOTNET_ROOT."""
    return (
        "$roots = @((Join-Path $env:ProgramFiles 'dotnet'), $env:DOTNET_ROOT) | Where-Object { $_ }; "
        f"$found = $roots | Where-Object {{ Test-Path (Join-Path $_ 'shared\\Microsoft.NETCore.App') }} | "
        f"ForEach-Object {{ Get-ChildItem (Join-Path $_ 'shared\\Microsoft.NETCore.App') -Directory -Filter '{major}.*' }}; "
        # No [brackets] in here: Windows Installer reads {...} that contains a [...] as a conditional group and drops the braces.
        f"if (-not $found) {{ Write-Error {_ps_quote(message)}; exit 1 }}"
    )


def powershell_sequence_remove(pair):
    action_id, condition = pair
    return f'<Custom Action="{action_id}" Sequence="3499">{condition}</Custom>'


def wxs(meta, version, payload):
    msi = meta.get("msi") or {}
    if not msi.get("upgradeCode"):
        raise SystemExit(f"{meta['product']}: dist.json needs msi.upgradeCode (a fixed GUID, never changed)")
    upgrade_code = str(uuid.UUID(msi["upgradeCode"])).upper()
    service = meta.get("service") or {}
    exe_name = meta["platforms"]["win-x64"]["exe"]
    display = meta["displayName"]
    payload = pathlib.Path(payload)
    if not (payload / exe_name).is_file():
        raise SystemExit(f"{payload} has no {exe_name}: not an unpacked win-x64 package")

    guid_namespace = uuid.UUID(upgrade_code)   # component GUIDs are stable across versions, as upgrades require
    tree = {}
    for base, _dirs, files in os.walk(payload):
        rel = pathlib.PurePath(os.path.relpath(base, payload)).as_posix()
        tree["" if rel == "." else rel] = sorted(files)
    exe_file_id = _id("f_", exe_name)
    product_version = msi_version(version)

    components = []

    def directory(rel, depth):
        pad = "  " * depth
        lines = []
        for name in tree.get(rel, []):
            path = f"{rel}/{name}" if rel else name
            comp = _id("c_", path)
            components.append(comp)
            lines.append(
                f'{pad}<Component Id="{comp}" Guid="{str(uuid.uuid5(guid_namespace, path)).upper()}" Win64="yes">'
                f'\n{pad}  <File Id="{_id("f_", path)}" Name={quoteattr(name)} Source={quoteattr(str(payload / path))} KeyPath="yes"/>'
                f'\n{pad}</Component>')
        children = sorted(d for d in tree if d and d.rpartition("/")[0] == rel)
        for child in children:
            lines.append(f'{pad}<Directory Id="{_id("d_", child)}" Name={quoteattr(child.rpartition("/")[2])}>')
            lines.append(directory(child, depth + 1))
            lines.append(f'{pad}</Directory>')
        return "\n".join(lines)

    body = directory("", 5)
    actions = [
        # PowerShell's path as a property, resolved when the deferred actions below are scheduled (wixl cannot take a Directory for an exe action).
        '<CustomAction Id="SetPowerShell" Property="POWERSHELLEXE" Value="[System64Folder]WindowsPowerShell\\v1.0\\powershell.exe"/>',
    ]
    # Explicit sequence numbers, not Before/After: wixl's relative placement misorders actions (it even moved RemoveExistingProducts after
    # InstallFiles). The standard actions sit at InstallValidate 1400, RemoveExistingProducts 1401, InstallInitialize 1500, StopServices 1900,
    # DeleteServices 2000, RemoveFiles 3500, InstallFiles 4000, StartServices 5900.
    # The old product is removed after the new one is installed (see the module docstring). Components keep their GUIDs between versions, so the
    # files both versions have are reference-counted, not deleted. FindRelatedProducts (25) is added by wixl along with the Upgrade table.
    sequence = ['<Custom Action="SetPowerShell" Sequence="1450"/>', '<Custom Action="RemoveExistingProducts" Sequence="6601"/>']
    after_files = []   # run in order after the files are copied, each after the previous one

    def powershell(action_id, script, condition, ignore=True, immediate=False):
        execute = 'Execute="immediate"' if immediate else 'Execute="deferred" Impersonate="no"'
        actions.append(
            f'<CustomAction Id="{action_id}" Property="POWERSHELLEXE" ExeCommand={quoteattr(_ps_command(script))} '
            f'{execute} Return="{"ignore" if ignore else "check"}"/>')
        return action_id, condition

    if service:
        register = _command(service["register"], service["name"])
        unregister = _command(service["unregister"], service["name"])
        actions += [
            f'<CustomAction Id="RegisterService" FileKey="{exe_file_id}" ExeCommand={quoteattr(register)} Execute="deferred" Impersonate="no" Return="check"/>',
            f'<CustomAction Id="UnregisterService" FileKey="{exe_file_id}" ExeCommand={quoteattr(unregister)} Execute="deferred" Impersonate="no" Return="ignore"/>',
        ]
        # A fresh install registers the service (stopped, so it can be configured first); an upgrade keeps the registration it has.
        after_files.append(("RegisterService", 'NOT Installed AND NOT WIX_UPGRADE_DETECTED AND INSTALLSERVICE="1"'))
        # The installer stopped the service to replace its files; an upgrade starts it again.
        after_files.append(powershell("StartService", f"Start-Service -Name {_ps_quote(service['name'])} -ErrorAction SilentlyContinue",
                                      'WIX_UPGRADE_DETECTED AND INSTALLSERVICE="1"'))
        # Stopped for the file copy (an upgrade) and for a plain removal. The old product's own removal, after the upgrade, must not stop it again,
        # so this is a condition of the new install and of a removal, not of an upgrade's removal of the old product.
        stop_id, stop_condition = powershell(
            "StopService", f"Stop-Service -Name {_ps_quote(service['name'])} -Force -ErrorAction SilentlyContinue",
            '(REMOVE="ALL" AND NOT UPGRADINGPRODUCTCODE) OR WIX_UPGRADE_DETECTED')
        sequence.append(f'<Custom Action="{stop_id}" Sequence="1900">{stop_condition}</Custom>')
        sequence.append('<Custom Action="UnregisterService" Sequence="1901">REMOVE="ALL" AND NOT UPGRADINGPRODUCTCODE</Custom>')
    if meta.get("exportComponent"):
        # msiexec /i <file>.msi ADDPDFEXPORT=1 [EXPORTSOURCE=D:\release-files]: the product installs its own PDF export component (plan 32 DBR16, owner decision 2026-11-12): it downloads the
        # release's asset for this platform (or reads EXPORTSOURCE, a folder or an https address, for a machine with no internet), checks it against SHA256SUMS and its pins and sets
        # views.export. Before the service starts (a fresh install registers it stopped; an upgrade starts it after this), so the one start reads it. A refusal does not undo the product's install
        # (Return="ignore"; the message is in the installer log): `<program> export status` and the console's Server settings say what is missing.
        command = f"export install --version {version}"
        actions += [
            f'<CustomAction Id="InstallPdfExport" FileKey="{exe_file_id}" ExeCommand={quoteattr(command)} Execute="deferred" Impersonate="no" Return="ignore"/>',
            f'<CustomAction Id="InstallPdfExportFrom" FileKey="{exe_file_id}" ExeCommand={quoteattr(command + " --source " + chr(34) + "[EXPORTSOURCE]" + chr(34))} Execute="deferred" Impersonate="no" Return="ignore"/>',
        ]
        at = next((i for i, (action_id, _c) in enumerate(after_files) if action_id == "StartService"), len(after_files))
        after_files[at:at] = [("InstallPdfExport", "ADDPDFEXPORT AND NOT EXPORTSOURCE"), ("InstallPdfExportFrom", "ADDPDFEXPORT AND EXPORTSOURCE")]
    if meta.get("requiresDotnet"):
        # Before anything changes: a clear sentence in the error (Windows Installer shows the failed command), not a service that will not start later.
        major = str(meta["requiresDotnet"]).split(".")[0]
        message = f"{display} needs the .NET {major} runtime (x64): https://dotnet.microsoft.com/download (or install with SKIPDOTNETCHECK=1)."
        check_id, check_condition = powershell("CheckDotnetRuntime", _dotnet_check(major, message), "NOT Installed AND NOT SKIPDOTNETCHECK",
                                               ignore=False, immediate=True)
        sequence.append(f'<Custom Action="{check_id}" Sequence="1460">{check_condition}</Custom>')
    if meta.get("announces"):
        # msiexec /i <file>.msi ANNOUNCEURL=http://console:7801: the server then waits in the console's pending list (dbdatakit-console instance pending); an administrator confirms.
        # The variable is shared by the products on the machine, so a removal leaves it, as it leaves the data folders.
        announce_id, announce_condition = powershell("SetAnnounceUrl", _announce_set(), 'ANNOUNCEURL AND NOT Installed', ignore=False, immediate=True)
        sequence.append(f'<Custom Action="{announce_id}" Sequence="1470">{announce_condition}</Custom>')
    if msi.get("addToPath"):
        after_files.append(powershell("AddToPath", _path_edit(True), "NOT Installed", ignore=False))
        sequence.append(
            powershell_sequence_remove(powershell("RemoveFromPath", _path_edit(False), 'REMOVE="ALL" AND NOT UPGRADINGPRODUCTCODE')))
    for number, (action_id, condition) in enumerate(after_files, start=4001):
        sequence.append(f'<Custom Action="{action_id}" Sequence="{number}">{condition}</Custom>')
    properties = [
        f'<Property Id="ARPCOMMENTS" Value={quoteattr(f"{display} {version}")}/>',
        f'<Property Id="ARPURLINFOABOUT" Value={quoteattr(meta["homepage"])}/>',
    ]
    if service:
        properties.append('<Property Id="INSTALLSERVICE" Value="1"/>')

    indent = "    "
    parts = [
        '<?xml version="1.0" encoding="utf-8"?>',
        f'<Wix xmlns="{NAMESPACE}">',
        f'  <Product Id="*" Name={quoteattr(display)} Language="1033" Version="{product_version}" Manufacturer={quoteattr(MANUFACTURER)} UpgradeCode="{{{upgrade_code}}}">',
        f'{indent}<Package InstallerVersion="500" Compressed="yes" InstallScope="perMachine" Description={quoteattr(f"{display} {version}")}/>',
        f'{indent}<Upgrade Id="{{{upgrade_code}}}">',
        f'{indent}  <UpgradeVersion Minimum="0.0.0" Maximum="{product_version}" IncludeMinimum="yes" IncludeMaximum="no" Property="WIX_UPGRADE_DETECTED" OnlyDetect="no"/>',
        f'{indent}  <UpgradeVersion Minimum="{product_version}" IncludeMinimum="no" OnlyDetect="yes" Property="WIX_DOWNGRADE_DETECTED"/>',
        f'{indent}</Upgrade>',
        f'{indent}<Condition Message={quoteattr(f"A newer version of {display} is already installed.")}>NOT WIX_DOWNGRADE_DETECTED</Condition>',
        f'{indent}<Media Id="1" Cabinet="payload.cab" EmbedCab="yes"/>',
        *[indent + p for p in properties],
        f'{indent}<Directory Id="TARGETDIR" Name="SourceDir">',
        f'{indent}  <Directory Id="ProgramFiles64Folder">',
        f'{indent}    <Directory Id="INSTALLFOLDER" Name={quoteattr(meta["product"])}>',
        body,
        f'{indent}    </Directory>',
        f'{indent}  </Directory>',
        f'{indent}</Directory>',
        f'{indent}<Feature Id="Main" Title={quoteattr(display)} Level="1">',
        *[f'{indent}  <ComponentRef Id="{c}"/>' for c in components],
        f'{indent}</Feature>',
        *[indent + a for a in actions],
    ]
    if sequence:
        parts += [f'{indent}<InstallExecuteSequence>', *[f'{indent}  {s}' for s in sequence], f'{indent}</InstallExecuteSequence>']
    parts += ['  </Product>', '</Wix>', '']
    return "\n".join(parts)


def _load_meta(path):
    """The product's dist.json read as dist.py reads it (the Windows service name of a suite product comes from the suite's table); loaded by its path, since
    `python3 -I` puts no script folder on the import path."""
    spec = importlib.util.spec_from_file_location("dist", pathlib.Path(__file__).resolve().parent / "dist.py")
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module.load_meta(path)


def build(args):
    meta = _load_meta(args.meta)
    source = wxs(meta, args.version, args.payload)
    if args.command == "wxs":
        sys.stdout.write(source)
        return
    wixl = shutil.which(args.wixl)
    if not wixl:
        raise SystemExit(f"{args.wixl} was not found (apt install wixl)")
    with tempfile.TemporaryDirectory() as tmp:
        wxs_path = pathlib.Path(tmp) / f"{meta['product']}.wxs"
        wxs_path.write_text(source, encoding="utf-8", newline="\n")
        out = pathlib.Path(args.out)
        out.parent.mkdir(parents=True, exist_ok=True)
        subprocess.run([wixl, "-a", "x64", "-o", str(out), str(wxs_path)], check=True)
    print(f"built {out} ({out.stat().st_size} bytes)")


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    sub = parser.add_subparsers(dest="command", required=True)
    for name in ("build", "wxs"):
        p = sub.add_parser(name)
        p.add_argument("--meta", required=True)
        p.add_argument("--version", required=True)
        p.add_argument("--payload", required=True)
        p.add_argument("--wixl", default="wixl")
        if name == "build":
            p.add_argument("--out", required=True)
        p.set_defaults(func=build)
    args = parser.parse_args()
    args.func(args)


if __name__ == "__main__":
    sys.exit(main())
