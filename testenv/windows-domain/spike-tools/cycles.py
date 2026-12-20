# usage: cycles.py <label> <variant A|B|C|D> <cycles> <runs> [--heavy MB] [--reboot-each-run]
# The standard scenario on srv1: the service's session with its two containers, a request through each, a graceful restart of the service
# (its stop is the variant's), and again, <cycles> times. A run ends at the first cycle whose new process is not ready within 300 s (a stuck
# session) and srv1 is restarted before the next run. One line per run in cycles-<label>.jsonl in $SPIKE_BENCH_OUT, with each cycle's start and
# stop times from the service's log and every error with its HRESULT and message.
#   A  today's stop: the session released, not ended (no switch file)
#   B  the clean order on threads with time limits (clean-stop.on)
#   C  the owner's straight-line stop, no thread, no abandoned call (linear-stop.on)
#   D  C, with the front's connections to the published ports closed first (linear-stop.on, drain-front.on)
# --heavy MB: before each stop, a download of MB mebibytes through the front and one straight from the published port (the S15/S17 workload).
import json, os, re, sys, time, winrm, concurrent.futures

SECRETS = open(os.path.join(os.environ.get('LAB_DIR', os.path.expanduser('~/.local/share/dbdatakit-lab')), 'secrets.yml')).read()
ADMIN = re.search(r'^lab_admin_password:\s*"?([^"\n]+)"?', SECRETS, re.M).group(1)
IP = os.environ.get('SPIKE_HOST', '192.168.150.20')
OUT = os.environ.get('SPIKE_BENCH_OUT', os.getcwd())
label, variant, cycles, runs = sys.argv[1], sys.argv[2], int(sys.argv[3]), int(sys.argv[4])
heavy = int(sys.argv[sys.argv.index('--heavy') + 1]) if '--heavy' in sys.argv else 0
POOL = concurrent.futures.ThreadPoolExecutor(max_workers=8)
D = 'C:\\ProgramData\\DbDataKitSpike\\'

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

def set_variant():
    sw = {'A': [], 'B': ['clean-stop.on'], 'C': ['linear-stop.on'], 'D': ['linear-stop.on', 'drain-front.on']}[variant]
    ps("foreach ($f in 'clean-stop.on','linear-stop.on','drain-front.on') { Remove-Item %s$f -EA SilentlyContinue }; " % D + ''.join("Set-Content %s%s on; " % (D, f) for f in sw), 60)

def requests():
    code = "$r=@(); foreach ($u in 'http://localhost:18480/svc-a/health','http://127.0.0.1:18493/health') { try { $r += (Invoke-WebRequest $u -UseBasicParsing -TimeoutSec 30).StatusCode } catch { $r += $_.Exception.Message } }; "
    if heavy:
        code += "foreach ($u in 'http://localhost:18480/svc-a/bytes?mb=%d','http://127.0.0.1:18490/bytes?mb=%d') { try { $s=[Diagnostics.Stopwatch]::StartNew(); Invoke-WebRequest $u -UseBasicParsing -TimeoutSec 280 -OutFile C:\\lab\\big.bin; $r += ('' + $s.ElapsedMilliseconds + ' ms') } catch { $r += $_.Exception.Message } }; Remove-Item C:\\lab\\big.bin -EA SilentlyContinue; " % (heavy, heavy)
    return ps(code + "$r -join ','", 320, 1).strip()[:300]

LOG = "Get-Content %slogs\\service.log -Tail 120 | Select-String \"session started|Connections into|linear stop|clean stop|did not start|did not return|Dispose returned\" | select -Last 4 | %% { $_.Line.Substring(0,[Math]::Min(1200,$_.Line.Length)) }" % D

for run in range(1, runs + 1):
    rec = {'label': label, 'variant': variant, 'heavy_mb': heavy, 'run': run, 'start': time.strftime('%FT%T'), 'cycles': []}
    if not reboot(): rec['outcome'] = 'srv1 did not come back'; open(f'{OUT}/cycles-{label}.jsonl', 'a').write(json.dumps(rec) + '\n'); continue
    set_variant()
    st = wait_ready(120); rec['outcome'] = 'completed'
    ps("Restart-Service DbDataKitSpike -Force", 100, 1) if False else None
    for c in range(1, cycles + 1):
        cyc = {'cycle': c}
        st = wait_ready(300)
        if not st: rec['outcome'] = f'stuck at cycle {c}'; cyc['stuck'] = status().get('starting', '')[:300]; rec['cycles'].append(cyc); break
        cyc['requests'] = requests()
        old = st.get('pid'); t0 = time.time()
        ps("(Invoke-CimMethod -ClassName Win32_Process -MethodName Create -Arguments @{CommandLine='powershell.exe -NoProfile -Command Restart-Service DbDataKitSpike -Force'}).ReturnValue", 60, 1)
        new = wait_ready(300, old)
        cyc['restart_s'] = round(time.time() - t0, 1)
        cyc['log'] = ps(LOG, 60, 1).strip()[:2500]
        if not new: rec['outcome'] = f'stuck at cycle {c}'; cyc['stuck'] = (status().get('starting') or '')[:300]; rec['cycles'].append(cyc); break
        rec['cycles'].append(cyc)
    rec['cycles_done'] = sum(1 for x in rec['cycles'] if 'stuck' not in x)
    open(f'{OUT}/cycles-{label}.jsonl', 'a').write(json.dumps(rec) + '\n')
    print(run, rec['outcome'], rec['cycles_done'], flush=True)
