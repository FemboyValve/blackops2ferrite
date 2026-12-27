"""Unchanged client453300/5a8950/470cc0 and actual CRT rand.

Only Windows GetLastError/SetLastError/TlsGetValue/FlsGetValue imports are
supplied by scratch machine-code OS shims. No selector/context/RNG instruction
or call is intercepted. OS TLS supplies a real retained CRT data record.
"""
import sys,struct
from pathlib import Path
sys.path.insert(0,str(Path(__file__).resolve().parent.parent/'ViewOracle'))
from t6mp_image import T6mpImage
t=T6mpImage()
ptd=t.alloc(0x214)
def stub(code):
    p=t.alloc(len(code)); t.write(p,code); return p
get_ptd=stub(b'\xb8'+struct.pack('<I',ptd)+b'\xc2\x04\x00')
get_callback=stub(b'\xb8'+struct.pack('<I',get_ptd)+b'\xc2\x04\x00')
t.w32(0xb7012c,stub(b'\x31\xc0\xc3'))
t.w32(0xb70158,stub(b'\xc2\x04\x00'))
t.w32(0xb70308,get_callback)
dvar=t.alloc(0x60);t.w32(dvar+0x10,6);t.w32(0x2562bc0,dvar)
driver=t.alloc(68);contexts=t.alloc(72)
t.w32(driver+36,2);t.w32(driver+40,contexts)
t.w32(contexts,0x1111);t.w32(contexts+36,0x2222);t.w32(0x2e3d8a4,driver)
alias_list=t.alloc(20);rows=t.alloc(65*96)
t.w32(alias_list+8,rows)
groups=0
def run(name,count,seed,flags=0,sequence=-1,handle=1022,filters=(),entity=(0,0),glob=(0,0),crt=1,object_id=1022):
    global groups
    t.write(rows,bytes(65*96));t.w32(alias_list+12,count);t.w32(alias_list+16,sequence)
    for i in range(count):t.w32(rows+i*96+24,flags)
    for i,kind,value in filters:t.w32(rows+i*96+36,kind);t.w32(rows+i*96+40,value)
    t.w32(0x2e3db08,seed);t.w32(ptd+0x14,crt)
    for i,v in enumerate(glob):t.w32(0x2e4c880+i*4,v)
    if handle&0xfff<0x700:
        t.write(0x2e7e078+(handle&0xfff)*64,bytes(64))
        for i,v in enumerate(entity):t.w32(0x2e7e078+(handle&0xfff)*64+i*4,v)
    result=t.call(0x453300,[alias_list,object_id,handle])
    index=(result-rows)//96 if result else -1
    out=(index,t.r32(alias_list+16),t.r32(0x2e3db08),t.r32(ptd+0x14))
    print(name,'listAddress=%08x'%alias_list,'out=',out,'PASS')
    groups+=1
    return out
assert run('empty',0,1)==(-1,0xffffffff,1,1)
assert run('singleton',1,1,sequence=17)==(0,17,1,1)
assert run('no-context-match',3,1,filters=[(i,0x1111,7) for i in range(3)])[0]==-1
assert run('entity-second-context',3,1,filters=[(i,0x2222,i+1) for i in range(3)],entity=(99,2))[0]==1
assert run('global-second-context',3,1,filters=[(i,0x2222,i+1) for i in range(3)],glob=(99,3),handle=0xfff)[0]==2
assert run('unknown-context-zero-global',3,1,filters=[(i,0x9999,i+1) for i in range(3)],handle=0xfff)[0]==-1
for seed in [1,17,0xffffffff,0x80000000]:
    actual=run('seeded-'+str(seed),4,seed)
    next_seed=(seed*0x41c64e6d+0x3039)&0xffffffff
    signed=next_seed if next_seed<0x80000000 else next_seed-0x100000000
    random=(((signed+(0xffff if signed<0 else 0))>>16)&0x7fff)
    assert actual[:3]==(random%4,random%4,next_seed)
for count in [2,3,64,65]:
    actual=run('actual-CRT-'+str(count),count,0,sequence=2)
    last=2;current=1;attempts=0
    while True:
        current=(current*0x343fd+0x269ec3)&0xffffffff;index=(current>>16&0x7fff)%min(count,64);attempts+=1
        if count<=2 or index!=last or attempts>=100:break
    assert actual==(index,index,0,current)
actual=run('list-address-deterministic',4,17,flags=0x80000000,object_id=7)
seed=((alias_list+7)*0x41c64e6d+0x3039)&0xffffffff
signed=seed if seed<0x80000000 else seed-0x100000000
expected=(((signed+(0xffff if signed<0 else 0))>>16)&0x7fff)%4
assert actual==(expected,expected,17,1)
print('actual alias selection:',groups,'groups PASS; selector/context/CRT/LCG unchanged')
