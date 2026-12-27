"""Complete unchanged t6mp direct destructible damage / recursive piece transactions.

Only external event allocation, model rebuilding and script/notify boundaries
are intercepted. Original piece selection, stage arithmetic, recursion, state
packing and trajectory launch execute without interior replacements.
"""
import base64, json, os, struct, sys
sys.path.insert(0, os.path.join(os.path.dirname(__file__), '..', 'ViewOracle'))
from t6mp_image import T6mpImage, HEAP
from unicorn import UC_HOOK_CODE
from unicorn.x86_const import UC_X86_REG_ESP, UC_X86_REG_EIP, UC_X86_REG_EAX, UC_X86_REG_EDI

t = T6mpImage()
records = []
events = []
event = 0

def ret(uc, value=0):
    sp = uc.reg_read(UC_X86_REG_ESP)
    uc.reg_write(UC_X86_REG_EAX, value)
    uc.reg_write(UC_X86_REG_EIP, t.r32(sp))
    uc.reg_write(UC_X86_REG_ESP, sp + 4)

def boundary(uc, address, size, data):
    sp = uc.reg_read(UC_X86_REG_ESP)
    if address == 0x6e8150:
        records.append(['temp', t.r32(sp+8), t.rbits(t.r32(sp+4),3)])
        t.write(event, bytes([0xa5])*0x31c)
        events.append(event)
        ret(uc,event)
    elif address == 0x4bd5e0:
        records.append(['model',t.r32(sp+4)]); ret(uc)
    elif address == 0x8e9020:
        records.append(['broken',*[t.r32(sp+i) for i in (4,8,12,16)],uc.reg_read(UC_X86_REG_EDI)])
        ret(uc)
    elif address == 0x8e8fc0:
        records.append(['breakafter',*[t.r32(sp+i) for i in (4,8,12,16)],uc.reg_read(UC_X86_REG_EAX)])
        ret(uc)
    elif address in (0x6a4790,0x4099d0,0x415b40):
        records.append([hex(address),*[t.r32(sp+i) for i in (4,8,12)]])
        ret(uc)
    elif address == 0x4051d0:
        records.append(['sound',t.rbits(t.r32(sp+4),3),t.r32(sp+8)]);ret(uc)

t.uc.hook_add(UC_HOOK_CODE,boundary)
rows=[]
cases=[]
for mod in (1,3,5,7,15,16,17):
    for amount in (1,26,101): cases.append((mod,amount,0,False,False))
for flag in (1,2,4,8): cases.append((1,51,flag,True,False))
for amount in (-2147483648,-40000,-1,0,32767,32768,2147483647): cases.append((1,amount,0,False,True))
cases += [(1,26,0,False,False),(3,26,0,False,False),(17,26,0,False,False)]
cases += [(1,1,0,False,False)]
cases += [(1,26,0,False,False),(3,26,0,False,False),(1,26,0,False,False),(1,26,0,False,False)]
for case_index,(mod,amount,flag,recursive,direct_piece) in enumerate(cases):
    t.reset_heap()
    ent=t.alloc(0x31c); instance=t.alloc(0x70); definition=t.alloc(24)
    pieces=t.alloc(3*0x138+0x100); states=t.alloc(3*24); model=t.alloc(0xf8)
    point=t.alloc(12); direction=t.alloc(12); event=t.alloc(0x31c)
    t.write(ent,bytes(0x31c)); t.w32(ent,610); t.w32(ent+0x164,instance)
    t.w32(instance+4,states); t.w32(instance+0x14,definition); t.w32(instance+0x10,3)
    t.w32(definition+4,model); t.w32(definition+12,3); t.w32(definition+16,pieces)
    physical=32<=case_index<35
    if physical:
        t.write(ent+0xd8,struct.pack('<H',6));t.w32(model+0xd8,1)
        t.w32(0x182db18,t.fake_dvar(2,2.5));t.w32(0x182d870,t.fake_dvar(2,7.5))
    for p in range(3):
        base=pieces+p*0x138
        t.w32(base+0x110,100); t.write(states+p*24,struct.pack('<h',100))
        t.write(base+0xf0,bytes([0 if p and recursive else 255])); t.wf(base+0xf4,0.5)
        for offset,scale in ((0xf8,1.25),(0xfc,.75),(0x100,2),(0x104,.5),(0x108,.25)): t.wf(base+offset,scale)
        for s,fraction in enumerate((1,.75,.5,.25,0)):
            t.write(base+s*48,struct.pack('<H',412+p*5+s)); t.wf(base+s*48+4,fraction)
            t.w32(base+s*48+12,8 | (flag if s==0 else 0))
            label=t.alloc(16);t.write(label,b'piece_broken\0');t.w32(base+s*48+24,label)
            if physical and s>0:t.wf(base+s*48+8,.5)
    if case_index==35:
        t.write(states,struct.pack('<h',99))
        sound=t.alloc(32);t.write(sound,b'destructible_damage\0');t.w32(pieces+0x114,sound)
        t.w32(0x1140a74,t.fake_dvar(2,0))
    direction_values=(.0001,0,0) if case_index in (36,37) else (.25,-.5,.75)
    model_index=1 if case_index==38 else 0
    part_name=9999 if case_index==39 else 412
    t.wf(point,10.25,-20.5,30.75); t.wf(direction,*direction_values)
    t.w32(0x2367318,95600); t.w32(0xd51934,1);t.w32(0x2be1abc,0)
    t.write(0x24e5964,struct.pack('<H',123));t.write(0x24e5968,struct.pack('<H',125))
    before=base64.b64encode(t.read(HEAP,t.heap-HEAP)).decode()
    records.clear();events.clear()
    args=[ent,0,direction,point,amount,mod,model_index,part_name,255]
    if direct_piece:
        args=[ent,0,amount,point,direction,mod,1,5,0,0,255]
        result=t.call(0x8e90d0,args)&255
    else: result=t.call(0x6a98e0,args)&0xffffffff
    rows.append(dict(mod=mod,damage=amount,flag=flag,recursive=recursive,directPiece=direct_piece,physical=physical,
        direction=t.rbits(direction,3),modelIndex=model_index,partName=part_name,
        entity=ent,instance=instance,definition=definition,pieces=pieces,states=states,event=event,
        heap=before,after=base64.b64encode(t.read(HEAP,t.heap-HEAP)).decode(),result=result,
        seed=t.r32(0xd51934),records=list(records),eventCount=len(events)))
output=sys.argv[1]
with open(output,'w') as f:json.dump(dict(cases=rows),f,separators=(',',':'))
print('unchanged client complete destructible transactions:',len(rows))
