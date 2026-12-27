"""Execute unmodified paired-client shield encoding and broadcast bytecode.

Only real external DObj matrix, dvar getter, and temp-entity allocation boundaries
are supplied. Matrix inverse, quantization and DirToByte execute retail bytes.
"""
import hashlib, json, os, struct, sys
sys.path.insert(0, os.path.join(os.path.dirname(__file__), '..', 'ViewOracle'))
from t6mp_image import T6mpImage, T6MP
from unicorn import UC_HOOK_CODE
from unicorn.x86_const import UC_X86_REG_EAX, UC_X86_REG_EIP, UC_X86_REG_ESP

t = T6mpImage()
hit, start, temp = t.alloc(12), t.alloc(12), t.alloc(0x31c)
width, height = t.alloc(0x60), t.alloc(0x60)
t.w32(0x324f968, width); t.w32(0x324f954, height)
matrix = [1,0,0,0,1,0,0,0,1,10,20,30]
available = True
ranges = [-14,14,-25,20]
events = []

def hook(uc, address, size, user):
    if address not in (0x4755a0, 0x491d50, 0x6e8150): return
    sp = uc.reg_read(UC_X86_REG_ESP)
    if address == 0x4755a0:
        t.wf(t.r32(sp+8), *matrix)
        uc.reg_write(UC_X86_REG_EAX, int(available))
    elif address == 0x491d50:
        values = ranges[:2] if t.r32(sp+4) == width else ranges[2:]
        t.wf(t.r32(sp+8), *values)
    else:
        t.write(temp, bytes(0x31c))
        events.append(t.r32(sp+8))
        uc.reg_write(UC_X86_REG_EAX, temp)
    uc.reg_write(UC_X86_REG_EIP, t.r32(sp))
    uc.reg_write(UC_X86_REG_ESP, sp+4)

t.uc.hook_add(UC_HOOK_CODE, hook)
fixtures = []
for matrix in ([1,0,0,0,1,0,0,0,1,10,20,30],
               [0,1,0,-1,0,0,0,0,1,-100,20,-10],
               [2,0,0,.25,3,0,.5,.75,4,10,-20,50]):
    for y,z in [(-100,-100),(-14,-25),(-12.25,-23.5),(0,0),(14,20),(100,100)]:
        for front in [-1,0,1]:
            h = [matrix[9]+matrix[3]*y+matrix[6]*z,
                 matrix[10]+matrix[4]*y+matrix[7]*z,
                 matrix[11]+matrix[5]*y+matrix[8]*z]
            s = [matrix[9]+matrix[0]*front, matrix[10]+matrix[1]*front, matrix[11]+matrix[2]*front]
            t.wf(hit,*h); t.wf(start,*s)
            result = t.call(0x81b4a0, regs={'eax':0,'edi':hit,'esi':start}) & 255
            fixtures.append({'matrix':matrix[:], 'hit':h, 'start':s, 'ranges':ranges[:], 'expected':result})
available = False
assert (t.call(0x81b4a0, regs={'eax':0,'edi':hit,'esi':start}) & 255) == 0

broadcasts = []
for victim, number, has_client in [(0,0,True),(1,17,True),(2,31,True),(3,0,False),(1022,0,False),(1023,0,False)]:
    client = t.alloc(0x6000) if has_client else 0
    t.w32(0x21ef7c0 + victim*0x31c + 0x154, client)
    if client: t.w32(client+0x1a0,number)
    normal = t.alloc(12); t.wf(normal,0,0,1)
    events.clear()
    t.call(0x81b780,[normal,0xfff00000,0x12345678,9],regs={'eax':hit,'ecx':victim})
    assert events == [0x3f]
    fields = {'event':events[:], 'weapon':t.r32(temp+0xe4), 'parm':t.r32(temp+0xd4),
              'surface':t.read(temp+0xf2,1)[0], 'other':int.from_bytes(t.read(temp+0xde,2),'little'),
              'ground':int.from_bytes(t.read(temp+0xda,2),'little'), 'mask':t.r32(temp+0xbc)}
    events.clear()
    t.call(0x81b820,[0x12345678,9,victim],regs={'eax':hit,'esi':start})
    fields['victimEvents'] = events[:]
    if events:
        fields['victimMask'] = t.r32(temp+0xbc)
        fields['victimClient'] = t.read(temp+0xf3,1)[0]
        fields['victimParm'] = t.r32(temp+0xd4)
    broadcasts.append({'victim':victim,'clientNum':number,'hasClient':has_client,'expected':fields})

output = sys.argv[1] if len(sys.argv)>1 else os.path.join(os.path.dirname(__file__),'Data','shield_hit_client.json')
os.makedirs(os.path.dirname(os.path.abspath(output)),exist_ok=True)
with open(output,'w') as f: json.dump({'imageSha256':hashlib.sha256(open(T6MP,'rb').read()).hexdigest(),'encoding':fixtures,'broadcasts':broadcasts},f,indent=2)
print('PASS:',len(fixtures),'encoding cases,',len(broadcasts),'broadcast cases, missing-tag branch; original paired-client bytes')
