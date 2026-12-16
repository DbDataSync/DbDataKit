# usage: remedy.py <label> <repetitions> [--remedies a,b,c] [--no-reboot] [--clean-stop]
# Reproduces the stuck session after a kill and tries what could free it, in order, counting what recovers. Each repetition:
#   1. restarts srv1 and waits for the service's session (as bench.py does);
#   2. runs the checks that use the session (S02, S06 ... S17) as a scheduled task;
#   3. restarts the service gracefully, then kills its process (Stop-Process -Force); the service manager starts it again after five seconds;
#   4. when the new process is not ready after 60 s (the session's name stays taken), tries each remedy in turn until the service is ready, waiting
#      for the new process's session after each, and writes one line to remedy-<label>.jsonl in $SPIKE_BENCH_OUT.
# Remedies (names for --remedies): svc-list svc-terminate admin-list admin-terminate hcs vmwp wslservice newname
#   svc-*    : wslc.exe run by the service's own process (control endpoint exec), as the service's account
#   admin-*  : wslc.exe run by an administrator, as a separate process with a time limit
#   hcs      : hcsdiag.exe list, then kill of the compute system of the old session
#   vmwp     : end the VM worker processes
#   wslservice: sc stop WSLService, then end its process
#   newname  : the control endpoint's next-session call: a new session name over the same storage
# The lab's folder is $LAB_DIR; $SPIKE_HOST is srv1's address.
import base64, json, os, re, sys, time, winrm

SECRETS = open(os.path.join(os.environ.get('LAB_DIR', os.path.expanduser('~/.local/share/dbdatakit-lab')), 'secrets.yml')).read()
def secret(k): return re.search(r'^%s:\s*"?([^"\n]+)"?' % k, SECRETS, re.M).group(1)
ADMIN, SVC = secret('lab_admin_password'), secret('spike_service_account_password')
IP = os.environ.get('SPIKE_HOST', '192.168.150.20')
OUT = os.environ.get('SPIKE_BENCH_OUT', os.getcwd())
label, reps = sys.argv[1], int(sys.argv[2])
args = sys.argv[3:]
remedies = ['svc-list', 'admin-list', 'svc-terminate', 'admin-terminate', 'hcs', 'vmwp', 'wslservice', 'newname']
if '--remedies' in args: remedies = args[args.index('--remedies') + 1].split(',')
reboot_first = '--no-reboot' not in args
CHECKS = "S02,S06,S07,S08,S09,S10,S11,S13,S14,S15,S17"
WSLC = r'C:\Program Files\WSL\wslc.exe'

def ps(code, timeout=90, tries=3):
    err = ''
    for i in range(tries):
        try:
            s = winrm.Session('http://%s:5985/wsman' % IP, auth=('Administrator', ADMIN), transport='ntlm', operation_timeout_sec=30, read_timeout_sec=timeout)
            return s.run_ps(code).std_out.decode('utf-8', 'replace')
        except Exception as e:
            err = str(e)[:120]; time.sleep(8)
    return 'ERROR ' + err

CTRL = "$t=(Get-Content C:\\ProgramData\\DbDataKitSpike\\control.token).Trim(); $h=@{'X-Spike-Token'=$t}; "
def status():
    out = ps(CTRL + "try { Invoke-RestMethod -Uri http://localhost:18481/spike-control/status -Headers $h -TimeoutSec 15 | ConvertTo-Json -Compress } catch { 'ERR ' + $_.Exception.Message }", 60, 1)
    try: return json.loads(out.strip())
    except Exception: return {'error': out.strip()[:200]}

def wait_ready(limit, not_pid=None):
    t0 = time.time(); st = {}
    while time.time() - t0 < limit:
        st = status()
        if st.get('ready') and (not_pid is None or st.get('pid') != not_pid): return int(time.time() - t0), st
        time.sleep(5)
    return None, st

def reboot_and_wait(limit=420):
    t0 = time.time()
    try: winrm.Session('http://%s:5985/wsman' % IP, auth=('Administrator', ADMIN), transport='ntlm').run_cmd('shutdown', ['/r', '/t', '3', '/f'])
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

def run_phase(phase, extra, limit):
    name = 'spike-' + phase
    wrapper = f"""function Read-Host {{ param($Prompt, [switch] $AsSecureString) ConvertTo-SecureString '{SVC.replace("'", "''")}' -AsPlainText -Force }}
$ErrorActionPreference = 'Continue'
Set-Location C:\\spike
Start-Transcript -Path C:\\lab\\{name}.log -Force | Out-Null
& .\\spike.ps1 {phase} {extra}
$code = $LASTEXITCODE
Stop-Transcript | Out-Null
Set-Content C:\\lab\\{name}.exit ([string]$code)
"""
    b64 = base64.b64encode(wrapper.encode('utf-16le')).decode()
    ps(f"""$ProgressPreference='SilentlyContinue'
Remove-Item C:\\lab\\{name}.exit -ErrorAction SilentlyContinue
[IO.File]::WriteAllText('C:\\lab\\wrap-{name}.ps1', [Text.Encoding]::Unicode.GetString([Convert]::FromBase64String('{b64}')))
$a = New-ScheduledTaskAction -Execute powershell.exe -Argument '-NoProfile -ExecutionPolicy Bypass -File C:\\lab\\wrap-{name}.ps1'
Register-ScheduledTask -TaskName {name} -Action $a -User 'LAB\\Administrator' -Password '{ADMIN}' -RunLevel Highest -Force | Out-Null
Start-ScheduledTask -TaskName {name}; 'started'""")
    t0 = time.time()
    while time.time() - t0 < limit:
        out = ps(f"if (Test-Path C:\\lab\\{name}.exit) {{ 'done ' + (Get-Content C:\\lab\\{name}.exit) }} else {{ 'running' }}", tries=1).strip()
        if out.startswith('done'): return out, int(time.time() - t0)
        time.sleep(15)
    ps("Stop-ScheduledTask -TaskName spike-run -ErrorAction SilentlyContinue", tries=1)
    return 'timeout', int(time.time() - t0)

def svc_exec(file, argv, timeout=60):
    body = json.dumps({'File': file, 'Arguments': argv, 'TimeoutSeconds': timeout}).replace("'", "''")
    out = ps(CTRL + f"try {{ Invoke-RestMethod -Method Post -Uri http://localhost:18481/spike-control/exec -Headers $h -Body '{body}' -ContentType 'application/json' -TimeoutSec {timeout + 20} | ConvertTo-Json -Compress }} catch {{ 'ERR ' + $_.Exception.Message }}", timeout + 60, 1)
    return out.strip()[:700]

def admin_exec(file, argv, timeout=60):
    a = ' '.join('"%s"' % x for x in argv).replace("'", "''")
    return ps(f"""$o="$env:TEMP\\r-o.txt"; $e="$env:TEMP\\r-e.txt"; $sw=[Diagnostics.Stopwatch]::StartNew()
$p = Start-Process -FilePath '{file}' -ArgumentList '{a}' -PassThru -NoNewWindow -RedirectStandardOutput $o -RedirectStandardError $e
if (-not $p.WaitForExit({timeout * 1000})) {{ $p.Kill(); $r='TIMEOUT' }} else {{ $r='exit ' + $p.ExitCode }}
$r + ' in ' + $sw.ElapsedMilliseconds + ' ms: ' + ((Get-Content $o,$e -Raw -ErrorAction SilentlyContinue) -join ' ' -replace '\\s+',' ')""", timeout + 60, 1).strip()[:700]

def apply(remedy, st, killed_pid):
    name = st.get('session', 'dbdatakit-spike')
    if remedy == 'svc-list': return svc_exec(WSLC, ['system', 'session', 'list'], 30), False
    if remedy == 'admin-list': return admin_exec(WSLC, ['system', 'session', 'list'], 30), False
    if remedy == 'svc-terminate': return svc_exec(WSLC, ['--session', name, 'system', 'session', 'terminate'], 60), True
    if remedy == 'admin-terminate': return admin_exec(WSLC, ['--session', name, 'system', 'session', 'terminate'], 60), True
    if remedy == 'hcs': return ps("& hcsdiag.exe list 2>&1 | Out-String; $ids = (& hcsdiag.exe list 2>&1 | Select-String '^[0-9a-f-]{36}' | % { $_.Matches[0].Value }); foreach ($i in $ids) { 'kill ' + $i; & hcsdiag.exe kill $i 2>&1 }", 120, 1).strip()[:700], True
    if remedy == 'vmwp': return ps("$p = Get-Process vmwp -ErrorAction SilentlyContinue; 'vmwp: ' + ($p | % { $_.Id }) -join ','; $p | Stop-Process -Force -ErrorAction Continue; Start-Sleep 3; 'left: ' + (Get-Process vmwp -ErrorAction SilentlyContinue | Measure-Object).Count", 60, 1).strip()[:500], True
    if remedy == 'wslservice': return ps("sc.exe stop WSLService | Out-String; Start-Sleep 15; 'state: ' + (Get-Service WSLService).Status; $p = Get-Process wslservice -ErrorAction SilentlyContinue; if ($p) { $p | Stop-Process -Force; Start-Sleep 5 }; 'state after kill: ' + (Get-Service WSLService).Status + ', processes ' + (Get-Process wslservice -ErrorAction SilentlyContinue | Measure-Object).Count; Get-Service WSLService | Start-Service -ErrorAction Continue; 'state: ' + (Get-Service WSLService).Status", 150, 1).strip()[:500], True
    if remedy == 'newname':
        out = ps(CTRL + "try { Invoke-RestMethod -Method Post -Uri http://localhost:18481/spike-control/next-session -Headers $h -TimeoutSec 30 } catch { 'ERR ' + $_.Exception.Message }", 60, 1)
        return out.strip()[:300], True
    return 'unknown remedy', False

for i in range(1, reps + 1):
    rec = {'label': label, 'rep': i, 'start': time.strftime('%FT%T'), 'remedies': []}
    try:
        if reboot_first:
            rec['reboot_ready_s'] = reboot_and_wait()
            if rec['reboot_ready_s'] is None: raise RuntimeError('service not ready after a restart')
        ps("Remove-Item C:\\ProgramData\\DbDataKitSpike\\sessions-left.json -ErrorAction SilentlyContinue", tries=1)
        task, secs = run_phase('run', f"-Only '{CHECKS}'", 600)
        rec['checks'] = f'{task} in {secs} s'
        # The service's graceful restart (its release of the session) is timed. A stop still pending after 90 s counts as hung, and its process is
        # killed; a stop that ended is followed by a kill of the new process. Both leave the state a crash leaves.
        old = status().get('pid')
        ps("(Invoke-CimMethod -ClassName Win32_Process -MethodName Create -Arguments @{CommandLine='powershell.exe -NoProfile -Command Restart-Service DbDataKitSpike -Force'}).ReturnValue", 30, 1)
        secs, s0 = wait_ready(90, old)
        rec['graceful_restart_s'] = secs
        if secs is None:
            rec['graceful_restart'] = 'hung: ' + ps("(Get-Service DbDataKitSpike).Status", tries=1).strip()
            pid = old
        else:
            rec['graceful_restart'] = 'ok'
            pid = s0.get('pid'); rec['session_before_kill'] = s0.get('session')
        rec['vmwp_before'] = ps("(Get-Process vmwp,wslcsession -ErrorAction SilentlyContinue | % { $_.Name + ':' + $_.Id }) -join ','", tries=1).strip()
        ps(f"Get-Process -Id {pid} -ErrorAction SilentlyContinue | Stop-Process -Force", tries=1)
        secs, st = wait_ready(90, pid)
        rec['kill_to_ready_s'] = secs
        if secs is not None:
            rec['outcome'] = 'recovered by itself'
        else:
            rec['stuck'] = (st.get('starting') or st.get('error') or '')[:160]
            rec['outcome'] = 'stuck'
            for r in remedies:
                out, wait = apply(r, st, pid)
                entry = {'remedy': r, 'result': out}
                if wait:
                    secs, st2 = wait_ready(120, pid)
                    entry['ready_after_s'] = secs
                    if secs is not None:
                        entry['recovered'] = True
                        rec['outcome'] = 'recovered by ' + r
                        rec['remedies'].append(entry); break
                    st = st2 or st
                    entry['starting'] = (st.get('starting') or '')[:120]
                rec['remedies'].append(entry)
            rec['state_end'] = ps("(Get-Service WSLService,DbDataKitSpike | % { $_.Name + '=' + $_.Status }) -join ';'; 'vmwp=' + (Get-Process vmwp -ErrorAction SilentlyContinue | Measure-Object).Count; 'wslcsession=' + (Get-Process wslcsession -ErrorAction SilentlyContinue | Measure-Object).Count", tries=1).strip()
    except Exception as e:
        rec['outcome'] = 'error: ' + str(e)[:200]
    open(f'{OUT}/remedy-{label}.jsonl', 'a').write(json.dumps(rec) + '\n')
    print(i, rec['outcome'], rec.get('kill_to_ready_s'), flush=True)
