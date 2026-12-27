"""Execute paired retail launch queue/update, RNG and physical force accumulation.

Only SL_FindString's external string ownership boundary is supplied. No ragdoll,
physics, random-number or force instructions are replaced. Running-state cases
isolate delivery; the creation/state-transition lifecycle requires separate proof.
"""
import base64, json, os, struct, sys
sys.path.insert(0, os.path.join(os.path.dirname(__file__), '..', 'ViewOracle'))
from t6mp_image import T6mpImage
from unicorn import UC_HOOK_CODE
from unicorn.x86_const import UC_X86_REG_EAX, UC_X86_REG_EIP, UC_X86_REG_ESP

t = T6mpImage()
body = t.alloc(0xdac)
force = t.alloc(12)
out_name = t.alloc(4)
physical = [t.alloc(0x200) for _ in range(14)]
handles = [t.alloc(4) for _ in physical]
strings = {}

def hook(uc, address, size, data):
    if address != 0x576560:  # SL_FindString only; real hit-location switch stays intact.
        return
    sp = uc.reg_read(UC_X86_REG_ESP)
    p = t.r32(sp + 4)
    name = bytearray()
    while t.read(p, 1) != b'\0':
        name += t.read(p, 1)
        p += 1
    token = strings.setdefault(name.decode('ascii'), len(strings) + 100)
    uc.reg_write(UC_X86_REG_EAX, token)
    uc.reg_write(UC_X86_REG_EIP, t.r32(sp))
    uc.reg_write(UC_X86_REG_ESP, sp + 4)

t.uc.hook_add(UC_HOOK_CODE, hook)
t.write(0x11c7840, b'\x01')  # actual clientUIActives[0].flags
dvar = t.fake_dvar(2, .5)
t.w32(0x2c12a28, dvar)
definition = 0x2c12a58 + 0xf08
names = []
for hit in range(21):
    t.call(0x6a6520, [hit, out_name])
    names.append(t.r32(out_name))

rows = []
for bones in (0, 1, 14):
    for hit in (0, 1, 7, 20, 255):
        for requested in (0, 1, 2, 3):
            t.write(body, bytes(0xdac))
            t.w32(body + 4, 1)
            t.w32(body + 0x24, 4)  # BS_RUNNING
            t.w32(body + 0x38, bones)
            t.w32(definition + 4, bones)
            for i, (p, h) in enumerate(zip(physical, handles)):
                t.write(p, bytes(0x200))
                t.wf(p + 0x60, 10 + i, -4 + i, .25 + i)
                t.wf(p + 0xd0, .125, -.25, .5)
                t.wf(p + 0xe0, 1, 2, 3)
                t.w32(h, p)
                # Include an absent physical body; it consumes no random values.
                t.w32(body + 0x44 + i * 0x1c, 0 if i == 5 else h)
                t.w32(definition + 0x34 + i * 0x50, names[hit] if 0 < hit < 21 and i % 2 == 0 else 999)
            t.w32(0xd631f8, 0x12345678)
            for request in range(requested):
                t.wf(force, 2 + request, -3.25, .125)
                t.call(0x5af250, [0, body, force, hit])
            queued = t.read(body, 0xdac)
            assert t.r32(body + 0x9dc) == min(requested, 2)
            t.call(0x69dce0, [body])
            assert t.r32(body + 0x9dc) == 0
            rows.append(dict(bones=bones, hit=hit, requested=requested,
                queued=base64.b64encode(queued).decode(),
                body=base64.b64encode(t.read(body, 0xdac)).decode(),
                physical=[base64.b64encode(t.read(p, 0x200)).decode() for p in physical],
                random=t.r32(0xd631f8)))
with open(sys.argv[1], 'w') as output:
    json.dump(dict(cases=rows, hitLocationTokens=names, strings=strings,
        addresses=dict(launch='005af250', update='0069dce0', random='006d2690',
            force='00704140', hitLocation='006a6520')), output, separators=(',', ':'))
print('Unchanged client launch/update, original RNG and force accumulation:', len(rows), 'complete transactions PASS')
