# usage: remedy.py <label> <repetitions> [--mode kill|graceful-today|graceful-clean] [--remedies a,b,c|none] [--checks S02,S06,...] [--idle seconds before the stop] [--pre PowerShell run on srv1 after the checks] [--no-reboot]
# Reproduces the stuck session after the service's process ends and tries what could free it, in order, counting what recovers. Each repetition:
#   1. restarts srv1 and waits for the service's session (as bench.py does);
#   2. runs the checks that use the session (S02, S06 ... S17) as a scheduled task;
#   3. ends the service's process the way --mode says: kill (Stop-Process -Force, as a crash), graceful-today (Restart-Service with the stop
#      the spike always had: the session released, not ended), graceful-clean (Restart-Service with clean-stop.on in the data folder: the host's
#      stop order, SessionStop);
#   4. when the new process is not ready after 90 s (the session still holds its name or its disk), tries each remedy in turn until the service is
#      ready, waiting 60 s for the new process's session after each, and writes one line to remedy-<label>.jsonl in $SPIKE_BENCH_OUT.
# Remedies (names for --remedies):
#   list-svc, list-admin     : wslc.exe system session list, run by the service's own process (control endpoint exec) and by an administrator
#   terminate-svc, terminate-admin : wslc.exe --session <name> system session terminate, the same two ways, each as a process with a time limit
#   hcs        : hcsdiag.exe list and kill of the compute systems (with a time limit; hcsdiag itself can hang)
#   vmwp       : end the VM worker processes and the old session's wslcsession process
#   wslservice : sc stop WSLService, then end its process
#   vmcompute  : sc stop vmcompute (the host compute service)
#   newname    : the control endpoint's next-session call: the next start takes another session name over the same storage
# Every call to srv1 has a time limit. The lab's folder is $LAB_DIR; $SPIKE_HOST is srv1's address.
import base64, concurrent.futures, json, os, re, sys, time, winrm

SECRETS = open(os.path.join(os.environ.get('LAB_DIR', os.path.expanduser('~/.local/share/dbdatakit-lab')), 'secrets.yml')).read()
def secret(k): return re.search(r'^%s:\s*"?([^"\n]+)"?' % k, SECRETS, re.M).group(1)
ADMIN, SVC = secret('lab_admin_password'), secret('spike_service_account_password')
IP = os.environ.get('SPIKE_HOST', '192.168.150.20')
OUT = os.environ.get('SPIKE_BENCH_OUT', os.getcwd())
label, reps = sys.argv[1], int(sys.argv[2])
args = sys.argv[3:]
mode = args[args.index('--mode') + 1] if '--mode' in args else 'kill'
remedies = ['list-svc', 'list-admin', 'terminate-svc', 'terminate-admin', 'hcs', 'vmwp', 'wslservice', 'vmcompute', 'newname']
if '--remedies' in args: remedies = args[args.index('--remedies') + 1].split(',')
reboot_first = '--no-reboot' not in args
CHECKS = args[args.index('--checks') + 1] if '--checks' in args else "S02,S06,S07,S08,S09,S10,S11,S13,S14,S15,S17"
if remedies == ['none']: remedies = []
PRE = args[args.index('--pre') + 1] if '--pre' in args else ''
IDLE = int(args[args.index('--idle') + 1]) if '--idle' in args else 0
WSLC = r'C:\Program Files\WSL\wslc.exe'
POOL = concurrent.futures.ThreadPoolExecutor(max_workers=16)

def _run(code, timeout):
    s = winrm.Session('http://%s:5985/wsman' % IP, auth=('Administrator', ADMIN), transport='ntlm', operation_timeout_sec=30, read_timeout_sec=timeout)
    return s.run_ps(code).std_out.decode('utf-8', 'replace')

def ps(code, timeout=90, tries=2):
    err = ''
    for i in range(tries):
        try:
            return POOL.submit(_run, code, timeout).result(timeout + 20)
        except Exception as e:
            err = (type(e).__name__ + ' ' + str(e))[:120]; time.sleep(5)
    return 'ERROR ' + err

CTRL = "$t=(Get-Content C:\\ProgramData\\DbDataKitSpike\\control.token).Trim(); $h=@{'X-Spike-Token'=$t}; "
def status():
    out = ps(CTRL + "try { Invoke-RestMethod -Uri http://localhost:18481/spike-control/status -Headers $h -TimeoutSec 15 | ConvertTo-Json -Compress } catch { 'ERR ' + $_.Exception.Message }", 60, 1)
    try: return json.loads(out[out.index('{'):].strip())
    except Exception: return {'error': out.strip()[:200]}

def wait_ready(limit, not_pid=None):
    t0 = time.time(); st = {}
    while time.time() - t0 < limit:
        st = status()
        if st.get('ready') and (not_pid is None or st.get('pid') != not_pid): return int(time.time() - t0), st
        time.sleep(5)
    return None, st

BOOT = "(Get-CimInstance Win32_OperatingSystem).LastBootUpTime.ToUniversalTime().ToString('o')"

def reboot_and_wait(limit=480):
    t0 = time.time()
    old = ps(BOOT, 60, 2).strip()[:19]
    try: winrm.Session('http://%s:5985/wsman' % IP, auth=('Administrator', ADMIN), transport='ntlm').run_cmd('shutdown', ['/r', '/t', '3', '/f'])
    except Exception: pass
    time.sleep(40)
    while time.time() - t0 < limit:
        out = ps(BOOT + "; (Get-Service WSLService,DbDataKitSpike | % { $_.Name + '=' + $_.Status }) -join ';'; (Get-Content C:\\ProgramData\\DbDataKitSpike\\logs\\service.log -Tail 400 | Select-String 'session started' | Select-Object -Last 1).Line", 60, 1)
        lines = [l.strip() for l in out.strip().splitlines() if l.strip()]
        if len(lines) >= 3 and 'DbDataKitSpike=Running' in lines[1] and lines[0][:19] != old:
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
        out = ps(f"if (Test-Path C:\\lab\\{name}.exit) {{ 'done ' + (Get-Content C:\\lab\\{name}.exit) }} else {{ 'running' }}", 60, 1).strip()
        if out.startswith('done'): return out, int(time.time() - t0)
        time.sleep(15)
    ps(f"Stop-ScheduledTask -TaskName {name} -ErrorAction SilentlyContinue", 60, 1)
    return 'timeout', int(time.time() - t0)

def svc_exec(file, argv, timeout=60):
    body = json.dumps({'File': file, 'Arguments': argv, 'TimeoutSeconds': timeout}).replace("'", "''")
    out = ps(CTRL + f"try {{ Invoke-RestMethod -Method Post -Uri http://localhost:18481/spike-control/exec -Headers $h -Body '{body}' -ContentType 'application/json' -TimeoutSec {timeout + 20} | ConvertTo-Json -Compress }} catch {{ 'ERR ' + $_.Exception.Message }}", timeout + 60, 1)
    return out.strip()[:500]

def admin_exec(file, argv, timeout=60):
    a = ' '.join('"%s"' % x for x in argv).replace("'", "''")
    return ps(f"""$o="C:\\lab\\r-o.txt"; $e="C:\\lab\\r-e.txt"; Remove-Item $o,$e -EA SilentlyContinue; $sw=[Diagnostics.Stopwatch]::StartNew()
$p = Start-Process -FilePath '{file}' -ArgumentList '{a}' -PassThru -NoNewWindow -RedirectStandardOutput $o -RedirectStandardError $e
if (-not $p.WaitForExit({timeout * 1000})) {{ Stop-Process -Id $p.Id -Force; $r='TIMEOUT' }} else {{ $r='exit ' + $p.ExitCode }}
$r + ' in ' + $sw.ElapsedMilliseconds + ' ms: ' + ((Get-Content $o,$e -Raw -ErrorAction SilentlyContinue) -join ' ' -replace '\\s+',' ')""", timeout + 60, 1).strip()[:500]

def apply(remedy, st):
    name = st.get('session') or 'dbdatakit-spike'
    if remedy == 'list-svc': return svc_exec(WSLC, ['system', 'session', 'list'], 30), False
    if remedy == 'list-admin': return admin_exec(WSLC, ['system', 'session', 'list'], 30), False
    if remedy == 'terminate-svc': return svc_exec(WSLC, ['--session', name, 'system', 'session', 'terminate'], 60), True
    if remedy == 'terminate-admin': return admin_exec(WSLC, ['--session', name, 'system', 'session', 'terminate'], 60), True
    if remedy == 'hcs':
        return ps("""$o = Start-Process hcsdiag.exe -ArgumentList 'list' -PassThru -NoNewWindow -RedirectStandardOutput C:\\lab\\h.txt
if (-not $o.WaitForExit(30000)) { Stop-Process -Id $o.Id -Force; 'hcsdiag list did not end in 30 s' } else {
  $ids = (Get-Content C:\\lab\\h.txt | Select-String '^[0-9a-f-]{36}$' | % { $_.Matches[0].Value }); 'ids: ' + ($ids -join ',')
  foreach ($i in $ids) { $k = Start-Process hcsdiag.exe -ArgumentList ('kill ' + $i) -PassThru -NoNewWindow; if (-not $k.WaitForExit(30000)) { Stop-Process -Id $k.Id -Force; 'kill ' + $i + ' did not end in 30 s' } else { 'kill ' + $i + ' exit ' + $k.ExitCode } } }""", 150, 1).strip()[:500], True
    if remedy == 'vmwp':
        return ps("""$v = Get-Process vmwp -EA SilentlyContinue; 'vmwp: ' + (($v | % { $_.Id }) -join ',')
foreach ($p in $v) { 'taskkill ' + $p.Id + ': ' + ((& taskkill.exe /f /pid $p.Id 2>&1) -join ' ') }
Get-Process wslcsession -EA SilentlyContinue | ? { $_.StartTime -lt (Get-Date).AddMinutes(-1) } | % { 'ending wslcsession ' + $_.Id; Stop-Process -Id $_.Id -Force -EA SilentlyContinue }
Start-Sleep 3; 'vmwp left: ' + (Get-Process vmwp -EA SilentlyContinue | measure).Count""", 90, 1).strip()[:500], True
    if remedy == 'wslservice':
        return ps("sc.exe stop WSLService | Out-Null; Start-Sleep 15; 'state: ' + (Get-Service WSLService).Status; $p = Get-Process wslservice -EA SilentlyContinue; if ($p) { $p | Stop-Process -Force; Start-Sleep 5 }; 'after kill: ' + (Get-Service WSLService).Status + ', processes ' + (Get-Process wslservice -EA SilentlyContinue | measure).Count", 150, 1).strip()[:500], True
    if remedy == 'vmcompute':
        return ps("sc.exe stop vmcompute | Out-Null; Start-Sleep 20; 'vmcompute: ' + (Get-Service vmcompute).Status", 90, 1).strip()[:300], True
    if remedy == 'newname':
        out = ps(CTRL + "try { Invoke-RestMethod -Method Post -Uri http://localhost:18481/spike-control/next-session -Headers $h -TimeoutSec 30 } catch { 'ERR ' + $_.Exception.Message }", 60, 1)
        return out.strip()[:300], True
    return 'unknown remedy', False

CLEAN = 'C:\\ProgramData\\DbDataKitSpike\\clean-stop.on'
for i in range(1, reps + 1):
    rec = {'label': label, 'mode': mode, 'rep': i, 'start': time.strftime('%FT%T'), 'remedies': []}
    try:
        if reboot_first:
            rec['reboot_ready_s'] = reboot_and_wait()
            if rec['reboot_ready_s'] is None: raise RuntimeError('service not ready after a restart')
        ps("Remove-Item C:\\ProgramData\\DbDataKitSpike\\sessions-left.json -ErrorAction SilentlyContinue", 60, 1)
        ps(f"if ('{mode}' -eq 'graceful-clean') {{ Set-Content {CLEAN} on }} else {{ Remove-Item {CLEAN} -ErrorAction SilentlyContinue }}", 60, 1)
        task, secs = run_phase('run', f"-Only '{CHECKS}'", 600)
        rec['checks'] = f'{task} in {secs} s'
        if PRE: rec['pre'] = ps(PRE, 180, 1).strip()[:300]
        if IDLE: time.sleep(IDLE)
        before = status(); old = before.get('pid'); rec['session'] = before.get('session')
        rec['before'] = ps("(Get-Process vmwp,wslcsession -ErrorAction SilentlyContinue | % { $_.Name + ':' + $_.Id }) -join ','", 60, 1).strip()
        if mode == 'kill':
            ps(f"Get-Process -Id {old} -ErrorAction SilentlyContinue | Stop-Process -Force", 60, 1)
        else:
            ps("(Invoke-CimMethod -ClassName Win32_Process -MethodName Create -Arguments @{CommandLine='powershell.exe -NoProfile -Command Restart-Service DbDataKitSpike -Force'}).ReturnValue", 60, 1)
        secs, st = wait_ready(90, old)
        rec['restart_to_ready_s'] = secs
        rec['stop_log'] = ps("Get-Content C:\\ProgramData\\DbDataKitSpike\\logs\\service.log | Select-String 'clean stop|did not return' | select -Last 1 | % { $_.Line.Substring(0,[Math]::Min(500,$_.Line.Length)) }", 60, 1).strip()
        if secs is not None:
            rec['outcome'] = 'recovered by itself'
        else:
            rec['service'] = ps("(Get-Service DbDataKitSpike).Status", 60, 1).strip()
            rec['stuck'] = (st.get('starting') or st.get('error') or '')[:200]
            rec['outcome'] = 'stuck'
            for r in remedies:
                out, wait = apply(r, st)
                entry = {'remedy': r, 'result': out}
                if wait:
                    secs, st2 = wait_ready(60, old)
                    entry['ready_after_s'] = secs
                    if secs is not None:
                        entry['recovered'] = True
                        rec['outcome'] = 'recovered by ' + r
                        rec['remedies'].append(entry); break
                    st = st2 or st
                    entry['starting'] = (st.get('starting') or '')[:100]
                rec['remedies'].append(entry)
            rec['state_end'] = ps("(Get-Service WSLService,DbDataKitSpike | % { $_.Name + '=' + $_.Status }) -join ';'; 'vmwp=' + (Get-Process vmwp -ErrorAction SilentlyContinue | Measure-Object).Count; 'wslcsession=' + (Get-Process wslcsession -ErrorAction SilentlyContinue | Measure-Object).Count", 60, 1).strip()
    except Exception as e:
        rec['outcome'] = 'error: ' + str(e)[:200]
    open(f'{OUT}/remedy-{label}.jsonl', 'a').write(json.dumps(rec) + '\n')
    print(i, rec['outcome'], rec.get('restart_to_ready_s'), flush=True)
