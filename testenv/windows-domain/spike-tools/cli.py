# usage: cli.py <label> <reps> <count> [<count> ...]   (the number of concurrent curl.exe downloads; 0 for the control), or COUNT:LIMIT[:load] (terminate's limit in seconds; :load loads the image in the attempt)
# Runs cli-recipe.ps1 (wslc's own command line, a container with published ports, traffic from this machine, `wslc system session terminate` with a
# 180 s limit) once per piece and repetition, restarting srv1 before each. cli-recipe.ps1 must be on srv1 as C:\lab\cli-recipe.ps1 (copy it there first).
# Each attempt's whole output goes to cli-<label>.jsonl in $SPIKE_BENCH_OUT.
import json, os, re, sys, time, winrm

SECRETS = open(os.path.join(os.environ.get('LAB_DIR', os.path.expanduser('~/.local/share/dbdatakit-lab')), 'secrets.yml')).read()
ADMIN = re.search(r'^lab_admin_password:\s*"?([^"\n]+)"?', SECRETS, re.M).group(1)
IP = os.environ.get('SPIKE_HOST', '192.168.150.20')
OUT = os.environ.get('SPIKE_BENCH_OUT', os.getcwd())
label, reps, pieces = sys.argv[1], int(sys.argv[2]), sys.argv[3:]
BOOT = "(Get-CimInstance Win32_OperatingSystem).LastBootUpTime.ToUniversalTime().ToString('o')"

def ps(code, timeout=120):
    try:
        return winrm.Session('http://%s:5985/wsman' % IP, auth=('Administrator', ADMIN), transport='ntlm', operation_timeout_sec=30, read_timeout_sec=timeout).run_ps(code).std_out.decode('utf-8', 'replace')
    except Exception as e:
        return 'ERROR ' + (type(e).__name__ + ' ' + str(e))[:150]

def reboot():
    def stamp():
        m = re.search(r'\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d', ps(BOOT, 60))
        return m.group(0) if m else None
    old = stamp()
    try: winrm.Session('http://%s:5985/wsman' % IP, auth=('Administrator', ADMIN), transport='ntlm').run_cmd('shutdown', ['/r', '/t', '3', '/f'])
    except Exception: pass
    time.sleep(60)
    t0 = time.time()
    while time.time() - t0 < 480:
        out = stamp()
        if out and out != old: time.sleep(30); return True
        time.sleep(10)
    return False

for piece in pieces:
    for rep in range(1, reps + 1):
        rec = {'label': label, 'piece': piece, 'rep': rep, 'start': time.strftime('%FT%T')}
        if not reboot(): rec['output'] = 'srv1 did not come back'
        else:
            # COUNT[:LIMIT[:load|sync|images|settleN ...]]
            parts = piece.split(':')
            extra = ''.join(' -Sync' if x == 'sync' else ' -ImagesAfter' if x == 'images' else ' -Settle ' + x[6:] if x.startswith('settle') else ' -Load' if x == 'load' else '' for x in parts[2:])
            rec['output'] = ps("& C:\\lab\\cli-recipe.ps1 -Count %s -Limit %s%s 2>&1 | Out-String" % (parts[0], (parts + ['180'])[1], extra), 1500)
        rec['hung'] = 'TIMEOUT' in rec['output'].split('terminate:')[-1][:60]
        open(f'{OUT}/cli-{label}.jsonl', 'a').write(json.dumps(rec) + '\n')
        print(piece, rep, 'HUNG' if rec['hung'] else 'ok', flush=True)
