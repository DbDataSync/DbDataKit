# usage: bench.py <label> <check[:only-list]> <repetitions> [--no-reboot]
# Repeats one spike check (S04, S05, S12, S25 ...) on srv1: restarts the machine before each repetition, waits for the service's session, runs
# `spike.ps1 run -Only <only-list>` (default: the check alone) as a scheduled task, and records the outcome (the check's record, the time, whether
# it hung) in bench-<label>.jsonl in $SPIKE_BENCH_OUT (default: the current folder). The check S04 with the list
# S04:S02,S06,S07,S08,S09,S10,S11,S13,S14,S15,S17,S04 runs S04 after the checks that use the session, which is how its stuck session shows.
# The lab's folder is $LAB_DIR (default ~/.local/share/dbdatakit-lab); $SPIKE_HOST is srv1's address.
import base64, json, os, re, subprocess, sys, time, winrm

SECRETS = open(os.path.join(os.environ.get('LAB_DIR', os.path.expanduser('~/.local/share/dbdatakit-lab')), 'secrets.yml')).read()
def secret(k): return re.search(r'^%s:\s*"?([^"\n]+)"?' % k, SECRETS, re.M).group(1)
ADMIN, SVC = secret('lab_admin_password'), secret('spike_service_account_password')
IP = os.environ.get('SPIKE_HOST', '192.168.150.20')
OUT = os.environ.get('SPIKE_BENCH_OUT', os.getcwd())
label, check, reps = sys.argv[1], sys.argv[2], int(sys.argv[3])
only = check.split(':', 1)[1] if ':' in check else check
check = check.split(':', 1)[0]
reboot_first = '--no-reboot' not in sys.argv

def session(timeout=60):
    return winrm.Session('http://%s:5985/wsman' % IP, auth=('Administrator', ADMIN), transport='ntlm', operation_timeout_sec=20, read_timeout_sec=timeout)

def ps(code, timeout=60, tries=3):
    for i in range(tries):
        try:
            return session(timeout).run_ps(code).std_out.decode('utf-8', 'replace')
        except Exception as e:
            err = str(e)[:120]; time.sleep(8)
    return 'ERROR ' + err

def reboot_and_wait(limit=420):
    t0 = time.time()
    try: session().run_cmd('shutdown', ['/r', '/t', '3', '/f'])
    except Exception: pass
    time.sleep(40)
    while time.time() - t0 < limit:
        out = ps("(Get-CimInstance Win32_OperatingSystem).LastBootUpTime.ToUniversalTime().ToString('o'); (Get-Service WSLService,DbDataKitSpike | % { $_.Name + '=' + $_.Status }) -join ';'; (Get-Content C:\\ProgramData\\DbDataKitSpike\\logs\\service.log -Tail 400 | Select-String 'session started' | Select-Object -Last 1).Line", tries=1)
        lines = [l.strip() for l in out.strip().splitlines() if l.strip()]
        if len(lines) >= 3 and 'DbDataKitSpike=Running' in lines[1]:
            boot = lines[0][:19]; started = re.match(r'(\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d)', lines[2])
            if started and started.group(1) > boot: return int(time.time() - t0)
        time.sleep(10)
    return None

def start_task(phase, extra):
    q = lambda v: v.replace("'", "''")
    name = 'spike-' + phase
    wrapper = f"""function Read-Host {{ param($Prompt, [switch] $AsSecureString) ConvertTo-SecureString '{q(SVC)}' -AsPlainText -Force }}
$ErrorActionPreference = 'Continue'
Set-Location C:\\spike
Start-Transcript -Path C:\\lab\\{name}.log -Force | Out-Null
& .\\spike.ps1 {phase} {extra}
$code = $LASTEXITCODE
Stop-Transcript | Out-Null
Set-Content C:\\lab\\{name}.exit ([string]$code)
"""
    b64 = base64.b64encode(wrapper.encode('utf-16le')).decode()
    return ps(f"""$ProgressPreference='SilentlyContinue'
Remove-Item C:\\lab\\{name}.exit -ErrorAction SilentlyContinue
[IO.File]::WriteAllText('C:\\lab\\wrap-{name}.ps1', [Text.Encoding]::Unicode.GetString([Convert]::FromBase64String('{b64}')))
$a = New-ScheduledTaskAction -Execute powershell.exe -Argument '-NoProfile -ExecutionPolicy Bypass -File C:\\lab\\wrap-{name}.ps1'
Register-ScheduledTask -TaskName {name} -Action $a -User 'LAB\\Administrator' -Password '{ADMIN}' -RunLevel Highest -Force | Out-Null
Start-ScheduledTask -TaskName {name}; 'started'""")

def wait_task(phase, limit):
    name = 'spike-' + phase; t0 = time.time()
    while time.time() - t0 < limit:
        out = ps(f"if (Test-Path C:\\lab\\{name}.exit) {{ 'done ' + (Get-Content C:\\lab\\{name}.exit) }} else {{ 'running' }}", tries=1).strip()
        if out.startswith('done'): return out, int(time.time() - t0)
        time.sleep(15)
    return 'timeout', int(time.time() - t0)

results = []
for i in range(1, reps + 1):
    rec = {'label': label, 'check': check, 'rep': i, 'start': time.strftime('%FT%T')}
    if reboot_first:
        rec['reboot_ready_s'] = reboot_and_wait()
        if rec['reboot_ready_s'] is None:
            rec['outcome'] = 'service not ready after a restart'
    if rec.get('outcome') is None:
        start_task('run', f"-Only '{only}'")
        status, secs = wait_task('run', 420)
        rec['task'] = status; rec['task_s'] = secs
        rec['outcome'] = 'finished' if status.startswith('done') else 'hung'
        if rec['outcome'] == 'hung':
            rec['state'] = ps("(Get-Service WSLService,DbDataKitSpike | % { $_.Name + '=' + $_.Status }) -join ';'; 'vmwp=' + (Get-Process vmwp -ErrorAction SilentlyContinue | Measure-Object).Count; 'wslcsession=' + (Get-Process wslcsession -ErrorAction SilentlyContinue | Measure-Object).Count; (Get-Content C:\\ProgramData\\DbDataKitSpike\\logs\\service.log -Tail 3 | % { $_.Substring(0,[Math]::Min(170,$_.Length)) }) -join ' | '", tries=2).strip()
            ps("Stop-ScheduledTask -TaskName spike-run -ErrorAction SilentlyContinue", tries=1)
        raw = ps(f"foreach ($f in 'S{check[1:]}.service','S{check[1:]}.script') {{ $p = \"C:\\ProgramData\\DbDataKitSpike\\results\\$f.json\"; if (Test-Path $p) {{ '#### ' + $f; Get-Content $p -Raw }} }}", tries=2)
        rec['records'] = raw[:6000]
    open(f'{OUT}/bench-{label}.jsonl', 'a').write(json.dumps(rec) + '\n')
    print(i, rec['outcome'], rec.get('task_s'), rec.get('state', '')[:200], flush=True)
