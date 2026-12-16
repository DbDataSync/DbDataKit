# Runs one phase of spike.ps1 on a lab VM as a scheduled task of LAB\Administrator, with the service account's password given to the script's
# prompt, and reads the phase's log and exit code. A phase that asks for a password at the console (run) cannot run over a plain WinRM command.
#   spiketask.py start <vm-ip> <phase> [spike arguments...]    starts the task
#   spiketask.py wait <vm-ip> <phase> [seconds]                waits for its exit code ("done <code>", or "still running")
#   spiketask.py log <vm-ip> <phase> [lines]                   the tail of its transcript
# The lab's folder is $LAB_DIR (default ~/.local/share/dbdatakit-lab); the passwords come from its secrets.yml and are never printed.
import os, re, sys, time, winrm
secrets = open(os.path.join(os.environ.get('LAB_DIR', os.path.expanduser('~/.local/share/dbdatakit-lab')), 'secrets.yml')).read()
def secret(k): return re.search(r'^%s:\s*"?([^"\n]+)"?' % k, secrets, re.M).group(1)
admin, svc = secret('lab_admin_password'), secret('spike_service_account_password')
mode, ip, phase = sys.argv[1:4]; extra = ' '.join(sys.argv[4:])
s = winrm.Session('http://%s:5985/wsman' % ip, auth=('Administrator', admin), transport='ntlm', operation_timeout_sec=30, read_timeout_sec=60)
def ps(code):
    r = s.run_ps(code); return r.std_out.decode('utf-8', 'replace')
name = 'spike-' + phase
if mode == 'start':
    q = lambda v: v.replace("'", "''")
    wrapper = f"""function Read-Host {{ param($Prompt, [switch] $AsSecureString) ConvertTo-SecureString '{q(svc)}' -AsPlainText -Force }}
$ErrorActionPreference = 'Continue'
Set-Location C:\\spike
Start-Transcript -Path C:\\lab\\{name}.log -Force | Out-Null
& .\\spike.ps1 {phase} {extra}
$code = $LASTEXITCODE
Stop-Transcript | Out-Null
Set-Content C:\\lab\\{name}.exit ([string]$code)
"""
    b64 = __import__('base64').b64encode(wrapper.encode('utf-16le')).decode()
    print(ps(f"""
$ProgressPreference='SilentlyContinue'
Remove-Item C:\\lab\\{name}.exit -ErrorAction SilentlyContinue
[IO.File]::WriteAllText('C:\\lab\\wrap-{name}.ps1', [Text.Encoding]::Unicode.GetString([Convert]::FromBase64String('{b64}')))
icacls C:\\lab\\wrap-{name}.ps1 /inheritance:r /grant 'Administrators:F' /grant 'SYSTEM:F' | Out-Null
$a = New-ScheduledTaskAction -Execute powershell.exe -Argument '-NoProfile -ExecutionPolicy Bypass -File C:\\lab\\wrap-{name}.ps1'
Register-ScheduledTask -TaskName {name} -Action $a -User 'LAB\\Administrator' -Password '{admin}' -RunLevel Highest -Force | Out-Null
Start-ScheduledTask -TaskName {name}
'started {name}'"""))
elif mode == 'wait':
    limit = int(sys.argv[4]) if len(sys.argv) > 4 else 500
    t0 = time.time()
    while time.time() - t0 < limit:
        out = ps(f"if (Test-Path C:\\lab\\{name}.exit) {{ 'done ' + (Get-Content C:\\lab\\{name}.exit) }} else {{ 'running' }}").strip()
        if out.startswith('done'): print(out); break
        time.sleep(20)
    else: print('still running')
elif mode == 'log':
    n = int(sys.argv[4]) if len(sys.argv) > 4 else 60
    print(ps(f"Get-Content C:\\lab\\{name}.log -Tail {n}"))
