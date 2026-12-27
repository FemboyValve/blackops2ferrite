"""Print the recovered pseudo-C of functions by name from the BlackOps2 reconstruction.
  python src.py Name [Name ...]"""
import re, glob, sys, os
ROOT = os.environ.get('BO2_SRC', r'E:\GitHub\BlackOps2')
files = glob.glob(ROOT + '/Engine/src/CIL_library/*.cpp') + glob.glob(ROOT + '/Game/**/*.cpp', recursive=True)
hdr = re.compile(r'^// ===== ([0-9a-f]{8}): (\S+) \[')
defs = {}
for f in files:
    try:
        lines = open(f, encoding='utf-8', errors='replace').read().split('\n')
    except OSError:
        continue
    cur = None
    for i, l in enumerate(lines):
        m = hdr.match(l)
        if m:
            if cur:
                defs.setdefault(cur[1], (cur[0], cur[2], cur[3], i))
            cur = (m.group(1), m.group(2), f, i)
    if cur:
        defs.setdefault(cur[1], (cur[0], cur[2], cur[3], len(lines)))
for n in sys.argv[1:]:
    if n not in defs:
        print('// not found', n); continue
    addr, f, a, b = defs[n]
    lines = open(f, encoding='utf-8', errors='replace').read().split('\n')[a:b]
    # strip blank runs
    out = []
    for l in lines:
        if l.strip() == '' and out and out[-1].strip() == '':
            continue
        out.append(l)
    print('\n'.join(out))
