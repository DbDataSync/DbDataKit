# usage: recipes.py <label> <reps> <recipe> [<recipe> ...]   (a recipe is NAME[/VARIANT] with VARIANT A, B, C or D (the stop; A when left out), where NAME is `load` (the SDK loads C:\\lab\\python.tar into the session) or a piece name of `dbdatakit-spike client piece`, NAME@COUNT for its --count, or NAME+hold for a client that stays connected)
# For each recipe and repetition: restart srv1, wait for the service's session, run the one piece of S15/S17 traffic alone, record the TCP connections
# on the published ports and the front's ports, then end the service the way spike's variant A does (Restart-Service, the session released, no stop
# switch) and wait up to 120 s for the new process's session. One line per attempt in recipes-<label>.jsonl in $SPIKE_BENCH_OUT: `stuck` is true when
# the session did not come back, with the new process's error (HRESULT and message). A control recipe is `none` (no traffic).
import json, os, re, sys, time, winrm, concurrent.futures

SECRETS = open(os.path.join(os.environ.get('LAB_DIR', os.path.expanduser('~/.local/share/dbdatakit-lab')), 'secrets.yml')).read()
ADMIN = re.search(r'^lab_admin_password:\s*"?([^"\n]+)"?', SECRETS, re.M).group(1)
IP = os.environ.get('SPIKE_HOST', '192.168.150.20')
OUT = os.environ.get('SPIKE_BENCH_OUT', os.getcwd())
label, reps, recipes = sys.argv[1], int(sys.argv[2]), sys.argv[3:]
POOL = concurrent.futures.ThreadPoolExecutor(max_workers=8)
D = 'C:\\ProgramData\\DbDataKitSpike\\'
EXE = D + 'program\\dbdatakit-spike.exe'

def _run(code, timeout):
    return winrm.Session('http://%s:5985/wsman' % IP, auth=('Administrator', ADMIN), transport='ntlm', operation_timeout_sec=30, read_timeout_sec=timeout).run_ps(code).std_out.decode('utf-8', 'replace')

def ps(code, timeout=120, tries=2):
    err = ''
    for _ in range(tries):
        try: return POOL.submit(_run, code, timeout).result(timeout + 20)
        except Exception as e: err = (type(e).__name__ + ' ' + str(e))[:120]; time.sleep(5)
    return 'ERROR ' + err

CTRL = "$t=(Get-Content %scontrol.token).Trim(); $h=@{'X-Spike-Token'=$t}; " % D
def status():
    out = ps(CTRL + "try { Invoke-RestMethod -Uri http://localhost:18481/spike-control/status -Headers $h -TimeoutSec 15 | ConvertTo-Json -Compress } catch { 'ERR ' + $_.Exception.Message }", 60, 1)
    try: return json.loads(out[out.index('{'):].strip())
    except Exception: return {}

def wait_ready(limit, not_pid=None):
    t0 = time.time()
    while time.time() - t0 < limit:
        st = status()
        if st.get('ready') and (not_pid is None or st.get('pid') != not_pid): return st
        time.sleep(3)
    return None

BOOT = "(Get-CimInstance Win32_OperatingSystem).LastBootUpTime.ToUniversalTime().ToString('o')"
def reboot():
    old = ps(BOOT, 60).strip()[:19]
    try: winrm.Session('http://%s:5985/wsman' % IP, auth=('Administrator', ADMIN), transport='ntlm').run_cmd('shutdown', ['/r', '/t', '3', '/f'])
    except Exception: pass
    time.sleep(45)
    t0 = time.time()
    while time.time() - t0 < 480:
        out = ps(BOOT, 30, 1).strip()[:19]
        if out and out != old and wait_ready(5): return True
        time.sleep(10)
    return False

CONN = "(Get-NetTCPConnection -ErrorAction SilentlyContinue | ? { $_.LocalPort -in 18480,18443,18490,18491,18492,18493 -or $_.RemotePort -in 18480,18443,18490,18491,18492,18493 } | Group-Object State | % { $_.Name + '=' + $_.Count }) -join ','"

for recipe in recipes:
    for rep in range(1, reps + 1):
        rec = {'label': label, 'recipe': recipe, 'rep': rep, 'start': time.strftime('%FT%T')}
        if not reboot(): rec['outcome'] = 'srv1 did not come back'; open(f'{OUT}/recipes-{label}.jsonl', 'a').write(json.dumps(rec) + '\n'); continue
        recipe_name, _, variant = recipe.partition('/')
        sw = {'A': [], 'B': ['clean-stop.on'], 'C': ['linear-stop.on'], 'D': ['linear-stop.on', 'drain-front.on']}[variant or 'A']
        rec['variant'] = variant or 'A'
        ps("foreach ($f in 'clean-stop.on','linear-stop.on','drain-front.on') { Remove-Item %s$f -EA SilentlyContinue }; " % D + ''.join("Set-Content %s%s on; " % (D, f) for f in sw), 60)
        st = wait_ready(120); old = st.get('pid') if st else None
        name, _, hold = recipe_name.partition('+')
        name, _, count = name.partition('@')
        extra = (' --count ' + count) if count else ''
        t0 = time.time()
        if name == 'load':
            rec['piece'] = ps(CTRL + "try { Invoke-RestMethod -Method Post -Uri http://localhost:18481/spike-control/load-image -Headers $h -Body 'C:\\lab\\python.tar' -TimeoutSec 280 } catch { 'ERR ' + $_.Exception.Message }", 300, 1).strip()[:300]
        elif name != 'none':
            if hold:
                ps("(Invoke-CimMethod -ClassName Win32_Process -MethodName Create -Arguments @{CommandLine='%s client piece --name %s%s --hold 240'}).ReturnValue" % (EXE, name, extra), 60, 1)
                time.sleep(25)
            else:
                rec['piece'] = ps("& '%s' client piece --name %s%s 2>&1 | Out-String" % (EXE, name, extra), 330, 1).strip()[:300]
        rec['piece_s'] = round(time.time() - t0, 1)
        rec['connections'] = ps(CONN, 60, 1).strip()
        ps("(Invoke-CimMethod -ClassName Win32_Process -MethodName Create -Arguments @{CommandLine='powershell.exe -NoProfile -Command Restart-Service DbDataKitSpike -Force'}).ReturnValue", 60, 1)
        new = wait_ready(120, old)
        if new: rec['stuck'] = False
        else:
            rec['stuck'] = True; rec['error'] = (status().get('starting') or '')[:300]
        rec['log'] = ps("Get-Content %slogs\\service.log -Tail 60 | Select-String 'did not return|did not start|Dispose|linear stop|clean stop' | select -Last 2 | %% { $_.Line.Substring(0,[Math]::Min(900,$_.Line.Length)) }" % D, 60, 1).strip()[:1800]
        rec['conn_at_stop'] = ps("Get-Content %slogs\\service.log | Select-String 'Connections into the session' | select -Last 1 | %% { $_.Line.Substring(0,[Math]::Min(300,$_.Line.Length)) }" % D, 60, 1).strip()[:300]
        rec['stop_line'] = ps("Get-Content %slogs\\service.log | Select-String 'linear stop|clean stop|did not return|Dispose returned' | select -Last 1 | %% { $_.Line.Substring(0,[Math]::Min(900,$_.Line.Length)) }" % D, 60, 1).strip()[:900]
        open(f'{OUT}/recipes-{label}.jsonl', 'a').write(json.dumps(rec) + '\n')
        print(recipe, rep, 'STUCK' if rec['stuck'] else 'ok', flush=True)
