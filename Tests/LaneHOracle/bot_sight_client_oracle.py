"""Unchanged t6mp Bot_SightCheck004431c0 / Target_GetTargetIndex006ac1c0.
Native caller bodies and context constructors execute unchanged. External smoke,
point collision and locational collision are intercepted ONLY at their native CALL
instructions, with explicit controlled results; no image bytes are patched.
The smoke return shim is scratch x87 FLD/RET. Target lookup executes unchanged
against the controlled real 32-entry global. This proves admission/order/context
contracts, not collision geometry, smoke production, DObj pose or live combat.
Retail leaves cached hitNum uninitialized: every controlled point boundary
explicitly supplies its hit output. The managed caller initializes it to zero,
matching the recovered source's documented frame-layout divergence.
"""
import os, sys, struct
sys.path.insert(0, os.path.join(os.path.dirname(__file__), '..', 'ViewOracle'))
from t6mp_image import T6mpImage
from unicorn import UC_HOOK_CODE
from unicorn.x86_const import UC_X86_REG_ESP, UC_X86_REG_EIP, UC_X86_REG_EAX

t=T6mpImage()
start=t.alloc(12); end=t.alloc(12); value=t.alloc(4); shim=t.alloc(16)
t.write(shim,b'\xd9\x05'+struct.pack('<I',value)+b'\xc3')
clients=t.alloc(0x4e180*2); t.w32(0x291c0c0,clients)
enemy=0x21ef7c0+0x31c; t.w32(enemy,1)
case=None; events=[]
def hook(uc,address,size,user):
    global case
    sp=uc.reg_read(UC_X86_REG_ESP)
    if address==0x4431d4:
        assert t.read(address,5)==b'\xe8\x57\x35\x02\x00'
        events.append('smoke');t.wf(value,case[0])
        t.w32(sp-4,address+5);uc.reg_write(UC_X86_REG_ESP,sp-4);uc.reg_write(UC_X86_REG_EIP,shim)
    elif address==0x443224:
        events.append('point'); context=t.r32(sp+12)
        assert t.r32(context)==0x810001
        assert [t.r32(context+x) for x in (0x10,0x14,0x18,0x1c)]==[0,1,1,1]
        assert t.r32(context+0x20)==0
        t.w32(t.r32(sp),case[2]);uc.reg_write(UC_X86_REG_EAX,case[1]);uc.reg_write(UC_X86_REG_EIP,address+5)
    elif address==0x58fca0:
        context=t.r32(sp+12); ignore=t.r32(context+0xc)
        assert t.r32(context)==0x280e823 and t.r32(context+0x20)==0xd4cff4
        assert [t.r32(ignore),t.r32(ignore+4)]==[0,5]
        assert t.read(ignore+8,4)==bytes([1,0,1,0]), t.read(ignore+8,4)
        events.append('allowChildren')
        uc.reg_write(UC_X86_REG_EIP,address+5)
    elif address==0x44326b:
        events.append('target') # real target lookup runs
    elif address==0x44328a:
        events.append('locational'); trace=t.r32(sp)
        assert t.r32(sp+12)==0 and t.r32(sp+16)==0x280e823 and t.r32(sp+20)==0xd4cff4
        # Actual following reads: trace+0x10 fraction, +0x1c hitType, +0x20 hitId.
        t.wf(trace+0x10,case[5]);t.w32(trace+0x1c,case[6]);t.write(trace+0x20,struct.pack('<H',case[7]))
        uc.reg_write(UC_X86_REG_EIP,address+5)
t.uc.hook_add(UC_HOOK_CODE,hook)
# visibility, native point status(0 clear), hit output, client pointer, testclient,
# locational fraction/type/id, registered slot, expected bool, expected calls
cases=[
 (0.19,0,0,1,0,1,0,0,-1,False,['smoke']),
 (0.2,0,0,1,0,1,0,0,-1,True,['smoke','point','locational']),
 (1,1,7,1,0,1,0,0,-1,False,['smoke','point']),
 (1,1,0,1,0,1,0,0,-1,True,['smoke','point']),
 (1,0,0,1,1,0.3,1,1,-1,True,['smoke','point','target']),
 (1,0,0,0,0,0.3,1,1,-1,True,['smoke','point','target']),
 (1,0,0,1,1,0.3,1,1,31,True,['smoke','point','target','locational']),
 (1,0,5,1,1,0.3,1,1,7,True,['smoke','point','target','locational']),
 (1,0,5,1,1,0.3,0,1,7,False,['smoke','point','target','locational']),
 (1,0,0,1,0,0.3,1,9,-1,True,['smoke','point','locational']),
]
for case in cases:
    events.clear(); t.write(0x2479b58,bytes(0x380))
    t.w32(enemy+0x154,case[3]);t.w32(clients+0x4e180+0x4028c,case[4])
    if case[8]>=0:t.w32(0x2479b58+case[8]*28,enemy)
    result=t.call(0x4431c0,[start,end,0,1]) & 0xff
    assert bool(result)==case[9],(case,result)
    assert events==case[10],(case,events)
    assert t.call(0x6ac1c0,[enemy])==(case[8] if case[8]>=0 else 32)
t.w32(0x28efd9c,0x31c);t.w32(0x28efd98,0x21ef7c0)
t.write(0x21ef7c0+0x14c,struct.pack('<H',6))
trace=t.alloc(64);events.clear()
t.call(0x58fc10,[trace,start,end,0,0x280e823,0xd4cff4])
assert events==['allowChildren']
print('unchanged client bot sight: 10 boundary fixtures + 10 real target lookups + AllowChildren context PASS; geometry/combat untested')
