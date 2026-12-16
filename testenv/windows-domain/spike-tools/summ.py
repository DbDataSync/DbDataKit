# Prints the key measurements of each repetition in bench-<label>.jsonl (the file bench.py writes in $SPIKE_BENCH_OUT, default: the current folder).
#   summ.py <label>
import os
import json, re, sys
label = sys.argv[1]
for l in open(os.path.join(os.environ.get('SPIKE_BENCH_OUT', os.getcwd()), f'bench-{label}.jsonl')):
    r = json.loads(l)
    recs = r.get('records', '')
    parts = re.split(r'#### (\S+)\r?\n', recs)
    out = []
    for i in range(1, len(parts), 2):
        try:
            txt = parts[i+1]; d = json.loads(txt[:txt.rindex('}')+1])
        except Exception: continue
        m = d.get('measurements', {}); keep = {}
        for k, v in m.items():
            if re.search(r'ended|how the end|start ms|generation|survived|hog|outlived|answer each|VM memory MB|ready|failed|passed|session end|Terminate|first start|wait|COM|returned', k, re.I):
                keep[k[:46]] = str(v)[:70]
        out.append((parts[i], d['status'], keep))
    print(f"--- {r['check']} rep {r['rep']} {r['outcome']} task_s={r.get('task_s')}")
    for name, st, keep in out:
        print('  ', name, st)
        for k, v in list(keep.items())[:9]: print('      ', k, '=>', v)
