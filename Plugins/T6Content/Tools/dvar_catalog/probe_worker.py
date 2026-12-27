# One probe per input line (a hex t6mp address): the function emulated on its own (every callee stubbed); prints
# "<address> <registrations> <stubbed callees, comma separated>". Run as a separate process: a unicorn crash only
# loses the probe in flight (probes.py restarts the worker).
import os
import sys

sys.path.insert(0, os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
from dvar_catalog import t6mp_emu, t6mp_image  # noqa: E402

t6mp_image.load(sys.argv[1])
for line in sys.stdin:
    a = int(line, 16)
    ev = t6mp_emu.emulate(a, max_blocks=20000)
    regs = sum(1 for e in ev if e[0] in ('REG', 'INLINEREG'))
    callees = list(dict.fromkeys('%x' % e[1] for e in ev if e[0] == 'EXT'))
    sys.stdout.write('%x %d %s\n' % (a, regs, ','.join(callees)))
    sys.stdout.flush()
